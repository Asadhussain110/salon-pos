using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Salon.Data;
using Salon.Services.Auth;
using Salon.Sync;

namespace Salon.Tests;

public sealed class StaffPinRpcTests : IDisposable
{
    private const string Pin = "1357";
    private static readonly Guid Actor = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
    private readonly SyncTestHost _host = new();

    [Fact(DisplayName = "STF-05: rpc outbox is only a matching set_staff_pin envelope for staff_private")]
    public void STF05_RpcEnvelope_Validation()
    {
        var staff = Guid.NewGuid();
        var message = OutboxMessage.Create(StaffPinRpc.Table, "rpc", staff, StaffPinRpc.Envelope(staff, Pin), Actor);
        Assert.Equal("rpc", message.Op);
        Assert.Contains("\"p_pin\":\"1357\"", message.Payload, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => OutboxMessage.Create("customers", "rpc", staff, StaffPinRpc.Envelope(staff, Pin), Actor));
        Assert.Throws<ArgumentException>(() => OutboxMessage.Create(StaffPinRpc.Table, "rpc", staff, StaffPinRpc.Envelope(Guid.NewGuid(), Pin), Actor));
        Assert.Throws<ArgumentException>(() => OutboxMessage.Create(StaffPinRpc.Table, "rpc", staff, StaffPinRpc.Envelope(staff, "12"), Actor));
        Assert.Throws<ArgumentException>(() => OutboxMessage.Create(StaffPinRpc.Table, "rpc", staff, "{\"rpc\":\"other\",\"params\":{}}", Actor));
        Assert.Throws<ArgumentException>(() => OutboxMessage.Create(StaffPinRpc.Table, "rpc", staff, StaffPinRpc.Scrubbed(staff), Actor));
    }

    [Fact(DisplayName = "STF-05: local set writes the outbox rpc in the same transaction")]
    public void STF05_LocalSet_EnqueuesRpcAtomically()
    {
        var manager = Guid.NewGuid(); var helper = Guid.NewGuid();
        using var db = _host.OpenInitialized("pin-enqueue");
        SeedStaff(db, manager, "manager"); SeedStaff(db, helper, "helper");
        var service = new StaffPinAdminService(db, new FixedTimeProvider(Now));
        service.SetPin(manager, helper, Pin);
        using (var context = Context(db))
        {
            var row = Assert.Single(context.Outbox);
            Assert.Equal(("rpc", "staff_private", helper, manager), (row.Op, row.Table, row.RecordId, row.ActorStaffId));
            Assert.Equal(StaffPinRpc.Envelope(helper, Pin), row.Payload);
        }
        Assert.Throws<StaffPinAuthorizationException>(() => service.SetPin(manager, manager, Pin));
        using var verify = Context(db);
        Assert.Equal(1, verify.Outbox.Count());
        Assert.Equal(1, verify.Database.SqlQueryRaw<int>("select count(*) as Value from staff_pin_audit").Single());
    }

