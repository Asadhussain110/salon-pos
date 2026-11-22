using System.Net;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Salon.Data;
using Salon.Sync;

namespace Salon.Tests;

public sealed class PullWorkerTests : IDisposable
{
    private readonly SyncTestHost _host = new();
    private static readonly Guid Actor = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly DateTimeOffset Now = new(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);

    [Fact(DisplayName = "SYN-06/SYN-08: pull pages persist overlap cursors and rebuild idempotently after reopen")]
    public async Task SYN06_SYN08_CursorsOverlap_PageAndRebuildIdempotently()
    {
        var ids = Enumerable.Range(0, 1000).Select(_ => UuidV7.NewGuid()).ToArray();
        var fake = new FakePullClient((request, _) => request.Table == "branches" && request.AfterKey is null
            ? ids.Select(id => BranchJson(id, "Server", Now)).ToArray() : []);
        using (var db = _host.OpenInitialized("cursors"))
        {
            var worker = Worker(db, fake);
            Assert.Equal(1000, (await worker.PullAsync()).Applied);
            using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
            Assert.Equal(1000, context.Branches.Count());
            Assert.Equal(1L, Scalar(db, "select count(*) from pull_cursors where table_name='branches';"));
        }
        using (var reopened = _host.Reopen("cursors"))
        {
            fake.Requests.Clear();
            Assert.Equal(0, (await Worker(reopened, fake).PullAsync()).Applied);
            var first = fake.Requests.Single(row => row.Table == "branches" && row.AfterKey is null);
            Assert.Equal(Now - TimeSpan.FromMinutes(10), first.Since);
            var next = fake.Requests.Single(row => row.Table == "branches" && row.AfterKey is not null);
            Assert.Equal(ids[^1].ToString(), next.AfterKey, ignoreCase: true);
            Assert.All(fake.Requests, row => { Assert.Equal(1000, row.Limit); Assert.NotEmpty(row.KeyColumns); });
        }
    }

