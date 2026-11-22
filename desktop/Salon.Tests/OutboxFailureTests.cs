using System.Net;
using Microsoft.EntityFrameworkCore;
using Salon.Data;
using Salon.Sync;
namespace Salon.Tests;
public sealed class OutboxFailureTests : IDisposable
{
    private readonly SyncTestHost _host = new();
    private static readonly DateTimeOffset Now = new(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);
    [Fact(DisplayName = "SYN-05: backoff is deterministic from 2 seconds through the 5 minute cap")]
    public void SYN05_Backoff_IsDeterministicAndBounded()
    {
        Assert.Equal(TimeSpan.FromSeconds(2), SyncBackoff.Calculate(1, 0)); Assert.Equal(TimeSpan.FromSeconds(3), SyncBackoff.Calculate(1, 1));
        Assert.Equal(TimeSpan.FromSeconds(5), SyncBackoff.Calculate(2, .5)); Assert.Equal(TimeSpan.FromMinutes(5), SyncBackoff.Calculate(20, 1));
    }
    [Fact(DisplayName = "SYN-05: network, 429 and 5xx retry forever without dead-lettering")]
    public async Task SYN05_Network429And5xx_RetryWithoutDeadLetter()
    {
        using var db = _host.OpenInitialized();
        var actor = Guid.NewGuid();
        var rest = new RecordingRestClient();
        rest.Failure = batch => batch.Table switch
        {
            "branches" => new TaskCanceledException("timeout", new TimeoutException()),
            "customers" => new SalonRestException(batch.Table, HttpStatusCode.TooManyRequests),
            _ => new SalonRestException(batch.Table, HttpStatusCode.InternalServerError),
        };
        Seed(db, actor, "branches", "customers", "products");
        var worker = new OutboxPushWorker(db, new FakeActorSessions().Add(actor), rest, new FixedTimeProvider(Now), new Random(0));
        await worker.PushPendingAsync();
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.All(context.Outbox.AsNoTracking().ToList(), row => { Assert.Equal("pending", row.Status); Assert.Equal("network", row.ErrorClass);
            Assert.InRange((row.NextAttemptAt!.Value - Now).TotalSeconds, 2, 300); Assert.DoesNotContain("timeout", row.ErrorMessage); });
    }
    [Fact(DisplayName = "SYN-05: auth refreshes once then pauses only that actor with a banner")]
    public async Task SYN05_Auth_RefreshesOnceThenPausesActor()
    {
        using var db = _host.OpenInitialized();
        var actor = Guid.NewGuid();
        Seed(db, actor, "branches");
        var sessions = new FakeActorSessions().Add(actor);
        sessions.RefreshResult = new ActorSession(actor, "refreshed-test-token");
        var rest = new RecordingRestClient();
        var calls = 0;
        rest.Failure = _ => ++calls == 1 ? new SalonRestException("branches", HttpStatusCode.Unauthorized) : null;
        var worker = new OutboxPushWorker(db, sessions, rest, new FixedTimeProvider(Now));
        Assert.Equal(1, await worker.PushPendingAsync()); Assert.Equal(1, sessions.RefreshCount); Assert.Null(worker.Banner);
        var paused = Guid.NewGuid(); var other = Guid.NewGuid();
        Seed(db, paused, "customers", "customers"); Seed(db, other, "products");
        sessions.Add(paused).Add(other); sessions.RefreshResult = null;
        rest.Failure = batch => batch.Table == "customers" ? new SalonRestException("customers", HttpStatusCode.Forbidden) : null;
        await worker.PushPendingAsync();
        Assert.True(worker.IsActorPaused(paused)); Assert.False(worker.IsActorPaused(other));
        Assert.Contains("sign-in", worker.Banner, StringComparison.OrdinalIgnoreCase);
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.Equal("done", context.Outbox.Single(row => row.Table == "products").Status); Assert.Equal(2, context.Outbox.Count(row => row.Table == "customers" && row.Status == "pending")); Assert.Single(context.Outbox.Where(row => row.Table == "customers" && row.ErrorClass == "auth")); Assert.Equal(2, sessions.RefreshCount);
        Seed(db, other, "services", "services");
        rest.Failure = batch => batch.Table == "services" ? new SalonRestException("services", HttpStatusCode.Forbidden, "42501", "RLS denied", true) : null;
        await worker.PushPendingAsync();
        Assert.True(worker.LicensePaused); Assert.Equal(2, context.Outbox.Count(row => row.Table == "services" && row.Status == "pending")); Assert.Equal(2, rest.Batches.Count(batch => batch.Table == "services")); Assert.Contains("License", worker.Banner);
        worker.ResumeLicenseAfterTokenRefresh(); rest.Failure = null;
        Assert.Equal(2, await worker.PushPendingAsync());
        Assert.False(worker.LicensePaused);
    }
    [Fact(DisplayName = "SYN-05: a bad row is isolated, dies with redacted validation, and only its dependants wait")]
    public async Task SYN05_BatchFailure_IsolatesValidationWithoutBlockingOthers()
    {
        using var db = _host.OpenInitialized();
        var actor = Guid.NewGuid();
        var rest = new RecordingRestClient();
        rest.Failure = batch => batch.Payloads.Any(payload => payload.Contains("bad")) ?
            new SalonRestException("branches", HttpStatusCode.BadRequest, "P0001", "invalid 03211234567 3520212345671 header.payload.signature $2a$12$abcdefghijklmnopqrstuv; PIN 123456; bearer refresh-token-abc123; phone +92 (321) 1234567") : null;
        OutboxMessage bad;
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            bad = OutboxMessage.Create("branches", "insert", Guid.NewGuid(), "{\"name\":\"bad\"}", actor);
            context.Outbox.AddRange(OutboxMessage.Create("branches", "insert", Guid.NewGuid(), "{\"name\":\"good1\"}", actor), bad,
                OutboxMessage.Create("branches", "insert", Guid.NewGuid(), "{\"name\":\"good2\"}", actor),
                OutboxMessage.Create("service_categories", "insert", Guid.NewGuid(), "{}", actor, bad.Id));
            context.SaveChanges();
        }
        await new OutboxPushWorker(db, new FakeActorSessions().Add(actor), rest, new FixedTimeProvider(Now)).PushPendingAsync();
        using var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.Equal(2, verify.Outbox.Count(row => row.Status == "done")); Assert.Equal("dead", verify.Outbox.Single(row => row.Id == bad.Id).Status);
        Assert.Equal("pending", verify.Outbox.Single(row => row.Table == "service_categories").Status);
        var error = verify.Outbox.Single(row => row.Id == bad.Id).ErrorMessage; Assert.Contains("invalid", error); Assert.DoesNotContain("03211234567", error); Assert.DoesNotContain("3520212345671", error); Assert.DoesNotContain("header.payload.signature", error); Assert.DoesNotContain("$2a$12$abcdefghijklmnopqrstuv", error); Assert.DoesNotContain("123456;", error); Assert.DoesNotContain("refresh-token-abc123", error); Assert.DoesNotContain("+92 (321) 1234567", error);
    }
    [Fact(DisplayName = "SYN-05: conflicts wait for remap or die, and bounded dependencies die on attempt three")]
    public async Task SYN05_ConflictAndDependency_PoliciesAreDistinct()
    {
        using var db = _host.OpenInitialized();
        var actor = Guid.NewGuid();
        Seed(db, actor, "customers", "bills", "bill_payments");
        using (var command = db.Connection.CreateCommand())
        { command.CommandText = "update outbox set attempts = 2 where \"table\" = 'bill_payments';"; command.ExecuteNonQuery(); }
        var rest = new RecordingRestClient();
        rest.Failure = batch => new SalonRestException(batch.Table, HttpStatusCode.Conflict, batch.Table == "bill_payments" ? "23503" : "23505", "server conflict");
        await new OutboxPushWorker(db, new FakeActorSessions().Add(actor), rest, new FixedTimeProvider(Now)).PushPendingAsync();
        using var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        var remap = verify.Outbox.Single(row => row.Table == "customers");
        Assert.Equal("pending", remap.Status); Assert.Equal("conflict", remap.ErrorClass); Assert.Equal(DateTimeOffset.MaxValue, remap.NextAttemptAt);
        Assert.Equal("dead", verify.Outbox.Single(row => row.Table == "bills").Status);
        var dependency = verify.Outbox.Single(row => row.Table == "bill_payments");
        Assert.Equal("dead", dependency.Status); Assert.Equal("dependency", dependency.ErrorClass); Assert.Equal(3, dependency.Attempts);
    }
    private static void Seed(LocalDatabase db, Guid actor, params string[] tables)
    {
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        foreach (var table in tables) context.Outbox.Add(OutboxMessage.Create(table, "insert", Guid.NewGuid(), "{}", actor));
        context.SaveChanges();
    }
    public void Dispose() => _host.Dispose();
}
