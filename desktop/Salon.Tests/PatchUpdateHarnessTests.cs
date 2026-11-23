using System.Net;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Salon.Data;
using Salon.Sync;

namespace Salon.Tests;

/// <summary>SYN-02/SYN-04/SYN-07/SYN-10: 3.5 PATCH updates, void/till-close idempotency and device sync status against real PostgREST.</summary>
[Collection("Salon harness")]
public sealed class PatchUpdateHarnessTests : IDisposable
{
    private static readonly Uri SalonRest = new("http://127.0.0.1:3001/");
    private readonly SyncTestHost _host = new();

    [Fact(DisplayName = "SYN-04/D6: an offline void queued with depends_on the bill insert drains end to end after reconnect")]
    public async Task SYN04_D6_OfflineVoid_QueuedWithDependsOn_DrainsEndToEnd()
    {
        var owner = await OwnerHarnessAsync();
        var billId = UuidV7.NewGuid(); var itemId = UuidV7.NewGuid(); var paymentId = UuidV7.NewGuid();
        var now = DateTimeOffset.UtcNow;
        try
        {
            using var db = _host.OpenInitialized("offline-void");
            var bill = SeedOfflineBill(db, owner, billId, itemId, paymentId, now);
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                var voided = bill with { Status = "void", VoidedAt = now, VoidedBy = owner.StaffId, VoidReason = "offline mistake" };
                context.Bills.Update(voided);
                context.Outbox.Add(OutboxMessage.Create("bills", "update", billId, OutboxPayload.Serialize(voided), owner.StaffId,
                    context.Outbox.AsNoTracking().Single(row => row.Table == "bills" && row.Op == "insert").Id));
                context.SaveChanges();
            }
            using var http = new HttpClient();
            Assert.Equal(4, await new OutboxPushWorker(db, new FakeActorSessions().Add(owner.StaffId, owner.Token),
                new SalonRestClient(SalonRest, http)).PushPendingAsync());
            using var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
            Assert.All(verify.Outbox.AsNoTracking().ToList(), row => Assert.Equal("done", row.Status));

            var server = await RowAsync("select status, void_reason, voided_by from public.bills where id = @id;", ("id", billId));
            Assert.Equal("void", server[0]); Assert.Equal("offline mistake", server[1]); Assert.Equal(owner.StaffId, server[2]);
            // Ledger: the bill's own entries plus exactly one reversal each, balanced.
            Assert.Equal(4L, await ScalarAsync<long>("select count(*) from public.journal_entries where bill_id = @id;", ("id", billId)));
            Assert.Equal(8L, await JournalLineCountAsync(billId));
            Assert.Equal(0m, await ScalarAsync<decimal>(
                "select coalesce(sum(l.debit - l.credit), 0) from public.journal_lines l join public.journal_entries e on e.id = l.entry_id where e.bill_id = @id;", ("id", billId)));
        }
        finally
        {
            await ExecuteAsync("""
                delete from public.journal_lines where entry_id in (select id from public.journal_entries where bill_id = @bill);
                delete from public.journal_entries where bill_id = @bill;
                delete from public.bill_payments where id = @payment;
                delete from public.bill_items where id = @item;
                delete from public.bills where id = @bill;
                """, ("bill", billId), ("payment", paymentId), ("item", itemId));
        }
    }

    [Fact(DisplayName = "SYN-02: repeat void after a crash is idempotent; a conflicting reason dies with the server message")]
    public async Task SYN02_RepeatVoid_Idempotent_ConflictingReasonDies()
    {
        var owner = await OwnerHarnessAsync();
        var billId = UuidV7.NewGuid(); var itemId = UuidV7.NewGuid(); var paymentId = UuidV7.NewGuid();
        var now = DateTimeOffset.UtcNow;
        try
        {
            using var db = _host.OpenInitialized("repeat-void");
            var bill = SeedOfflineBill(db, owner, billId, itemId, paymentId, now);
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                var voided = bill with { Status = "void", VoidedAt = now, VoidedBy = owner.StaffId, VoidReason = "wrong customer" };
                context.Bills.Update(voided);
                context.Outbox.Add(OutboxMessage.Create("bills", "update", billId, OutboxPayload.Serialize(voided), owner.StaffId,
                    context.Outbox.AsNoTracking().Single(row => row.Table == "bills" && row.Op == "insert").Id));
                context.SaveChanges();
            }

            // Crash after the PATCH reached the server but before the row could be marked done.
            using (var cancellation = new CancellationTokenSource())
            using (var http = new HttpClient(new CancelAfterPatchHandler(cancellation)))
            {
                var worker = new OutboxPushWorker(db, new FakeActorSessions().Add(owner.StaffId, owner.Token),
                    new SalonRestClient(SalonRest, http));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.PushPendingAsync(cancellation.Token));
            }
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                var voidRow = context.Outbox.AsNoTracking().Single(row => row.Op == "update");
                Assert.Equal("inflight", voidRow.Status);
            }

            // Reconnect: the same PATCH is rejected by the server guard, the worker compares the
            // server row and treats already-void-with-the-same-reason as success.
            using var restarted = _host.Reopen("repeat-void");
            using (var context = new SalonDbContext(restarted.CreateContextOptions<SalonDbContext>()))
                Assert.Equal("pending", context.Outbox.AsNoTracking().Single(row => row.Op == "update").Status);
            using (var http = new HttpClient())
            {
                Assert.Equal(1, await new OutboxPushWorker(restarted, new FakeActorSessions().Add(owner.StaffId, owner.Token),
                    new SalonRestClient(SalonRest, http)).PushPendingAsync());
            }
            long entries; long lines; decimal balanced;
            using (var context = new SalonDbContext(restarted.CreateContextOptions<SalonDbContext>()))
                Assert.Equal("done", context.Outbox.AsNoTracking().Single(row => row.Op == "update").Status);
            (entries, lines, balanced) = await LedgerAsync(billId);
            Assert.Equal(4L, entries); Assert.Equal(8L, lines); Assert.Equal(0m, balanced); // no double reversal

            // A different reason for the same bill is a conflict: dead with the server message.
            ResetUpdateRow(restarted, billId, "{\"status\":\"void\",\"void_reason\":\"different reason\"}");
            using (var http = new HttpClient())
                await new OutboxPushWorker(restarted, new FakeActorSessions().Add(owner.StaffId, owner.Token),
                    new SalonRestClient(SalonRest, http)).PushPendingAsync();
            using (var context = new SalonDbContext(restarted.CreateContextOptions<SalonDbContext>()))
            {
                var dead = context.Outbox.AsNoTracking().Single(row => row.Op == "update");
                Assert.Equal("dead", dead.Status);
                Assert.Equal("validation", dead.ErrorClass);
                Assert.Contains("a void bill cannot be changed", dead.ErrorMessage);
            }
            (entries, lines, balanced) = await LedgerAsync(billId);
            Assert.Equal(4L, entries); Assert.Equal(8L, lines); Assert.Equal(0m, balanced); // nothing overwritten
        }
        finally
        {
            await ExecuteAsync("""
                delete from public.journal_lines where entry_id in (select id from public.journal_entries where bill_id = @bill);
                delete from public.journal_entries where bill_id = @bill;
                delete from public.bill_payments where id = @payment;
                delete from public.bill_items where id = @item;
                delete from public.bills where id = @bill;
                """, ("bill", billId), ("payment", paymentId), ("item", itemId));
        }
    }

    [Fact(DisplayName = "SYN-02: a repeated till close with identical values succeeds; a changed close dies")]
    public async Task SYN02_TillClose_IdenticalRepeatSucceeds_ChangedCloseDies()
    {
        var owner = await OwnerHarnessAsync();
        var branchId = UuidV7.NewGuid(); var deviceId = UuidV7.NewGuid(); var sessionId = UuidV7.NewGuid();
        var now = DateTimeOffset.UtcNow;
        try
        {
            var prefix = "S" + Guid.NewGuid().ToString("N")[..5].ToUpperInvariant();
            await ExecuteAsync("insert into public.branches (id, name, is_active) values (@branch, @name, true);", ("branch", branchId), ("name", "S35 till " + prefix));
            await ExecuteAsync("insert into public.devices (id, branch_id, name, bill_prefix, platform) values (@device, @branch, 'S35 till PC', @prefix, 'windows');",
                ("device", deviceId), ("branch", branchId), ("prefix", prefix));
            using var db = _host.OpenInitialized("till-close");
            var opened = new TillSession(sessionId, branchId, deviceId, now.AddHours(-1), owner.StaffId, 1000m, null,
                null, null, null, null, null, null, null, now, now, now);
            var closed = opened with { ClosedAt = now, ClosedBy = owner.StaffId, ClosingCashCounted = 900m, Note = "counted" };
            var closedPayload = OutboxPayload.Serialize(closed);
            var changedPayload = OutboxPayload.Serialize(closed with { ClosingCashCounted = 200m });
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                context.AddRange(new Staff(owner.StaffId, null, "Owner", "owner", null, null, DateOnly.FromDateTime(now.Date), null, true, now, now),
                    new Branch(branchId, "S35 till branch", null, null, true, now, now),
                    new Device(deviceId, branchId, "S35 till PC", "S35", "windows", true, false, now, now),
                    opened,
                    OutboxMessage.Create("till_sessions", "insert", sessionId, OutboxPayload.Serialize(opened), owner.StaffId));
                context.SaveChanges();
            }
            using (var http = new HttpClient())
            {
                var worker = new OutboxPushWorker(db, new FakeActorSessions().Add(owner.StaffId, owner.Token), new SalonRestClient(SalonRest, http));
                Assert.Equal(1, await worker.PushPendingAsync());

                using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
                {
                    context.TillSessions.Update(closed);
                    context.Outbox.Add(OutboxMessage.Create("till_sessions", "update", sessionId, closedPayload, owner.StaffId,
                        context.Outbox.AsNoTracking().Single(row => row.Table == "till_sessions").Id));
                    context.SaveChanges();
                }
                Assert.Equal(1, await worker.PushPendingAsync());
            }
            var closedRow = await RowAsync("select closed_at, closing_cash_counted from public.till_sessions where id = @id;", ("id", sessionId));
            Assert.NotNull(closedRow[0]); Assert.Equal(900m, closedRow[1]);
            var results = await RowAsync("select variance, expected_cash from public.till_session_results where session_id = @id;", ("id", sessionId));
            Assert.NotNull(results); // reconcile_till_session ran exactly once

            // Repeat with identical values: the server guard accepts it, nothing is re-posted.
            ResetUpdateRow(db, sessionId, closedPayload);
            using (var http = new HttpClient())
                Assert.Equal(1, await new OutboxPushWorker(db, new FakeActorSessions().Add(owner.StaffId, owner.Token), new SalonRestClient(SalonRest, http)).PushPendingAsync());
            Assert.Equal(900m, (await RowAsync("select closing_cash_counted from public.till_sessions where id = @id;", ("id", sessionId)))[0]);
            var repeated = await RowAsync("select variance, expected_cash from public.till_session_results where session_id = @id;", ("id", sessionId));
            Assert.Equal(results[0], repeated[0]); Assert.Equal(results[1], repeated[1]);
            Assert.Equal(1L, await ScalarAsync<long>("select count(*) from public.till_session_results where session_id = @id;", ("id", sessionId)));

            // A changed close is rejected: dead with the server message, values never overwritten.
            ResetUpdateRow(db, sessionId, changedPayload);
            using (var http = new HttpClient())
                await new OutboxPushWorker(db, new FakeActorSessions().Add(owner.StaffId, owner.Token), new SalonRestClient(SalonRest, http)).PushPendingAsync();
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                var dead = context.Outbox.AsNoTracking().Single(row => row.Op == "update");
                Assert.Equal("dead", dead.Status);
                Assert.Equal("validation", dead.ErrorClass);
                Assert.Contains("a closed till session cannot be changed", dead.ErrorMessage);
            }
            Assert.Equal(900m, (await RowAsync("select closing_cash_counted from public.till_sessions where id = @id;", ("id", sessionId)))[0]);
        }
        finally
        {
            await ExecuteAsync("""
                delete from public.journal_lines where entry_id in (select id from public.journal_entries where branch_id = @branch);
                delete from public.journal_entries where branch_id = @branch;
                delete from public.till_session_results where session_id = @session;
                delete from public.till_sessions where id = @session;
                delete from public.devices where id = @device;
                delete from public.branches where id = @branch;
                """, ("session", sessionId), ("device", deviceId), ("branch", branchId));
        }
    }

    [Fact(DisplayName = "SYN-04: a master-data update is PATCHed by id after its insert and lands")]
    public async Task SYN04_MasterUpdate_PatchById_Lands()
    {
        var owner = await OwnerHarnessAsync();
        var customerId = UuidV7.NewGuid();
        var phone = "036" + Random.Shared.Next(10000000, 99999999).ToString();
        var now = DateTimeOffset.UtcNow;
        try
        {
            using var db = _host.OpenInitialized("master-update");
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                var customer = new Customer(customerId, phone, "Before Edit", null, null, null, true, null, true, owner.DeviceId, owner.StaffId, now, now);
                var insert = OutboxMessage.Create("customers", "insert", customerId, OutboxPayload.Serialize(customer), owner.StaffId);
                context.AddRange(new Staff(owner.StaffId, null, "Owner", "owner", null, null, DateOnly.FromDateTime(now.Date), null, true, now, now),
                    new Branch(owner.BranchId, "Main", null, null, true, now, now),
                    new Device(owner.DeviceId, owner.BranchId, "PC", "D1", "windows", true, false, now, now),
                    customer, insert);
                context.SaveChanges();
                context.ChangeTracker.Clear(); // the updated record replaces the tracked insert shape
                context.Customers.Update(customer with { FullName = "After Edit" });
                context.Outbox.Add(OutboxMessage.Create("customers", "update", customerId,
                    OutboxPayload.Serialize(customer with { FullName = "After Edit" }), owner.StaffId, insert.Id));
                context.SaveChanges();
            }
            using var http = new HttpClient();
            Assert.Equal(2, await new OutboxPushWorker(db, new FakeActorSessions().Add(owner.StaffId, owner.Token),
                new SalonRestClient(SalonRest, http)).PushPendingAsync());
            Assert.Equal("After Edit", (await RowAsync("select full_name from public.customers where id = @id;", ("id", customerId)))[0]);
            using var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
            Assert.All(verify.Outbox.AsNoTracking().ToList(), row => Assert.Equal("done", row.Status));
        }
        finally
        {
            await ExecuteAsync("delete from public.customers where id = @id;", ("id", customerId));
        }
    }

    [Fact(DisplayName = "SYN-07: device_sync_status is upserted with counts only and updated on repeat")]
    public async Task SYN07_DeviceSyncStatus_UpsertedWithCountsOnly()
    {
        var owner = await OwnerHarnessAsync();
        var actor = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        now = new DateTimeOffset(now.Ticks - now.Ticks % TimeSpan.TicksPerMillisecond, now.Offset); // Postgres keeps microseconds
        try
        {
            using var db = _host.OpenInitialized("status");
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                context.Outbox.AddRange(OutboxMessage.Create("customers", "insert", Guid.NewGuid(), "{}", actor),
                    OutboxMessage.Create("products", "insert", Guid.NewGuid(), "{}", actor));
                context.SaveChanges();
            }
            using var http = new HttpClient();
            var rest = new SalonRestClient(SalonRest, http);
            var drift = await rest.MeasureDriftAsync(CancellationToken.None);
            Assert.NotNull(drift); // the real harness always answers with a Date header
            Assert.True(Math.Abs(drift!.Value.TotalMinutes) < 5, $"unexpected harness drift {drift}");

            var report = DeviceSyncStatus.Build(db, owner.DeviceId, drift, "3.5-test", now, null);
            Assert.Equal(2, report.PendingSyncCount);
            await rest.ReportDeviceSyncStatusAsync(report, new ActorSession(owner.StaffId, owner.Token), CancellationToken.None);
            var row = await RowAsync(
                "select pending_sync_count, clock_drift_seconds, app_version, last_sync_at from public.device_sync_status where device_id = @device;",
                ("device", owner.DeviceId));
            Assert.Equal(2, row[0]);
            Assert.Equal((int)Math.Round(drift.Value.TotalSeconds, MidpointRounding.AwayFromZero), row[1]);
            Assert.Equal("3.5-test", row[2]);
            Assert.Equal(now.UtcDateTime, (DateTime)row[3]!);

            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                context.Outbox.Add(OutboxMessage.Create("services", "insert", Guid.NewGuid(), "{}", actor));
                context.SaveChanges();
            }
            var updated = DeviceSyncStatus.Build(db, owner.DeviceId, null, "3.5-test", null, now.AddMinutes(1));
            Assert.Equal(3, updated.PendingSyncCount);
            await rest.ReportDeviceSyncStatusAsync(updated, new ActorSession(owner.StaffId, owner.Token), CancellationToken.None);
            Assert.Equal(1L, await ScalarAsync<long>("select count(*) from public.device_sync_status where device_id = @device;", ("device", owner.DeviceId)));
            Assert.Equal(3, (await RowAsync("select pending_sync_count from public.device_sync_status where device_id = @device;", ("device", owner.DeviceId)))[0]);
        }
        finally
        {
            await ExecuteAsync("delete from public.device_sync_status where device_id = @device;", ("device", owner.DeviceId));
        }
    }

    private static Bill SeedOfflineBill(LocalDatabase db, OwnerHarness owner, Guid billId, Guid itemId, Guid paymentId, DateTimeOffset now)
    {
        var bill = new Bill(billId, "S35-" + Guid.NewGuid().ToString("N"), owner.BranchId, owner.DeviceId,
            null, null, null, 100m, "none", 0m, 0m, 0m, 100m, "completed", null, null, null, null, now, owner.StaffId, now);
        var item = new BillItem(itemId, billId, owner.BranchId, owner.DeviceId, "custom", null, null, null,
            "S35 line", 1m, 100m, "none", 0m, 0m, 100m, null, 0m, 0m, 0m, now, owner.StaffId, now);
        var payment = new BillPayment(paymentId, billId, owner.BranchId, owner.DeviceId, "cash", 100m, null, now, owner.StaffId, now);
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        var billOutbox = OutboxMessage.Create("bills", "insert", billId, OutboxPayload.Serialize(bill), owner.StaffId);
        context.AddRange(new Staff(owner.StaffId, null, "Owner", "owner", null, null, DateOnly.FromDateTime(now.Date), null, true, now, now),
            new Branch(owner.BranchId, "Main", null, null, true, now, now),
            new Device(owner.DeviceId, owner.BranchId, "PC", "D1", "windows", true, false, now, now),
            bill, item, payment, billOutbox,
            OutboxMessage.Create("bill_items", "insert", itemId, OutboxPayload.Serialize(item), owner.StaffId, billOutbox.Id),
            OutboxMessage.Create("bill_payments", "insert", paymentId, OutboxPayload.Serialize(payment), owner.StaffId, billOutbox.Id));
        context.SaveChanges();
        return bill;
    }

    private static void ResetUpdateRow(LocalDatabase db, Guid recordId, string replacementPayload)
    {
        using var command = db.Connection.CreateCommand();
        command.CommandText = "update outbox set status='pending', attempts=0, next_attempt_at=null, error_class=null, error_message=null, payload=$payload where record_id=$id and op='update';";
        command.Parameters.AddWithValue("$payload", replacementPayload);
        command.Parameters.AddWithValue("$id", recordId);
        Assert.Equal(1, command.ExecuteNonQuery());
    }

    private static async Task<(long Entries, long Lines, decimal Balanced)> LedgerAsync(Guid billId) => (
        await ScalarAsync<long>("select count(*) from public.journal_entries where bill_id = @id;", ("id", billId)),
        await JournalLineCountAsync(billId),
        await ScalarAsync<decimal>("select coalesce(sum(l.debit - l.credit), 0) from public.journal_lines l join public.journal_entries e on e.id = l.entry_id where e.bill_id = @id;", ("id", billId)));

    private static async Task<object?[]> RowAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync(), "Query returned no row.");
        var values = new object?[reader.FieldCount];
        reader.GetValues(values!);
        return values;
    }

    private static async Task<T> ScalarAsync<T>(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return (T)(await command.ExecuteScalarAsync() ?? throw new InvalidOperationException("Scalar query returned no value."));
    }

    private static async Task<long> JournalLineCountAsync(Guid billId) =>
        await ScalarAsync<long>("select count(*) from public.journal_lines where entry_id in (select id from public.journal_entries where bill_id = @id);", ("id", billId));

    private static async Task ExecuteAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<OwnerHarness> OwnerHarnessAsync()
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            select (select id from public.staff where auth_user_id = '11111111-0000-0000-0000-000000000001'),
                   (select id from public.branches where name = 'Main Branch'),
                   'dddddddd-0000-0000-0000-000000000001'::uuid,
                   public.test_jwt('11111111-0000-0000-0000-000000000001', 'authenticated', null)::text;
            """, connection);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return new OwnerHarness(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3));
    }

    public void Dispose() => _host.Dispose();

    private sealed record OwnerHarness(Guid StaffId, Guid BranchId, Guid DeviceId, string Token);

    private sealed class CancelAfterPatchHandler(CancellationTokenSource cancellation) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            InnerHandler ??= new HttpClientHandler();
            var response = await base.SendAsync(request, cancellationToken);
            if (request.Method == HttpMethod.Patch && response.IsSuccessStatusCode) cancellation.Cancel();
            return response;
        }
    }
}
