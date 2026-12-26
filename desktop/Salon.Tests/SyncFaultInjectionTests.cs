using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Salon.Core;
using Salon.Data;
using Salon.Sync;

namespace Salon.Tests;

[Collection("Salon harness")]
public sealed class SyncFaultInjectionTests : IDisposable
{
    private static readonly Uri RestUri = new("http://127.0.0.1:3001/");
    private readonly SyncTestHost _host = new();

    [Theory(DisplayName = "SYN-01/SYN-02/SYN-03/SYN-04/SYN-06/SYN-09: restart and drain after eight sync kill points")]
    [InlineData("before-send", 3601)]
    [InlineData("after-send", 3602)]
    [InlineData("mid-batch", 3603)]
    [InlineData("between-remap-steps", 3604)]
    [InlineData("business-outbox", 3605)]
    [InlineData("pull-mid-page", 3606)]
    [InlineData("pull-between-pages", 3607)]
    [InlineData("pull-before-cursor", 3608)]
    public async Task SYN03_KillPoints_RestartSameFile_DrainExactlyOnce(string point, int seed)
    {
        var owner = await OwnerAsync(); var fixture = Sale(point, seed); var name = "kill-" + point;
        try
        {
            if (point == "between-remap-steps") await Execute("insert into public.customers(id,phone,full_name,credit_allowed) values(@id,@phone,'Canonical',true);", ("id", fixture.CanonicalId), ("phone", fixture.Phone));
            if (point == "pull-between-pages") await Execute("insert into public.service_categories(name,sort_order,is_active,updated_at) select @marker||'-'||g,g,true,now() from generate_series(1,1001) g;", ("marker", fixture.Marker));
            var db = _host.OpenInitialized(name);
            try
            {
                if (point == "business-outbox") InjectBusinessOutboxFault(db, owner.StaffId);
                else SeedSale(db, owner, fixture);
                if (point.StartsWith("pull", StringComparison.Ordinal)) { await DrainPush(db, owner); await InjectPullFault(db, owner, point); }
                else if (point != "business-outbox") await InjectPushFault(db, owner, fixture, point);
                db.Dispose(); db = _host.Reopen(name);
                if (point == "business-outbox")
                {
                    using var rolledBack = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
                    Assert.Empty(rolledBack.ServiceCategories); Assert.Empty(rolledBack.Outbox); SeedSale(db, owner, fixture);
                }
                await DrainPush(db, owner); var pages = await DrainPull(db, owner);
                if (point == "pull-between-pages") Assert.Contains(pages, page => page.Table == "service_categories" && page.AfterKey is not null);
                await AssertSyncInvariants(db, fixture);
            }
            finally { db.Dispose(); }
        }
        catch (Exception error) { throw new InvalidOperationException($"Reproduce with point={point}, seed={seed}, fixture={fixture.Identity()}.", error); }
        finally { await Cleanup(fixture); }
    }

    [Fact(DisplayName = "SYN-02/SYN-03: duplicate bill, items and payment sends have one effect after restart")]
    public async Task SYN02_DuplicateSends_OneEffect()
    {
        const int seed = 3610; var owner = await OwnerAsync(); var fixture = Sale("duplicate", seed); var db = _host.OpenInitialized("duplicate");
        try
        {
            SeedSale(db, owner, fixture);
            using var http = new HttpClient(); var rest = new SalonRestClient(RestUri, http); var session = Session(owner);
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
                for (var repeat = 0; repeat < 2; repeat++)
                    foreach (var table in new[] { "customers", "bills", "bill_items", "bill_payments" })
                        await rest.PushInsertsAsync(table, context.Outbox.AsNoTracking().Where(row => row.Table == table).OrderBy(row => row.Seq).Select(row => row.Payload).ToArray(), session, default);
            db.Dispose(); db = _host.Reopen("duplicate"); await DrainPush(db, owner); await DrainPull(db, owner);
            await AssertSyncInvariants(db, fixture);
        }
        catch (Exception error) { throw new InvalidOperationException($"Reproduce with point=duplicate, seed={seed}, fixture={fixture.Identity()}.", error); }
        finally { db.Dispose(); await Cleanup(fixture); }
    }

    [Fact(DisplayName = "SYN-02: shared invariant per-bill ledger check rejects a deliberately unbalanced fixture")]
    public async Task SYN02_SharedInvariantOracle_UnbalancedBillIsReported()
    {
        const int seed = 3611; var owner = await OwnerAsync(); var fixture = Sale("oracle", seed);
        var db = _host.OpenInitialized("oracle-unbalanced");
        try
        {
            SeedSale(db, owner, fixture); await DrainPush(db, owner);
            await AssertBillLedgerBalance(fixture.BillId);
            await Execute("update public.journal_lines set debit=debit+1 where id in (select l.id from public.journal_lines l join public.journal_entries e on e.id=l.entry_id where e.bill_id=@bill and l.debit>0 limit 1);", ("bill", fixture.BillId));
            await Assert.ThrowsAsync<Xunit.Sdk.EqualException>(() => AssertBillLedgerBalance(fixture.BillId));
        }
        finally { db.Dispose(); await Cleanup(fixture); }
    }