    [Fact(DisplayName = "STF-05: rpc sends one at a time with the actor session and done scrubs the PIN")]
    public async Task STF05_Worker_RpcSingleSend_DoneScrubs()
    {
        var manager = Guid.NewGuid(); var helper = Guid.NewGuid(); var branch = Guid.NewGuid();
        using var db = _host.OpenInitialized("rpc-done");
        SeedStaff(db, manager, "manager"); SeedStaff(db, helper, "helper");
        using (var context = Context(db))
        {
            context.Outbox.AddRange(
                OutboxMessage.Create("branches", "insert", branch, $"{{\"id\":\"{branch}\"}}", manager),
                OutboxMessage.Create(StaffPinRpc.Table, "rpc", helper, StaffPinRpc.Envelope(helper, Pin), manager));
            context.SaveChanges();
        }
        var rest = new RecordingRestClient();
        Assert.Equal(2, await new OutboxPushWorker(db, new FakeActorSessions().Add(manager), rest).PushPendingAsync());
        var rpc = Assert.Single(rest.RpcCalls);
        Assert.Equal((StaffPinRpc.Function, manager), (rpc.Function, rpc.Session.ActorStaffId));
        using (var parameters = JsonDocument.Parse(rpc.Params))
        {
            Assert.Equal(helper, parameters.RootElement.GetProperty("p_staff").GetGuid());
            Assert.Equal(Pin, parameters.RootElement.GetProperty("p_pin").GetString());
        }
        Assert.Equal("branches", Assert.Single(rest.Batches).Table);
        using var verify = Context(db);
        var row = verify.Outbox.Single(row => row.Op == "rpc");
        Assert.Equal("done", row.Status);
        Assert.Equal(StaffPinRpc.Scrubbed(helper), row.Payload);
        Assert.DoesNotContain(Pin, row.Payload, StringComparison.Ordinal);
        Assert.DoesNotContain(Pin, row.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Pin, string.Join("|", DeadLetters.List(db, manager).Select(entry => entry.ToString())), StringComparison.Ordinal);
    }

    [Fact(DisplayName = "STF-05: hostile echo is redacted, dead scrubs, and retry never sends a missing PIN")]
    public async Task STF05_Worker_HostileEcho_DeadScrubs_RetryDoesNotSend()
    {
        var manager = Guid.NewGuid(); var helper = Guid.NewGuid();
        using var db = _host.OpenInitialized("rpc-dead");
        SeedStaff(db, manager, "manager"); SeedStaff(db, helper, "helper");
        using (var context = Context(db))
        {
            context.Outbox.Add(OutboxMessage.Create(StaffPinRpc.Table, "rpc", helper, StaffPinRpc.Envelope(helper, Pin), manager));
            context.SaveChanges();
        }
        using var http = new HttpClient(new HostileRpcHandler(Pin));
        var rest = new SalonRestClient(new Uri("http://unit.test/rest/v1/"), http);
        var direct = await Assert.ThrowsAsync<SalonRestException>(() => rest.PushRpcAsync(
            StaffPinRpc.Function, StaffPinRpc.Params(StaffPinRpc.Envelope(helper, Pin)),
            new ActorSession(manager, "token"), CancellationToken.None));
        Assert.DoesNotContain(Pin, direct.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Pin, direct.SafeMessage, StringComparison.Ordinal);
        Assert.Equal(0, await new OutboxPushWorker(db, new FakeActorSessions().Add(manager), rest).PushPendingAsync());
        using (var context = Context(db))
        {
            var row = context.Outbox.Single();
            Assert.Equal(("dead", "validation"), (row.Status, row.ErrorClass));
            Assert.Equal(StaffPinRpc.Scrubbed(helper), row.Payload);
            Assert.DoesNotContain(Pin, row.ErrorMessage ?? "", StringComparison.Ordinal);
            var listed = Assert.Single(DeadLetters.List(db, manager));
            Assert.DoesNotContain(Pin, listed.ServerMessage, StringComparison.Ordinal);
            Assert.DoesNotContain(Pin, listed.ToString(), StringComparison.Ordinal);
            DeadLetters.Retry(db, row.Seq, manager);
        }
        var retry = new RecordingRestClient();
        Assert.Equal(0, await new OutboxPushWorker(db, new FakeActorSessions().Add(manager), retry).PushPendingAsync());
        Assert.Empty(retry.RpcCalls);
        using var final = Context(db);
        Assert.Equal("dead", final.Outbox.Single().Status);
        Assert.Equal(StaffPinRpc.Scrubbed(helper), final.Outbox.Single().Payload);
    }

