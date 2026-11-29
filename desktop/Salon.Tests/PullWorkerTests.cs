using System.Net;
using System.Text.Json;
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
            var activity = new SyncActivity(); var worker = Worker(db, fake, activity: activity);
            Assert.Equal(1000, (await worker.PullAsync()).Applied);
            Assert.Equal(Now, activity.LastSuccessfulPullAt);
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

    [Fact(DisplayName = "SYN-06: composite pending rows protect only their full key and never lose siblings")]
    public async Task SYN06_CompositeProtection_FullKey_CursorReFetchesProtectedRow()
    {
        var staff = UuidV7.NewGuid(); var time = new FixedTimeProvider(Now);
        using var db = _host.OpenInitialized("composite-full-key");
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            context.Staff.Add(new Staff(staff, null, "Staff", "helper", null, null, new DateOnly(2026, 1, 1), null, true, Now, Now));
            context.StaffSchedule.Add(new StaffSchedule(staff, 0, false, new TimeOnly(9, 0), new TimeOnly(17, 0), 10, Now));
            context.Outbox.Add(OutboxMessage.Create("staff_schedule", "update", staff,
                $$"""{"staff_id":"{{staff}}","weekday":0}""", Actor));
            context.SaveChanges();
        }
        string[] Page(PullPageRequest request) => request.Table != "staff_schedule" || request.AfterKey is not null ? [] :
            new[] { Schedule(0, 1), Schedule(5, 5), Schedule(1, 30) }
                .Where(json => request.Since is null || JsonDocument.Parse(json).RootElement.GetProperty("updated_at").GetDateTimeOffset() >= request.Since).ToArray();
        string Schedule(short weekday, int minutes) => $$"""{"staff_id":"{{staff}}","weekday":{{weekday}},"is_off":false,"expected_arrival":"10:00:00","expected_departure":"19:00:00","grace_minutes":10,"updated_at":"{{Now.AddMinutes(minutes):O}}"}""";
        var fake = new FakePullClient((request, _) => Page(request));
        var worker = new PullWorker(db, Sessions(), fake, time, new Random(1));
        await worker.PullAsync();
        using (var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            Assert.Equal(new short[] { 1, 5 }, verify.StaffSchedule.Where(row => row.StaffId == staff && row.Weekday != 0).Select(row => row.Weekday).Order().ToArray());
            Assert.Equal(new TimeOnly(9, 0), verify.StaffSchedule.Single(row => row.Weekday == 0).ExpectedArrival);
        }
        Assert.Equal(0L, Scalar(db, "select count(*) from pull_cursors where table_name='staff_schedule';"));
        using (var done = db.Connection.CreateCommand()) { done.CommandText = "update outbox set status='done';"; done.ExecuteNonQuery(); }
        time.Now = Now.AddHours(1); await worker.PullAsync();
        using var final = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.Equal(new short[] { 0, 1, 5 }, final.StaffSchedule.Where(row => row.StaffId == staff).Select(row => row.Weekday).Order().ToArray());
        Assert.Equal(new TimeOnly(10, 0), final.StaffSchedule.Single(row => row.Weekday == 0).ExpectedArrival);
    }

    [Fact(DisplayName = "SYN-01/SYN-06: checkout commits between HTTP pages and all page cursors persist")]
    public async Task SYN06_PageTransactions_AllowCheckoutBetweenPages()
    {
        using var db = _host.OpenInitialized("page-checkout");
        var local = UuidV7.NewGuid(); var server = Enumerable.Range(0, 1001).Select(_ => UuidV7.NewGuid()).ToArray();
        var fake = new FakePullClient((request, _) =>
        {
            if (request.Table != "branches") return [];
            if (request.AfterKey is null) return server[..1000].Select(id => BranchJson(id, "Server", Now)).ToArray();
            // Second HTTP request: page 1 and its cursor have already committed.
            using (var checkout = LocalWriteSession.Begin(db, Actor))
            {
                checkout.Add(new Branch(local, "Checkout", null, null, true, Now, Now), "branches", "insert", local);
                checkout.Commit();
            }
            return [BranchJson(server[^1], "Last", Now)];
        });
        Assert.Equal(1001, (await Worker(db, fake).PullAsync()).Applied);
        using var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.Equal(1002, verify.Branches.Count()); Assert.Contains(verify.Branches, row => row.Id == local);
        Assert.Single(verify.Outbox, row => row.RecordId == local && row.Status == "pending");
    }

    [Fact(DisplayName = "SYN-06: deferred FK commit rolls back an orphan page and its cursor")]
    public async Task SYN06_Adr004_OrphanPage_RollsBackRowsAndCursor()
    {
        var id = UuidV7.NewGuid(); var branch = UuidV7.NewGuid();
        var fake = new FakePullClient((request, _) => request.Table == "branches" && request.AfterKey is null ? [BranchJson(branch, "Committed", Now)] :
            request.Table == "bill_payments" && request.AfterKey is null ? [Json(id)] : []);
        static string Json(Guid id) => $$"""{"id":"{{id}}","bill_id":"{{UuidV7.NewGuid()}}","branch_id":"{{UuidV7.NewGuid()}}","device_id":"{{UuidV7.NewGuid()}}","method":"cash","amount":1,"reference":null,"created_at":"2026-11-22T12:00:00+00:00","created_by":null,"synced_at":"2026-11-22T12:00:00+00:00"}""";
        using var db = _host.OpenInitialized("orphan");
        var worker = Worker(db, fake);
        var result = await worker.PullAsync();
        Assert.Equal(SyncFailureKind.Dependency, worker.FailureKind);
        Assert.Equal(1, result.Applied); Assert.True(result.Pages > 1);
        Assert.Equal(0L, Scalar(db, "select count(*) from bill_payments;"));
        Assert.Equal(0L, Scalar(db, "select count(*) from pull_cursors where table_name='bill_payments';"));
        Assert.Equal(1L, Scalar(db, "select count(*) from branches;"));
        Assert.Equal(1L, Scalar(db, "select count(*) from pull_cursors where table_name='branches';"));
    }

    [Fact(DisplayName = "SYN-06: a failed second page preserves the first page and its cursor")]
    public async Task SYN06_SameTable_SecondPageFailure_PreservesFirstPage()
    {
        var ids = Enumerable.Range(0, 1000).Select(_ => UuidV7.NewGuid()).ToArray();
        var fake = new FakePullClient((request, _) => request.Table != "branches" ? [] : request.AfterKey is null
            ? ids.Select(id => BranchJson(id, "Page1", Now)).ToArray() : throw new JsonException("bad second page"));
        using var db = _host.OpenInitialized("same-table-pages"); var worker = Worker(db, fake);
        var result = await worker.PullAsync();
        Assert.Equal(SyncFailureKind.Protocol, worker.FailureKind); Assert.Equal(1000, result.Applied); Assert.Equal(1, result.Pages);
        Assert.Equal(1000L, Scalar(db, "select count(*) from branches;"));
        using var cursor = db.Connection.CreateCommand(); cursor.CommandText = "select last_key from pull_cursors where table_name='branches';";
        Assert.Equal(ids[^1].ToString(), (string)cursor.ExecuteScalar()!, ignoreCase: true);
    }

    [Fact(DisplayName = "SYN-06: non-FK constraint drift is protocol failure, not dependency retry")]
    public async Task SYN06_NonForeignKeyConstraint_IsProtocolFailure()
    {
        var id = UuidV7.NewGuid();
        var fake = new FakePullClient((request, _) => request.Table == "branches" ? [BranchJson(id, "x", Now).Replace("\"name\":\"x\"", "\"name\":null")] : []);
        using var db = _host.OpenInitialized("constraint-protocol"); var worker = Worker(db, fake); await worker.PullAsync();
        Assert.Equal(SyncFailureKind.Protocol, worker.FailureKind); Assert.Null(worker.NextAttemptAt);
    }

    [Fact(DisplayName = "SYN-06: a locked local database is retryable network-classified I/O")]
    public async Task SYN06_LocalDatabaseBusy_IsTransient()
    {
        using var db = _host.OpenInitialized("pull-busy"); using var second = _host.Reopen("pull-busy");
        using var timeout = db.Connection.CreateCommand(); timeout.CommandText = "PRAGMA busy_timeout=1;"; timeout.ExecuteNonQuery();
        using var held = second.Connection.BeginTransaction(deferred: false);
        var fake = new FakePullClient((request, _) => request.Table == "branches" ? [BranchJson(UuidV7.NewGuid(), "B", Now)] : []);
        var worker = Worker(db, fake); await worker.PullAsync(); held.Rollback();
        Assert.Equal(SyncFailureKind.Network, worker.FailureKind); Assert.NotNull(worker.NextAttemptAt);
    }

    [Fact(DisplayName = "SYN-06: an active checkout on the shared connection retries instead of becoming schema drift")]
    public async Task SYN06_SharedConnectionWrite_IsTransient()
    {
        using var db = _host.OpenInitialized("shared-write"); using var checkout = LocalWriteSession.Begin(db, Actor);
        var fake = new FakePullClient((request, _) => request.Table == "branches" ? [BranchJson(UuidV7.NewGuid(), "B", Now)] : []);
        var worker = Worker(db, fake); await worker.PullAsync();
        Assert.Equal(SyncFailureKind.Network, worker.FailureKind); Assert.NotNull(worker.NextAttemptAt);
    }

    [Fact(DisplayName = "SYN-04/SYN-06: pull order is an acyclic parent-first ordering of the complete EF D4 graph")]
    public void SYN06_PullOrder_MatchesEveryModelledForeignKey()
    {
        using var db = _host.OpenInitialized("pull-order");
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        var entities = context.Model.GetEntityTypes().Where(entity => OutboxTables.Replicated.Contains(entity.GetTableName()!)).ToArray();
        var order = PullWorker.CursorColumns.Keys.ToArray();
        Assert.Equal(29, order.Length); Assert.Equal(order.Length, order.Distinct().Count());
        Assert.Equal(entities.Select(entity => entity.GetTableName()).Order(), order.Order());
        var remaining = entities.Select(entity => entity.GetTableName()!).ToHashSet();
        while (remaining.Count > 0)
        {
            var ready = entities.Where(entity => remaining.Contains(entity.GetTableName()!) &&
                entity.GetForeignKeys().All(fk => !remaining.Contains(fk.PrincipalEntityType.GetTableName()!))).Select(entity => entity.GetTableName()!).ToArray();
            Assert.NotEmpty(ready); // No self-reference or multi-table cycle can satisfy parent-first pages.
            remaining.ExceptWith(ready);
        }
        var positions = order.Select((table, index) => (table, index)).ToDictionary(row => row.table, row => row.index);
        foreach (var entity in entities) foreach (var fk in entity.GetForeignKeys())
            Assert.True(positions[fk.PrincipalEntityType.GetTableName()!] < positions[entity.GetTableName()!],
                $"{entity.GetTableName()} must pull after {fk.PrincipalEntityType.GetTableName()}");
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
            context.Outbox.Add(OutboxMessage.Create("package_items", "update", package,
                $$"""{"package_id":"{{package}}","service_id":"{{service}}","quantity":1}""", Actor)); context.SaveChanges();
        }
        var fake = new FakePullClient((request, _) => request.Table == "package_items" && request.AfterKey is null
            ? [$$"""{"package_id":"{{package}}","service_id":"{{service}}","quantity":9}"""] : []);
        await Worker(db, fake).PullAsync();
        using var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.Equal(1, verify.PackageItems.Single().Quantity);
    }

    [Fact(DisplayName = "SYN-06: schema drift and malformed rows become a classified pull failure")]
    public async Task SYN06_SchemaDrift_IsClassifiedWithoutPartialPage()
    {
        using var db = _host.OpenInitialized("protocol");
        var fake = new FakePullClient((request, _) => request.Table == "branches" ? [$$"""{"id":"{{UuidV7.NewGuid()}}"}"""] : []);
        var worker = Worker(db, fake); await worker.PullAsync();
        Assert.Equal(SyncFailureKind.Protocol, worker.FailureKind);
        Assert.Contains("schema", worker.Banner, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0L, Scalar(db, "select count(*) from branches;"));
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

    [Fact(DisplayName = "SYN-10: pulled append-only money conflicts insert-or-ignore and never UPDATE local values")]
    public async Task SYN10_PulledMoneyRows_AreInsertOrIgnore()
    {
        var bill = UuidV7.NewGuid(); var payment = UuidV7.NewGuid(); var branch = UuidV7.NewGuid(); var device = UuidV7.NewGuid();
        using var db = _host.OpenInitialized("money-insert-ignore");
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            context.AddRange(new Branch(branch, "B", null, null, true, Now, Now),
                new Staff(Actor, null, "Actor", "owner", null, null, new DateOnly(2026, 1, 1), null, true, Now, Now),
                new Device(device, branch, "PC", "X", "windows", true, false, Now, Now),
                new Bill(bill, "X37-money", branch, device, null, null, null, 1m, "none", 0m, 0m, 0m, 1m,
                    "completed", null, null, null, null, Now, Actor, Now),
                new BillPayment(payment, bill, branch, device, "cash", 1m, null, Now, Actor, Now));
            context.SaveChanges();
        }
        var fake = new FakePullClient((request, _) => request.Table == "bill_payments" && request.AfterKey is null
            ? [$$"""{"id":"{{payment}}","bill_id":"{{bill}}","branch_id":"{{branch}}","device_id":"{{device}}","method":"cash","amount":999,"reference":null,"created_at":"{{Now:O}}","created_by":"{{Actor}}","synced_at":"{{Now:O}}"}"""] : []);
        await Worker(db, fake).PullAsync();
        using var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.Equal(1m, verify.BillPayments.Single().Amount);
    }

    [Fact(DisplayName = "SYN-05/SYN-06: worker restart resets scheduling only and makes an immediate recovery pull")]
    public async Task SYN05_SYN06_PullRestart_ImmediateRecoveryWithDurableCursors()
    {
        using (var db = _host.OpenInitialized("retry-restart"))
        {
            var failed = Worker(db, new FakePullClient((_, _) => throw new HttpRequestException("offline")));
            await failed.PullAsync(); Assert.Equal(SyncFailureKind.Network, failed.FailureKind); Assert.True(failed.NextAttemptAt > Now);
        }
        using (var reopened = _host.Reopen("retry-restart"))
        {
            var recovered = new FakePullClient((_, _) => []); var worker = Worker(reopened, recovered);
            Assert.Null(worker.NextAttemptAt); await worker.PullAsync();
            Assert.Null(worker.FailureKind); Assert.Contains(recovered.Requests, row => row.Table == "branches");
        }
    }

    private PullWorker Worker(LocalDatabase db, FakePullClient fake, ISyncDownSessionProvider? sessions = null, SyncActivity? activity = null) =>
        new(db, sessions ?? Sessions(), fake, new FixedTimeProvider(Now), new Random(1), activity);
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