    [Theory(DisplayName = "SYN-01/SYN-02/SYN-03/SYN-06: real external process kills restart and drain exactly once")]
    [InlineData("before-send", 3621)]
    [InlineData("mid-send", 3622)]
    [InlineData("after-send", 3623)]
    [InlineData("pull-mid-page", 3624)]
    [InlineData("business-outbox", 3625)]
    public async Task SYN03_ExternalProcessKills_RestartSameFile_DrainExactlyOnce(string point, int seed)
    {
        var owner = await OwnerAsync(); var fixture = Sale(point, seed); var name = "external-" + point;
        var db = _host.OpenInitialized(name);
        try
        {
            if (point != "business-outbox") SeedSale(db, owner, fixture);
            if (point == "pull-mid-page") await DrainPush(db, owner);
            db.Dispose();
            await KillChild(point, _host.DatabasePath(name), _host.KeyPath(name), (owner.StaffId, owner.Token));
            db = _host.Reopen(name);
            if (point == "business-outbox")
            {
                using var rolledBack = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
                Assert.Empty(rolledBack.ServiceCategories); Assert.Empty(rolledBack.Outbox); SeedSale(db, owner, fixture);
            }
            await DrainPush(db, owner); await DrainPull(db, owner); await AssertSyncInvariants(db, fixture);
        }
        catch (Exception error) { throw new InvalidOperationException($"Reproduce with external point={point}, seed={seed}, fixture={fixture.Identity()}.", error); }
        finally { db.Dispose(); await Cleanup(fixture); }
    }