    [Fact(DisplayName = "STF-05: crash after send keeps the PIN only for the retry, which scrubs on done")]
    public async Task STF05_RpcCrashAfterSend_RetryThenScrub()
    {
        var manager = Guid.NewGuid(); var helper = Guid.NewGuid();
        using (var db = _host.OpenInitialized("rpc-crash"))
        {
            SeedStaff(db, manager, "manager"); SeedStaff(db, helper, "helper");
            using (var context = Context(db))
            {
                context.Outbox.Add(OutboxMessage.Create(StaffPinRpc.Table, "rpc", helper, StaffPinRpc.Envelope(helper, Pin), manager));
                context.SaveChanges();
            }
            var crash = new RecordingRestClient { RpcFailure = _ => new InvalidOperationException("crash after send") };
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                new OutboxPushWorker(db, new FakeActorSessions().Add(manager), crash).PushPendingAsync());
            using var inflight = Context(db);
            Assert.Equal("inflight", inflight.Outbox.Single().Status);
            Assert.Contains(Pin, inflight.Outbox.Single().Payload, StringComparison.Ordinal);
        }
        using var reopened = _host.Reopen("rpc-crash");
        var retry = new RecordingRestClient();
        Assert.Equal(1, await new OutboxPushWorker(reopened, new FakeActorSessions().Add(manager), retry).PushPendingAsync());
        Assert.Single(retry.RpcCalls);
        using var done = Context(reopened);
        Assert.Equal("done", done.Outbox.Single().Status);
        Assert.Equal(StaffPinRpc.Scrubbed(helper), done.Outbox.Single().Payload);
        Assert.DoesNotContain(Pin, done.Outbox.Single().Payload, StringComparison.Ordinal);
    }

    [Fact(DisplayName = "SYN-06/STF-05: pending/inflight/dead rpc rows protect staff_private, done may pull")]
    public async Task SYN06_STF05_StaffPrivate_RpcProtection_AllStates()
    {
        var staff = Enumerable.Range(0, 4).Select(_ => UuidV7.NewGuid()).ToArray();
        var states = new[] { "pending", "inflight", "dead", "done" };
        using var db = _host.OpenInitialized("rpc-pull");
        using (var context = Context(db))
        {
            for (var i = 0; i < staff.Length; i++)
            {
                context.Staff.Add(new Staff(staff[i], null, "Helper " + i, "helper", null, null,
                    new DateOnly(2026, 1, 1), null, true, Now, Now));
                context.StaffPrivate.Add(new StaffPrivate(staff[i], "421010000000" + i, "local-hash-" + i,
                    5, Now.AddMinutes(5), null, null, Now.AddDays(-1)));
                context.Outbox.Add(OutboxMessage.Create(StaffPinRpc.Table, "rpc", staff[i],
                    StaffPinRpc.Envelope(staff[i], Pin), Actor) with { Status = states[i] });
            }
            context.SaveChanges();
        }
        var fake = new FakePullClient((request, _) => request.Table == "staff_private" && request.AfterKey is null
            ? staff.Select((id, i) => PrivateJson(id, i, "server-hash-" + i)).ToArray() : []);
        var worker = new PullWorker(db, Sessions(), fake, new FixedTimeProvider(Now), new Random(1));
        await worker.PullAsync();
        using (var verify = Context(db))
        {
            for (var i = 0; i < 3; i++)
            {
                var row = verify.StaffPrivate.Single(row => row.StaffId == staff[i]);
                Assert.Equal(("local-hash-" + i, 5, Now.AddMinutes(5)), (row.PinHash, row.PinFailedCount, row.PinLockedUntil));
            }
            var done = verify.StaffPrivate.Single(row => row.StaffId == staff[3]);
            Assert.Equal(("server-hash-3", 0, (DateTimeOffset?)null), (done.PinHash, done.PinFailedCount, done.PinLockedUntil));
        }
        Assert.Equal(0L, Scalar(db, "select count(*) from pull_cursors where table_name='staff_private';"));
        using (var done = db.Connection.CreateCommand())
        {
            done.CommandText = "update outbox set status='done';";
            done.ExecuteNonQuery();
        }
        await worker.PullAsync();
        using (var verify = Context(db))
            for (var i = 0; i < 4; i++)
                Assert.Equal("server-hash-" + i, verify.StaffPrivate.Single(row => row.StaffId == staff[i]).PinHash);
        Assert.Equal(1L, Scalar(db, "select count(*) from pull_cursors where table_name='staff_private';"));
    }

    [Fact(DisplayName = "SYN-06/STF-05: one pending rpc protects only its own staff_private row")]
    public async Task SYN06_STF05_StaffPrivate_RpcProtection_TwoStaffOnlyOneProtected()
    {
        var protectedStaff = UuidV7.NewGuid();
        var other = UuidV7.NewGuid();
        using var db = _host.OpenInitialized("rpc-pull-two");
        using (var context = Context(db))
        {
            foreach (var id in new[] { protectedStaff, other })
            {
                context.Staff.Add(new Staff(id, null, "Helper", "helper", null, null,
                    new DateOnly(2026, 1, 1), null, true, Now, Now));
                context.StaffPrivate.Add(new StaffPrivate(id,
                    id == protectedStaff ? "4210100000001" : "4210100000002",
                    "local-hash", 3, Now.AddMinutes(5), null, null, Now.AddDays(-1)));
            }
            context.Outbox.Add(OutboxMessage.Create(StaffPinRpc.Table, "rpc", protectedStaff,
                StaffPinRpc.Envelope(protectedStaff, Pin), Actor));
            context.SaveChanges();
        }
        var fake = new FakePullClient((request, _) => request.Table == "staff_private" && request.AfterKey is null
            ? [PrivateJson(protectedStaff, 1, "server-hash"), PrivateJson(other, 2, "server-hash")] : []);
        var worker = new PullWorker(db, Sessions(), fake, new FixedTimeProvider(Now), new Random(1));
        await worker.PullAsync();
        using (var verify = Context(db))
        {
            var kept = verify.StaffPrivate.Single(row => row.StaffId == protectedStaff);
            Assert.Equal(("local-hash", 3, Now.AddMinutes(5)), (kept.PinHash, kept.PinFailedCount, kept.PinLockedUntil));
            var updated = verify.StaffPrivate.Single(row => row.StaffId == other);
            Assert.Equal(("server-hash", 0, (DateTimeOffset?)null), (updated.PinHash, updated.PinFailedCount, updated.PinLockedUntil));
        }
        Assert.Equal(0L, Scalar(db, "select count(*) from pull_cursors where table_name='staff_private';"));
    }

    private static SalonDbContext Context(LocalDatabase db) => new(db.CreateContextOptions<SalonDbContext>());
    private static FakeActorSessions Sessions() => (FakeActorSessions)new FakeActorSessions().Add(Actor).UseSyncDown(Actor);
    private static string PrivateJson(Guid id, int index, string hash) =>
        $$"""{"staff_id":"{{id}}","cnic":"421010000000{{index}}","pin_hash":"{{hash}}","pin_failed_count":0,"pin_locked_until":null,"address":null,"emergency_contact":null,"updated_at":"{{Now:O}}"}""";
    private static void SeedStaff(LocalDatabase db, Guid id, string role)
    {
        using var context = Context(db);
        context.Staff.Add(new Staff(id, null, role + " name", role, null, null, new DateOnly(2026, 1, 1), null, true, Now, Now));
        context.StaffPrivate.Add(new StaffPrivate(id, "42101" + id.ToString("N")[..8],
            "$2a$06$enjSUyF6UZYl9dd/PoLkOuDwUFSF8ST59y6Qt3ID3QVbaPIqJtU62", 0, null, null, null, Now));
        context.SaveChanges();
    }
    private static long Scalar(LocalDatabase db, string sql)
    {
        using var command = db.Connection.CreateCommand();
        command.CommandText = sql;
        return (long)command.ExecuteScalar()!;
    }
    public void Dispose() => _host.Dispose();

    private sealed class HostileRpcHandler(string pin) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("{\"code\":\"P0001\",\"message\":\"PIN " + pin + " is not allowed\"}",
                    Encoding.UTF8, "application/json"),
            });
    }
}