    [Fact(DisplayName = "SYN-06: pending/dead local edits are protected and master conflicts are LWW with safe logs")]
    public async Task SYN06_UnsentRows_NeverOverwrite_LwwLogsWithoutPersonalData()
    {
        var pending = UuidV7.NewGuid(); var dead = UuidV7.NewGuid(); var remote = UuidV7.NewGuid(); var older = UuidV7.NewGuid();
        using var db = _host.OpenInitialized("protect");
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            context.Customers.AddRange(Customer(pending, "Pending local", Now - TimeSpan.FromDays(1)),
                Customer(dead, "Dead local", Now - TimeSpan.FromDays(1)), Customer(remote, "Old", Now - TimeSpan.FromDays(1)),
                Customer(older, "New local", Now + TimeSpan.FromDays(1)));
            context.Outbox.AddRange(OutboxMessage.Create("customers", "update", pending, "{}", Actor),
                OutboxMessage.Create("customers", "update", dead, "{}", Actor) with { Status = "dead" });
            context.SaveChanges();
        }
        var fake = new FakePullClient((request, _) => request.Table == "customers" && request.AfterKey is null
            ? new[] { pending, dead, remote, older }.Select(id => CustomerJson(id, "Server " + id, Now)).ToArray() : []);
        var worker = Worker(db, fake);
        await worker.PullAsync();
        using var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.Equal("Pending local", verify.Customers.Single(row => row.Id == pending).FullName);
        Assert.Equal("Dead local", verify.Customers.Single(row => row.Id == dead).FullName);
        Assert.Equal("Server " + remote, verify.Customers.Single(row => row.Id == remote).FullName);
        Assert.Equal("New local", verify.Customers.Single(row => row.Id == older).FullName);
        var log = Assert.Single(worker.OverwriteLog);
        Assert.Equal("customers", log.Table); Assert.DoesNotContain("Server " + remote, log.ToString());
    }

    [Fact(DisplayName = "SYN-06: deferred FK commit rolls back an orphan page and its cursor")]
    public async Task SYN06_Adr004_OrphanPage_RollsBackRowsAndCursor()
    {
        var id = UuidV7.NewGuid();
        var fake = new FakePullClient((request, _) => request.Table == "bill_payments" && request.AfterKey is null
            ? [Json(id)] : []);
        static string Json(Guid id) => $$"""{"id":"{{id}}","bill_id":"{{UuidV7.NewGuid()}}","branch_id":"{{UuidV7.NewGuid()}}","device_id":"{{UuidV7.NewGuid()}}","method":"cash","amount":1,"reference":null,"created_at":"2026-11-22T12:00:00+00:00","created_by":null,"synced_at":"2026-11-22T12:00:00+00:00"}""";
        using var db = _host.OpenInitialized("orphan");
        var worker = Worker(db, fake);
        await worker.PullAsync();
        Assert.Equal(SyncFailureKind.Dependency, worker.FailureKind);
        Assert.Equal(0L, Scalar(db, "select count(*) from bill_payments;"));
        Assert.Equal(0L, Scalar(db, "select count(*) from pull_cursors where table_name='bill_payments';"));
    }

    [Fact(DisplayName = "SYN-06: exact D4 table guard includes bill voids and uses sync-down session")]
    public async Task SYN06_TableGuard_BillVoidCursor_HighestRoleSession()
    {
        Assert.Equal(OutboxTables.Replicated.OrderBy(x => x), PullWorker.CursorColumns.Keys.OrderBy(x => x));
        foreach (var forbidden in new[] { "staff_pay", "salary_payments", "commission_rules", "ledger_accounts", "journal_entries", "journal_lines", "audit_log" })
            Assert.DoesNotContain(forbidden, PullWorker.CursorColumns.Keys);
        using var db = _host.OpenInitialized("guard"); var fake = new FakePullClient((_, _) => []);
        var manager = UuidV7.NewGuid(); var helper = UuidV7.NewGuid();
        var stored = (FakeActorSessions)new FakeActorSessions().Add(Actor).Add(manager).Add(helper).UseSyncDown(helper);
        var sessions = new SyncDownSessionProvider(stored, [new SyncDownActor(helper, "helper"), new SyncDownActor(Actor, "owner"), new SyncDownActor(manager, "manager")]);
        Assert.Equal(Actor, (await sessions.GetSyncDownSessionAsync(default))!.ActorStaffId);
        await Worker(db, fake, sessions).PullAsync();
        Assert.Contains(fake.Requests, row => row.Table == "bills" && row.CursorColumn == "voided_at");
        Assert.All(fake.Requests, row => Assert.Equal(Actor, row.Session.ActorStaffId));
    }

    [Fact(DisplayName = "SYN-06: composite first-key outbox rows protect their unsent package items")]
    public async Task SYN06_CompositeKey_PendingRows_AreProtected()
    {
        var package = UuidV7.NewGuid(); var service = UuidV7.NewGuid();
        using var db = _host.OpenInitialized("composite");
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            context.Packages.Add(new Package(package, "P", null, 100, true, "local", null, Now, Now));
            context.Services.Add(new Service(service, null, "S", 100, null, true, "local", null, Now, Now));
            context.PackageItems.Add(new PackageItem(package, service, 1));
            context.Outbox.Add(OutboxMessage.Create("package_items", "update", package, "{}", Actor)); context.SaveChanges();
        }
        var fake = new FakePullClient((request, _) => request.Table == "package_items" && request.AfterKey is null
            ? [$$"""{"package_id":"{{package}}","service_id":"{{service}}","quantity":9}"""] : []);
        await Worker(db, fake).PullAsync();
        using var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.Equal(1, verify.PackageItems.Single().Quantity);
    }

    [Fact(DisplayName = "SYN-06: BEGIN IMMEDIATE precedes the protected snapshot and network page")]
    public async Task SYN06_ProtectionSnapshot_IsAtomicWithPull()
    {
        using var db = _host.OpenInitialized("atomic"); using var second = _host.Reopen("atomic");
        using (var timeout = second.Connection.CreateCommand()) { timeout.CommandText = "PRAGMA busy_timeout=1;"; timeout.ExecuteNonQuery(); }
        var attempted = false;
        var fake = new FakePullClient((request, _) =>
        {
            if (attempted) return []; attempted = true;
            using var command = second.Connection.CreateCommand();
            command.CommandText = "insert into outbox(id,table,op,record_id,payload,actor_staff_id,status,attempts,created_at) values($id,'branches','update',$record,'{}',$actor,'pending',0,'2026-11-22T00:00:00+00:00');";
            command.Parameters.AddWithValue("$id", UuidV7.NewGuid()); command.Parameters.AddWithValue("$record", UuidV7.NewGuid()); command.Parameters.AddWithValue("$actor", Actor);
            Assert.Throws<SqliteException>(() => command.ExecuteNonQuery()); return [];
        });
        await Worker(db, fake).PullAsync(); Assert.NotEmpty(fake.Requests);
    }

    [Fact(DisplayName = "SYN-06: malformed successful pull responses are network-classified protocol errors")]
    public async Task SYN06_MalformedResponse_IsNotUnclassified()
    {
        var client = new SalonRestClient(new Uri("http://127.0.0.1/"), new HttpClient(new MalformedPullHandler()));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.PullPageAsync(
            new PullPageRequest("branches", "updated_at", null, null, null, ["id"]), new ActorSession(Actor, "token"), default));
    }

    [Fact(DisplayName = "SYN-05/SYN-06: pull reuses network retry, license pause and auth failure classes")]
    public async Task SYN05_SYN06_PullFailures_ClassifyAndPause()
    {
        using var db = _host.OpenInitialized("failures");
        var authFake = new FakePullClient((_, _) => throw new SalonRestException("branches", HttpStatusCode.Unauthorized));
        var authSessions = Sessions(); var auth = Worker(db, authFake, authSessions); await auth.PullAsync();
        Assert.Equal(SyncFailureKind.Auth, auth.FailureKind); Assert.True(auth.IsActorPaused(Actor)); Assert.Equal(1, authSessions.RefreshCount);
        var refreshSessions = Sessions(); refreshSessions.RefreshError = new HttpRequestException("offline");
        var refreshNetwork = Worker(db, authFake, refreshSessions); await refreshNetwork.PullAsync();
        Assert.Equal(SyncFailureKind.Network, refreshNetwork.FailureKind); Assert.NotNull(refreshNetwork.NextAttemptAt);
        var network = Worker(db, new FakePullClient((_, _) => throw new HttpRequestException("offline")), Sessions());
        await network.PullAsync(); Assert.Equal(SyncFailureKind.Network, network.FailureKind); Assert.NotNull(network.NextAttemptAt);
        var license = Worker(db, new FakePullClient((_, _) => throw new SalonRestException("branches", HttpStatusCode.Forbidden, licenseLocked: true)), Sessions());
        await license.PullAsync(); Assert.Equal(SyncFailureKind.License, license.FailureKind); Assert.True(license.LicensePaused);
    }

    private PullWorker Worker(LocalDatabase db, FakePullClient fake, ISyncDownSessionProvider? sessions = null) =>
        new(db, sessions ?? Sessions(), fake, new FixedTimeProvider(Now), new Random(1));
    private static FakeActorSessions Sessions() => (FakeActorSessions)new FakeActorSessions().Add(Actor).UseSyncDown(Actor);
    private static Customer Customer(Guid id, string name, DateTimeOffset updated) => new(id, "03000000000", name, null, null, null, false, null, true, null, null, Now, updated);
    private static string CustomerJson(Guid id, string name, DateTimeOffset updated) => JsonSerializer(id, name, updated);
    private static string BranchJson(Guid id, string name, DateTimeOffset updated) => $$"""{"id":"{{id}}","name":"{{name}}","address":null,"phone":null,"is_active":true,"created_at":"{{Now:O}}","updated_at":"{{updated:O}}"}""";
    private static string JsonSerializer(Guid id, string name, DateTimeOffset updated) => $$"""{"id":"{{id}}","phone":"03000000000","full_name":"{{name}}","email":null,"birthday":null,"notes":null,"credit_allowed":false,"credit_limit":null,"is_active":true,"device_id":null,"created_by":null,"created_at":"{{Now:O}}","updated_at":"{{updated:O}}"}""";
    private static long Scalar(LocalDatabase db, string sql) { using var cmd = db.Connection.CreateCommand(); cmd.CommandText = sql; return (long)cmd.ExecuteScalar()!; }
    public void Dispose() => _host.Dispose();
}

internal sealed class FakePullClient(Func<PullPageRequest, int, IReadOnlyList<string>> page) : ISalonPullClient
{
    private readonly Dictionary<string, int> _calls = new();
    public List<RecordedPullPage> Requests { get; } = [];
    public Task<IReadOnlyList<string>> PullPageAsync(PullPageRequest request, ActorSession session, CancellationToken cancellationToken)
    {
        var key = request.Table + ":" + request.CursorColumn; var call = _calls.GetValueOrDefault(key); _calls[key] = call + 1;
        Requests.Add(new RecordedPullPage(request, session)); return Task.FromResult(page(request, call));
    }
}
internal sealed class MalformedPullHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") });
}
internal sealed record RecordedPullPage(PullPageRequest Request, ActorSession Session)
{
    public string Table => Request.Table; public string? CursorColumn => Request.CursorColumn; public string? AfterKey => Request.AfterKey;
    public DateTimeOffset? Since => Request.Since; public int Limit => Request.Limit; public IReadOnlyList<string> KeyColumns => Request.KeyColumns;
}