    [Theory(DisplayName = "SYN-02/SYN-03/SYN-05: seeded network loss drains after reboot and two-hour reconnect")]
    [InlineData(3631)]
    [InlineData(3632)]
    [InlineData(3633)]
    public async Task SYN05_SeededNetworkLoss_ReconnectsWithoutLossOrDuplicates(int seed)
    {
        var owner = await OwnerAsync(); var fixture = Sale("network", seed); var db = _host.OpenInitialized("network-" + seed);
        try
        {
            SeedSale(db, owner, fixture); using var http = new HttpClient();
            var rest = new NetworkLossClient(new SalonRestClient(RestUri, http), seed); var time = new FixedTimeProvider(fixture.Now);
            var initiallySent = await new OutboxPushWorker(db, new FakeActorSessions().Add(owner.StaffId, owner.Token), rest, time, new Random(seed)).PushPendingAsync();
            using (var pending = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
                Assert.Contains(pending.Outbox.AsNoTracking(), row => row.Status != "done");
            db.Dispose(); db = _host.Reopen("network-" + seed); time.Now += TimeSpan.FromHours(2); rest.Reconnect();
            Assert.Equal(4 - initiallySent, await new OutboxPushWorker(db, new FakeActorSessions().Add(owner.StaffId, owner.Token), rest, time, new Random(seed)).PushPendingAsync());
            await DrainPull(db, owner); await AssertSyncInvariants(db, fixture);
        }
        catch (Exception error) { throw new InvalidOperationException($"Reproduce with network seed={seed}, fixture={fixture.Identity()}.", error); }
        finally { db.Dispose(); await Cleanup(fixture); }
    }

    [Theory(DisplayName = "SYN-02/SYN-04/SYN-08/SYN-09/E2: two offline PCs reconcile in either sync order")]
    [InlineData(false, 3641)]
    [InlineData(true, 3642)]
    public async Task SYN08_TwoPcBothOrders_OneCustomerUniqueBillsSessionsAndDues(bool reverse, int seed)
    {
        var owner = await OwnerAsync(); var firstDevice = UuidV7.NewGuid(); var secondDevice = UuidV7.NewGuid(); var till = UuidV7.NewGuid();
        var firstFixture = Sale("two-first", seed) with { BillNo = BillNumbers.Format("P1", seed), Method = "credit" };
        var secondFixture = Sale("two-second", seed + 10) with { Phone = firstFixture.Phone, BillNo = BillNumbers.Format("P2", seed), Method = "credit" };
        var first = _host.OpenInitialized("two-first-" + reverse); var second = _host.OpenInitialized("two-second-" + reverse);
        try
        {
            await Execute("insert into public.devices(id,branch_id,name,bill_prefix,platform) values(@firstDevice,@branch,'E2 PC1','P1','windows'),(@secondDevice,@branch,'E2 PC2','P2','windows'); insert into public.till_sessions(id,branch_id,device_id,opened_at,opened_by,opening_cash) values(@till,@branch,@main,@opened,@actor,0);",
                ("firstDevice", firstDevice), ("secondDevice", secondDevice), ("branch", owner.BranchId), ("main", owner.DeviceId), ("till", till), ("opened", firstFixture.Now.AddHours(-1)), ("actor", owner.StaffId));
            SeedSale(first, owner with { DeviceId = firstDevice }, firstFixture, "P1"); SeedSale(second, owner with { DeviceId = secondDevice }, secondFixture, "P2");
            if (reverse) { await DrainPush(second, owner); await DrainPush(first, owner); }
            else { await DrainPush(first, owner); await DrainPush(second, owner); }
            await DrainPull(first, owner); await DrainPull(second, owner);
            await AssertSyncInvariants(first, reverse ? firstFixture with { CanonicalId = secondFixture.CustomerId } : firstFixture);
            await AssertSyncInvariants(second, reverse ? secondFixture : secondFixture with { CanonicalId = firstFixture.CustomerId });
            Assert.NotEqual(firstFixture.BillNo, secondFixture.BillNo);
            Assert.Equal(BillNumbers.Format("P1", seed), await TextScalar("select bill_no from public.bills where id=@id;", ("id", firstFixture.BillId)));
            Assert.Equal(BillNumbers.Format("P2", seed), await TextScalar("select bill_no from public.bills where id=@id;", ("id", secondFixture.BillId)));
            Assert.Equal(2L, await Scalar("select count(*) from public.journal_entries where bill_id in(@first,@second) and till_session_id=@till;", ("first", firstFixture.BillId), ("second", secondFixture.BillId), ("till", till)));
            Assert.Equal(200m, LocalMirrors.CustomerDues(first).Single(row => row.CustomerId == (reverse ? secondFixture.CustomerId : firstFixture.CustomerId)).Dues);
        }
        catch (Exception error) { throw new InvalidOperationException($"Reproduce with two-PC reverse={reverse}, seed={seed}, first={firstFixture.Identity()}, second={secondFixture.Identity()}, devices={firstDevice}/{secondDevice}, till={till}.", error); }
        finally
        {
            first.Dispose(); second.Dispose();
            await Execute("delete from public.journal_lines where entry_id in(select id from public.journal_entries where bill_id in(@first,@second)); delete from public.journal_entries where bill_id in(@first,@second); delete from public.bill_payments where bill_id in(@first,@second); delete from public.bill_items where bill_id in(@first,@second); delete from public.bills where id in(@first,@second); delete from public.customers where phone=@phone; delete from public.till_sessions where id=@till; delete from public.devices where id in(@firstDeviceId,@secondDeviceId); delete from public.audit_log where new_data->>'phone'=@phone or old_data->>'phone'=@phone or (table_name='devices' and record_id in(@firstDevice,@secondDevice)) or (table_name='till_sessions' and record_id=@tillText);",
                ("first", firstFixture.BillId), ("second", secondFixture.BillId), ("phone", firstFixture.Phone), ("firstDevice", firstDevice.ToString()), ("secondDevice", secondDevice.ToString()), ("tillText", till.ToString()), ("till", till), ("firstDeviceId", firstDevice), ("secondDeviceId", secondDevice));
        }
    }

    [Theory(DisplayName = "SYN-02/SYN-07/LIC-06: plus/minus two-hour clocks report drift and rollback blocks checkout")]
    [InlineData(-2, 3651)]
    [InlineData(2, 3652)]
    public async Task SYN07_WrongClocks_DriftRollbackAndSync(int offset, int seed)
    {
        var owner = await OwnerAsync(); var fixture = Sale("clock", seed); var db = _host.OpenInitialized("clock-" + offset);
        try
        {
            SeedSale(db, owner, fixture); var time = new FixedTimeProvider(DateTimeOffset.UtcNow.AddHours(offset)); using var http = new HttpClient();
            var rest = new SalonRestClient(RestUri, http, time); var drift = await rest.MeasureDriftAsync(default);
            Assert.NotNull(drift); Assert.True(drift.Value.Duration() > TimeSpan.FromMinutes(115)); Assert.True(Math.Abs((drift.Value + TimeSpan.FromHours(offset)).TotalSeconds) < 10);
            Assert.True(LicenseStateMachine.EvaluateClockDrift(drift.Value, fixture.Now.ToString("yyyy-MM-dd"), null).ClockDriftBanner);
            var now = new DateTimeOffset(time.GetUtcNow().Ticks / TimeSpan.TicksPerMicrosecond * TimeSpan.TicksPerMicrosecond, TimeSpan.Zero);
            var state = LicenseStateMachine.Compute(new LicenseStateContext(now, LicenseStateMachineTests.ValidToken(
                paidUntil: now.AddDays(10), readOnlyAfter: now.AddDays(20), lockAfter: now.AddDays(30), issuedAt: now.AddDays(-1)),
                LicenseStateMachineTests.Keys(), now, null, false, false, DateTimeOffset.UtcNow));
            Assert.Equal(offset < 0, state.IsClockRollback); Assert.Equal(offset > 0, state.IsCheckoutAllowed);
            using (var due = db.Connection.CreateCommand()) { due.CommandText = "update outbox set next_attempt_at=$now;"; due.Parameters.AddWithValue("$now", time.GetUtcNow()); due.ExecuteNonQuery(); }
            await DrainPush(db, owner, time); await DrainPull(db, owner, time); await AssertSyncInvariants(db, fixture);
        }
        catch (Exception error) { throw new InvalidOperationException($"Reproduce with clock offset={offset}, seed={seed}, fixture={fixture.Identity()}.", error); }
        finally { db.Dispose(); await Cleanup(fixture); }
    }

    [Fact(DisplayName = "SYN-02/SYN-05: license denial pauses mid-queue and unlock resumes without loss")]
    public async Task SYN05_LicenseDeniedMidQueue_UnlockResumes()
    {
        const int seed = 3661; var owner = await OwnerAsync(); var fixture = Sale("license", seed); var db = _host.OpenInitialized("license-mid-queue");
        var auditStart = await Scalar("select coalesce(max(id),0) from public.audit_log;");
        try
        {
            SeedSale(db, owner, fixture); using var http = new HttpClient();
            var rest = new LicenseLossClient(new SalonRestClient(RestUri, http), () => Execute("update public.app_state set is_read_only=true where id=1;"));
            var worker = new OutboxPushWorker(db, new FakeActorSessions().Add(owner.StaffId, owner.Token), rest);
            Assert.Equal(1, await worker.PushPendingAsync()); Assert.True(worker.LicensePaused);
            using (var kept = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            { Assert.Equal(1, kept.Bills.Count(row => row.Id == fixture.BillId)); Assert.Equal(3, kept.Outbox.Count(row => row.Status == "pending")); }
            await Execute("update public.app_state set is_read_only=false where id=1;"); worker.ResumeLicenseAfterTokenRefresh();
            Assert.Equal(3, await worker.PushPendingAsync()); await DrainPull(db, owner); await AssertSyncInvariants(db, fixture);
        }
        catch (Exception error) { throw new InvalidOperationException($"Reproduce with license seed={seed}, fixture={fixture.Identity()}.", error); }
        finally { await Execute("update public.app_state set is_read_only=false where id=1; delete from public.audit_log where table_name='app_state' and id>@audit;", ("audit", auditStart)); db.Dispose(); await Cleanup(fixture); }
    }

    [Fact(DisplayName = "SYN-02/SYN-05: salon DB unreachable then resumed recovers sync")]
    public async Task SYN05_SalonDatabaseOutage_ResumeRecovers()
    {
        const int seed = 3671; var owner = await OwnerAsync(); var fixture = Sale("outage", seed); var db = _host.OpenInitialized("salon-outage");
        try
        {
            SeedSale(db, owner, fixture); using var http = new HttpClient(); var time = new FixedTimeProvider(fixture.Now);
            var rest = new ReconnectClient(new SalonRestClient(new Uri("http://127.0.0.1:9/"), http), new SalonRestClient(RestUri, http));
            Assert.Equal(0, await new OutboxPushWorker(db, new FakeActorSessions().Add(owner.StaffId, owner.Token), rest, time, new Random(seed)).PushPendingAsync());
            using (var kept = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            { Assert.Equal(4, kept.Outbox.Count(row => row.Status == "pending")); Assert.Equal(1, kept.Outbox.Count(row => row.ErrorClass == "network")); }
            rest.Reconnect(); time.Now += TimeSpan.FromMinutes(6);
            Assert.Equal(4, await new OutboxPushWorker(db, new FakeActorSessions().Add(owner.StaffId, owner.Token), rest, time, new Random(seed)).PushPendingAsync());
            await DrainPull(db, owner); await AssertSyncInvariants(db, fixture);
        }
        catch (Exception error) { throw new InvalidOperationException($"Reproduce with outage seed={seed}, fixture={fixture.Identity()}.", error); }
        finally { db.Dispose(); await Cleanup(fixture); }
    }

    internal static async Task KillChild(string point, string database, string key, (Guid StaffId, string Token) owner)
    {
        var worker = Path.Combine(AppContext.BaseDirectory, "Salon.SyncFaultWorker.dll"); Assert.True(File.Exists(worker), worker);
        var info = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in new[] { worker, point, database, key, owner.StaffId.ToString(), owner.Token }) info.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = info }; var started = false;
        try
        {
            started = process.Start(); Assert.True(started); using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            Assert.Equal("READY:" + point, await process.StandardOutput.ReadLineAsync(timeout.Token));
            process.Kill(entireProcessTree: true); await process.WaitForExitAsync();
        }
        finally
        {
            if (started && !process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(); }
        }
    }

    private static async Task InjectPushFault(LocalDatabase db, Owner owner, SaleFixture fixture, string point)
    {
        if (point == "between-remap-steps")
        {
            using var http = new HttpClient(); var rest = new SalonRestClient(RestUri, http);
            var json = await rest.FetchConflictRowAsync("customers", "phone", fixture.Phone, Session(owner), default);
            using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
            var seq = context.Outbox.Single(row => row.RecordId == fixture.CustomerId).Seq;
            Assert.Throws<ProcessKillException>(() => ConflictIdRemapper.Remap(db, seq, "customers", fixture.CustomerId, json,
                step => { if (step == "outbox") throw new ProcessKillException(point); }));
            return;
        }
        using var client = new HttpClient(); var inner = new SalonRestClient(RestUri, client);
        var worker = new OutboxPushWorker(db, Sessions(owner), new FaultingPushClient(inner, point));
        await Assert.ThrowsAsync<ProcessKillException>(() => worker.PushPendingAsync());
        using var recovered = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.Contains(recovered.Outbox.AsNoTracking(), row => row.Status == "inflight");
    }

    private static async Task DrainPush(LocalDatabase db, Owner owner, TimeProvider? time = null)
    {
        using var http = new HttpClient(); var rest = new SalonRestClient(RestUri, http);
        using var before = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        var pending = before.Outbox.AsNoTracking().Count(row => row.Status != "done");
        var sent = await new OutboxPushWorker(db, Sessions(owner), rest, time).PushPendingAsync();
        Assert.Equal(pending, sent);
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.All(context.Outbox.AsNoTracking(), row => Assert.Equal("done", row.Status));
    }

    private static async Task<IReadOnlyList<PullPageRequest>> DrainPull(LocalDatabase db, Owner owner, TimeProvider? time = null)
    {
        using var http = new HttpClient(); var recording = new RecordingPullClient(new SalonRestClient(RestUri, http));
        var pull = new PullWorker(db, Sessions(owner), recording, time); await pull.PullAsync(); Assert.Null(pull.FailureKind);
        return recording.Pages;
    }

    private static async Task AssertSyncInvariants(LocalDatabase db, SaleFixture fixture)
    {
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.All(context.Outbox.AsNoTracking(), row => Assert.Equal("done", row.Status));
        Assert.Equal(fixture.Total, context.Bills.Single(row => row.Id == fixture.BillId).Total);
        Assert.Equal(fixture.ItemIds.Length, context.BillItems.Count(row => row.BillId == fixture.BillId));
        Assert.Equal(1, context.BillPayments.Count(row => row.BillId == fixture.BillId));
        Assert.Equal(1, context.Customers.Count(row => row.Phone == fixture.Phone));
        if (fixture.CanonicalId != Guid.Empty)
            Assert.All(context.Outbox.AsNoTracking(), row =>
            {
                Assert.DoesNotContain(fixture.CustomerId.ToString(), row.Payload, StringComparison.OrdinalIgnoreCase);
                Assert.NotEqual(fixture.CustomerId, row.RecordId);
            });
        Assert.Equal(await Scalar("select count(*) from public.service_categories where name like @marker||'-%';", ("marker", fixture.Marker)),
            context.ServiceCategories.Count(row => row.Name.StartsWith(fixture.Marker + "-")));
        Assert.Equal(1L, await Scalar("select count(*) from public.bills where id=@id;", ("id", fixture.BillId)));
        Assert.Equal((long)fixture.ItemIds.Length, await Scalar("select count(*) from public.bill_items where bill_id=@id;", ("id", fixture.BillId)));
        Assert.Equal(1L, await Scalar("select count(*) from public.bill_payments where bill_id=@id;", ("id", fixture.BillId)));
        Assert.Equal(1L, await Scalar("select count(*) from public.customers where phone=@phone;", ("phone", fixture.Phone)));
        var journalEntries = fixture.ItemIds.Length + (fixture.Method == "credit" ? 0 : 1);
        Assert.Equal((long)journalEntries, await Scalar("select count(*) from public.journal_entries where bill_id=@id;", ("id", fixture.BillId)));
        Assert.Equal(2L * journalEntries, await Scalar("select count(*) from public.journal_lines l join public.journal_entries e on e.id=l.entry_id where e.bill_id=@id;", ("id", fixture.BillId)));
        Assert.Equal(fixture.Method == "cash" ? fixture.Total : 0m, await DecimalScalar("select coalesce(sum(l.debit-l.credit),0) from public.journal_lines l join public.journal_entries e on e.id=l.entry_id join public.ledger_accounts a on a.id=l.account_id where e.bill_id=@id and a.code='1000';", ("id", fixture.BillId)));
        await AssertBillLedgerBalance(fixture.BillId);
        Assert.Equal(0L, await Scalar("select (select count(*) from public.bills b left join public.customers c on c.id=b.customer_id where b.id=@id and c.id is null)+(select count(*) from public.bill_items i left join public.bills b on b.id=i.bill_id where i.bill_id=@id and b.id is null)+(select count(*) from public.bill_payments p left join public.bills b on b.id=p.bill_id where p.bill_id=@id and b.id is null);", ("id", fixture.BillId)));
        using (var check = db.Connection.CreateCommand()) { check.CommandText = "pragma foreign_key_check;"; using var fkReader = check.ExecuteReader(); Assert.False(fkReader.Read()); }
        await AssertServerMirror(context, fixture);
        await using var connection = new NpgsqlConnection(TestDb.ConnString); await connection.OpenAsync(); await using var transaction = await connection.BeginTransactionAsync();
        await using var trial = new NpgsqlCommand("set local role authenticated; set local \"request.jwt.claims\" = '{\"sub\":\"11111111-0000-0000-0000-000000000001\",\"role\":\"authenticated\"}'; select coalesce(sum(debit),0),coalesce(sum(credit),0) from public.rpt_trial_balance();", connection, transaction);
        await using var reader = await trial.ExecuteReaderAsync(); Assert.True(await reader.ReadAsync()); Assert.Equal(reader.GetDecimal(0), reader.GetDecimal(1));
    }

    private static async Task AssertBillLedgerBalance(Guid billId) =>
        Assert.Equal(0m, await DecimalScalar("select coalesce(sum(l.debit-l.credit),0) from public.journal_lines l join public.journal_entries e on e.id=l.entry_id where e.bill_id=@id;", ("id", billId)));

    private static async Task AssertServerMirror(SalonDbContext context, SaleFixture fixture)
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString); await connection.OpenAsync();
        await using var command = new NpgsqlCommand("select customer_id,bill_no,total from public.bills where id=@bill; select id,unit_price,line_total from public.bill_items where bill_id=@bill order by id; select amount from public.bill_payments where bill_id=@bill;", connection);
        command.Parameters.AddWithValue("bill", fixture.BillId); await using var reader = await command.ExecuteReaderAsync(); Assert.True(await reader.ReadAsync());
        var bill = context.Bills.Single(row => row.Id == fixture.BillId); var canonical = fixture.CanonicalId == Guid.Empty ? fixture.CustomerId : fixture.CanonicalId;
        Assert.Equal(canonical, reader.GetGuid(0)); Assert.Equal(canonical, bill.CustomerId); Assert.Equal(bill.BillNo, reader.GetString(1)); Assert.Equal(bill.Total, reader.GetDecimal(2));
        Assert.True(await reader.NextResultAsync()); var items = context.BillItems.Where(row => row.BillId == fixture.BillId).ToDictionary(row => row.Id);
        while (await reader.ReadAsync())
        {
            var item = items[reader.GetGuid(0)]; Assert.Equal(item.UnitPrice, reader.GetDecimal(1)); Assert.Equal(item.LineTotal, reader.GetDecimal(2));
        }
        Assert.True(await reader.NextResultAsync()); Assert.True(await reader.ReadAsync());
        Assert.Equal(context.BillPayments.Single(row => row.BillId == fixture.BillId).Amount, reader.GetDecimal(0));
    }

    private static void InjectBusinessOutboxFault(LocalDatabase db, Guid actor)
    {
        using var write = LocalWriteSession.Begin(db, actor); var id = UuidV7.NewGuid(); var now = DateTimeOffset.UtcNow;
        write.Add(new ServiceCategory(id, "Rollback", 0, true, now, now), "service_categories", "insert", id);
        write.Context.Outbox.Add(new OutboxMessage(0, UuidV7.NewGuid(), "branches", "insert", UuidV7.NewGuid(), "{}", actor, null, "invalid", 0, null, null, null, now));
        var error = Assert.Throws<DbUpdateException>(() => write.Commit());
        var sqlite = Assert.IsType<SqliteException>(error.InnerException); Assert.Equal(19, sqlite.SqliteErrorCode);
        using var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        Assert.Empty(verify.ServiceCategories); Assert.Empty(verify.Outbox);
    }

    private static void SeedSale(LocalDatabase db, Owner owner, SaleFixture fixture, string prefix = "S36")
    {
        var now = fixture.Now; var customer = new Customer(fixture.CustomerId, fixture.Phone, "Fault", null, null, null, true, null, true, owner.DeviceId, owner.StaffId, now, now);
        var bill = new Bill(fixture.BillId, fixture.BillNo, owner.BranchId, owner.DeviceId, fixture.CustomerId, null, null, fixture.Total, "none", 0, 0, 0, fixture.Total, "completed", null, null, null, null, now, owner.StaffId, now);
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        context.AddRange(new Staff(owner.StaffId, null, "Owner", "owner", null, null, DateOnly.FromDateTime(now.Date), null, true, now, now), new Branch(owner.BranchId, "Main", null, null, true, now, now), new Device(owner.DeviceId, owner.BranchId, "PC", prefix, "windows", true, false, now, now), customer, bill);
        var customerRow = OutboxMessage.Create("customers", "insert", customer.Id, OutboxPayload.Serialize(customer), owner.StaffId);
        var billRow = OutboxMessage.Create("bills", "insert", bill.Id, OutboxPayload.Serialize(bill), owner.StaffId, customerRow.Id); context.Outbox.AddRange(customerRow, billRow);
        foreach (var id in fixture.ItemIds)
        {
            var item = new BillItem(id, bill.Id, owner.BranchId, owner.DeviceId, "custom", null, null, null, "Fault line", 1, fixture.Total / fixture.ItemIds.Length, "none", 0, 0, fixture.Total / fixture.ItemIds.Length, null, 0, 0, 0, now, owner.StaffId, now);
            context.Add(item); context.Outbox.Add(OutboxMessage.Create("bill_items", "insert", id, OutboxPayload.Serialize(item), owner.StaffId, billRow.Id));
        }
        var payment = new BillPayment(fixture.PaymentId, bill.Id, owner.BranchId, owner.DeviceId, fixture.Method, fixture.Total, null, now, owner.StaffId, now);
        context.Add(payment); context.Outbox.Add(OutboxMessage.Create("bill_payments", "insert", payment.Id, OutboxPayload.Serialize(payment), owner.StaffId, billRow.Id)); context.SaveChanges();
    }

    private static SaleFixture Sale(string point, int seed)
    {
        var random = new Random(seed); var count = point is "mid-batch" or "duplicate" or "pull-mid-page" ? 2 : 1;
        return new SaleFixture(UuidV7.NewGuid(), point == "between-remap-steps" ? UuidV7.NewGuid() : Guid.Empty, UuidV7.NewGuid(),
            Enumerable.Range(0, count).Select(_ => UuidV7.NewGuid()).ToArray(), UuidV7.NewGuid(), "036" + random.Next(10000000, 99999999),
            "S36-" + random.Next(100000, 999999), "F" + seed, new DateTimeOffset(2026, 11, 24, 12, 0, 0, TimeSpan.Zero).AddSeconds(seed), 100m);
    }

    private static async Task InjectPullFault(LocalDatabase db, Owner owner, string point)
    {
        using var http = new HttpClient(); var rest = new SalonRestClient(RestUri, http); var rows = 0;
        var target = point switch
        {
            "pull-mid-page" => "row:bill_items:synced_at",
            "pull-between-pages" => "page:service_categories:updated_at",
            _ => "cursor:bill_payments:synced_at",
        };
        var pull = new PullWorker(db, Sessions(owner), rest)
        {
            Fault = step => { if (step == target && (!target.StartsWith("row:", StringComparison.Ordinal) || ++rows == 2)) throw new ProcessKillException(point); },
        };
        await Assert.ThrowsAsync<ProcessKillException>(() => pull.PullAsync());
        var parts = target.Split(':'); using var cursor = db.Connection.CreateCommand();
        cursor.CommandText = "select count(*) from pull_cursors where table_name=$table and cursor_column=$column;";
        cursor.Parameters.AddWithValue("$table", parts[1]); cursor.Parameters.AddWithValue("$column", parts[2]);
        Assert.Equal(point == "pull-between-pages" ? 1L : 0L, (long)cursor.ExecuteScalar()!);
    }

    private static FakeActorSessions Sessions(Owner owner) => (FakeActorSessions)new FakeActorSessions().Add(owner.StaffId, owner.Token).UseSyncDown(owner.StaffId);
    private static ActorSession Session(Owner owner) => new(owner.StaffId, owner.Token);

    private static async Task<Owner> OwnerAsync()
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString); await connection.OpenAsync();
        await using var command = new NpgsqlCommand("select (select id from public.staff where auth_user_id='11111111-0000-0000-0000-000000000001'),(select id from public.branches where name='Main Branch'),'dddddddd-0000-0000-0000-000000000001'::uuid,public.test_jwt('11111111-0000-0000-0000-000000000001','authenticated',null)::text;", connection);
        await using var reader = await command.ExecuteReaderAsync(); Assert.True(await reader.ReadAsync()); return new Owner(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3));
    }

    private static async Task<long> Scalar(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString); await connection.OpenAsync(); await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value); return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static async Task<decimal> DecimalScalar(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString); await connection.OpenAsync(); await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value); return (decimal)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<string> TextScalar(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString); await connection.OpenAsync(); await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value); return (string)(await command.ExecuteScalarAsync())!;
    }

    private static Task Execute(string sql, params (string Name, object Value)[] parameters) => Scalar(sql, parameters);
    private static Task Cleanup(SaleFixture f) => Execute("delete from public.journal_lines where entry_id in(select id from public.journal_entries where bill_id=@bill); delete from public.journal_entries where bill_id=@bill; delete from public.bill_payments where bill_id=@bill; delete from public.bill_items where bill_id=@bill; delete from public.bills where id=@bill; delete from public.customers where phone=@phone; delete from public.audit_log where new_data->>'phone'=@phone or old_data->>'phone'=@phone or new_data->>'name' like @marker||'-%' or old_data->>'name' like @marker||'-%'; delete from public.service_categories where name like @marker||'-%';", ("bill", f.BillId), ("phone", f.Phone), ("marker", f.Marker));
    public void Dispose() => _host.Dispose();

    private sealed record Owner(Guid StaffId, Guid BranchId, Guid DeviceId, string Token);
    private sealed record SaleFixture(Guid CustomerId, Guid CanonicalId, Guid BillId, Guid[] ItemIds, Guid PaymentId, string Phone, string BillNo, string Marker, DateTimeOffset Now, decimal Total, string Method = "cash")
    {
        public string Identity() => $"customer={CustomerId},canonical={CanonicalId},bill={BillId},items={string.Join(",", ItemIds)},payment={PaymentId},phone={Phone},billNo={BillNo},at={Now:O}";
    }
    private sealed class ProcessKillException(string point) : Exception("Injected process death: " + point);

    internal abstract class RestClientDecorator(ISalonRestClient inner) : ISalonRestClient
    {
        protected ISalonRestClient Inner { get; set; } = inner;
        public virtual Task PushInsertsAsync(string table, IReadOnlyList<string> payloads, ActorSession session, CancellationToken cancellationToken) => Inner.PushInsertsAsync(table, payloads, session, cancellationToken);
        public virtual Task PushUpdateAsync(string table, Guid id, string payload, ActorSession session, CancellationToken cancellationToken) => Inner.PushUpdateAsync(table, id, payload, session, cancellationToken);
        public Task PushRpcAsync(string function, string paramsJson, ActorSession session, CancellationToken cancellationToken) => Inner.PushRpcAsync(function, paramsJson, session, cancellationToken);
        public Task<string> FetchRowAsync(string table, Guid id, ActorSession session, CancellationToken cancellationToken) => Inner.FetchRowAsync(table, id, session, cancellationToken);
        public Task<string> FetchConflictRowAsync(string table, string key, string value, ActorSession session, CancellationToken cancellationToken) => Inner.FetchConflictRowAsync(table, key, value, session, cancellationToken);
    }

    private sealed class NetworkLossClient(ISalonRestClient inner, int seed) : RestClientDecorator(inner)
    {
        private readonly int _dropAt = new Random(seed).Next(1, 5); private readonly bool _afterSend = new Random(seed + 1).Next(2) == 0;
        private int _calls; private bool _online = true;
        public void Reconnect() => _online = true;
        public override async Task PushInsertsAsync(string table, IReadOnlyList<string> payloads, ActorSession session, CancellationToken cancellationToken)
        {
            if (!_online) throw new HttpRequestException("Seeded network outage");
            var drop = ++_calls == _dropAt;
            if (drop && !_afterSend) _online = false;
            if (_online) await Inner.PushInsertsAsync(table, payloads, session, cancellationToken);
            if (drop) { _online = false; throw new HttpRequestException("Seeded network loss"); }
        }
    }

    private sealed class ReconnectClient(ISalonRestClient offline, ISalonRestClient online) : RestClientDecorator(offline)
    {
        public void Reconnect() => Inner = online;
    }

    private sealed class LicenseLossClient(ISalonRestClient inner, Func<Task> lockSalon) : RestClientDecorator(inner)
    {
        private bool _locked;
        public override async Task PushInsertsAsync(string table, IReadOnlyList<string> payloads, ActorSession session, CancellationToken cancellationToken)
        {
            await Inner.PushInsertsAsync(table, payloads, session, cancellationToken);
            if (table == "customers" && !_locked) { _locked = true; await lockSalon(); }
        }
    }

    private sealed class RecordingPullClient(ISalonPullClient inner) : ISalonPullClient
    {
        public List<PullPageRequest> Pages { get; } = [];
        public async Task<IReadOnlyList<string>> PullPageAsync(PullPageRequest request, ActorSession session, CancellationToken cancellationToken)
        { Pages.Add(request); return await inner.PullPageAsync(request, session, cancellationToken); }
    }

    private sealed class FaultingPushClient(ISalonRestClient inner, string point) : ISalonRestClient
    {
        private int _sends;
        public async Task PushInsertsAsync(string table, IReadOnlyList<string> payloads, ActorSession session, CancellationToken cancellationToken)
        {
            _sends++; if (point == "before-send" && _sends == 1) throw new ProcessKillException(point);
            await inner.PushInsertsAsync(table, payloads, session, cancellationToken);
            if (_sends == 1 && point == "after-send" || point == "mid-batch" && payloads.Count > 1) throw new ProcessKillException(point);
        }
        public Task PushUpdateAsync(string table, Guid id, string payload, ActorSession session, CancellationToken cancellationToken) => inner.PushUpdateAsync(table, id, payload, session, cancellationToken);
        public Task PushRpcAsync(string function, string paramsJson, ActorSession session, CancellationToken cancellationToken) => inner.PushRpcAsync(function, paramsJson, session, cancellationToken);
        public Task<string> FetchRowAsync(string table, Guid id, ActorSession session, CancellationToken cancellationToken) => inner.FetchRowAsync(table, id, session, cancellationToken);
        public Task<string> FetchConflictRowAsync(string table, string key, string value, ActorSession session, CancellationToken cancellationToken) => inner.FetchConflictRowAsync(table, key, value, session, cancellationToken);
    }
}
