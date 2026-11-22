using System.Net;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Salon.Data;
using Salon.Sync;

namespace Salon.Tests;

[Collection("Salon harness")]
public sealed class OutboxPushWorkerHarnessTests : IDisposable
{
    private static readonly Uri SalonRest = new("http://127.0.0.1:3001/");
    private readonly SyncTestHost _host = new();

    [Fact(DisplayName = "SYN-04/SYN-02: real RLS push is parent-first and duplicate sends never repeat ledger triggers")]
    public async Task SYN04_SYN02_RealPostgREST_ParentOrderingAndLedgerDedupe()
    {
        var owner = await OwnerHarnessAsync();
        var billId = UuidV7.NewGuid();
        var itemId = UuidV7.NewGuid();
        var paymentId = UuidV7.NewGuid();
        var now = DateTimeOffset.UtcNow;
        try
        {
            var bill = new Bill(billId, "S31-" + Guid.NewGuid().ToString("N"), owner.BranchId, owner.DeviceId,
                null, null, null, 100m, "none", 0m, 0m, 0m, 100m, "completed", null, null, null, null,
                now, owner.StaffId, now);
            var item = new BillItem(itemId, billId, owner.BranchId, owner.DeviceId, "custom", null, null, null,
                "Sync integration line", 1m, 100m, "none", 0m, 0m, 100m, null, 999m, 99m, 999m,
                now, owner.StaffId, now);
            var payment = new BillPayment(paymentId, billId, owner.BranchId, owner.DeviceId, "cash", 100m,
                null, now, owner.StaffId, now);
            var billPayload = OutboxPayload.Serialize(bill);
            var itemPayload = OutboxPayload.Serialize(item);
            var paymentPayload = OutboxPayload.Serialize(payment);
            var parent = OutboxMessage.Create("bills", "insert", billId, billPayload, owner.StaffId);

            using (var db = _host.OpenInitialized("dedupe"))
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                // Children have lower seq values, but depends_on must hold them until the bill is done.
                context.Outbox.AddRange(
                    OutboxMessage.Create("bill_items", "insert", itemId, itemPayload, owner.StaffId, parent.Id),
                    OutboxMessage.Create("bill_payments", "insert", paymentId, paymentPayload, owner.StaffId, parent.Id),
                    parent);
                context.SaveChanges();

                var order = new RecordingOrderHandler();
                using var http = new HttpClient(order);
                var rest = new SalonRestClient(SalonRest, http);
                var sent = await new OutboxPushWorker(db,
                    new FakeActorSessions().Add(owner.StaffId, owner.Token), rest).PushPendingAsync();
                Assert.Equal(3, sent);
                Assert.Equal(new[] { "bills", "bill_items", "bill_payments" }, order.Tables);
                Assert.All(context.Outbox.AsNoTracking().ToList(), row => Assert.Equal("done", row.Status));

                var entriesBefore = await CountAsync("journal_entries", "bill_id", billId);
                var linesBefore = await JournalLineCountAsync(billId);
                Assert.Equal(2, entriesBefore); // custom item revenue + cash payment
                Assert.Equal(4, linesBefore);

                // A literal duplicate push through the same actor/RLS client must be a no-op.
                await rest.PushInsertsAsync("bills", [billPayload], OwnerSession(owner), CancellationToken.None);
                await rest.PushInsertsAsync("bill_items", [itemPayload], OwnerSession(owner), CancellationToken.None);
                await rest.PushInsertsAsync("bill_payments", [paymentPayload], OwnerSession(owner), CancellationToken.None);
                Assert.Equal(entriesBefore, await CountAsync("journal_entries", "bill_id", billId));
                Assert.Equal(linesBefore, await JournalLineCountAsync(billId));
                Assert.Equal(1, await CountAsync("bills", "id", billId));
                Assert.Equal(1, await CountAsync("bill_items", "id", itemId));
                Assert.Equal(1, await CountAsync("bill_payments", "id", paymentId));
            }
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

    [Fact(DisplayName = "SYN-02/SYN-03: kill after send before done restarts with attempts/backoff and no duplicate")]
    public async Task SYN02_SYN03_KillAfterSend_RestartRepushHasOneServerRow()
    {
        var owner = await OwnerHarnessAsync();
        var branchId = UuidV7.NewGuid();
        var now = new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);
        var payload = OutboxPayload.Serialize(new Branch(branchId, "Sync crash fixture", null, null, true, now, now));
        try
        {
            using (var db = _host.OpenInitialized("crash"))
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                context.Outbox.Add(OutboxMessage.Create("branches", "insert", branchId, payload, owner.StaffId) with
                {
                    Attempts = 4,
                    NextAttemptAt = now,
                });
                context.SaveChanges();
                using var cancellation = new CancellationTokenSource();
                using var http = new HttpClient(new CancelAfterSuccessHandler(cancellation));
                var rest = new SalonRestClient(SalonRest, http);
                var worker = new OutboxPushWorker(db, new FakeActorSessions().Add(owner.StaffId, owner.Token),
                    rest, new FixedTimeProvider(now));
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.PushPendingAsync(cancellation.Token));
                var inflight = context.Outbox.AsNoTracking().Single();
                Assert.Equal("inflight", inflight.Status);
                Assert.Equal(5, inflight.Attempts);
                Assert.Equal(now, inflight.NextAttemptAt);
            }

            using (var restarted = _host.Reopen("crash"))
            using (var context = new SalonDbContext(restarted.CreateContextOptions<SalonDbContext>()))
            {
                var recovered = context.Outbox.AsNoTracking().Single();
                Assert.Equal("pending", recovered.Status);
                Assert.Equal(5, recovered.Attempts);
                Assert.Equal(now, recovered.NextAttemptAt);
                using var http = new HttpClient();
                var rest = new SalonRestClient(SalonRest, http);
                Assert.Equal(1, await new OutboxPushWorker(restarted,
                    new FakeActorSessions().Add(owner.StaffId, owner.Token), rest,
                    new FixedTimeProvider(now)).PushPendingAsync());
                var done = context.Outbox.AsNoTracking().Single();
                Assert.Equal("done", done.Status);
                Assert.Equal(6, done.Attempts);
                Assert.Null(done.NextAttemptAt);
                Assert.Equal(1, await CountAsync("branches", "id", branchId));
            }
        }
        finally
        {
            await ExecuteAsync("delete from public.branches where id = @id;", ("id", branchId));
        }
    }

    [Fact(DisplayName = "SYN-05: real PostgREST produces validation, dependency, conflict and license failures")]
    public async Task SYN05_RealPostgREST_FailureClasses()
    {
        var owner = await OwnerHarnessAsync(); using var http = new HttpClient();
        var rest = new SalonRestClient(SalonRest, http); var session = OwnerSession(owner);
        var billId = UuidV7.NewGuid(); var paymentId = UuidV7.NewGuid(); var now = DateTimeOffset.UtcNow;
        var creditPhone = "038" + Random.Shared.Next(10000000, 99999999).ToString();
        try
        {
            await ExecuteAsync("insert into public.customers (phone,full_name,credit_allowed) values (@phone,'S32 no credit',false);", ("phone", creditPhone));
            await ExecuteAsync("""
                insert into public.bills (id,bill_no,branch_id,device_id,customer_id,subtotal,total,created_by)
                select @bill,@number,@branch,@device,(select id from public.customers where phone = @phone),100,100,@actor;
                """, ("bill", billId), ("number", "S32-" + Guid.NewGuid().ToString("N")),
                ("branch", owner.BranchId), ("device", owner.DeviceId), ("actor", owner.StaffId), ("phone", creditPhone));
            var credit = OutboxPayload.Serialize(new BillPayment(paymentId, billId, owner.BranchId, owner.DeviceId,
                "credit", 100m, null, now, owner.StaffId, now));
            var validation = await CaptureFailure(() => rest.PushInsertsAsync("bill_payments", [credit], session, CancellationToken.None));
            Assert.Equal("P0001", validation.PostgresCode); Assert.Equal(SyncFailureKind.Validation, SyncFailureClassifier.Classify(validation, "bill_payments", false));
            Assert.Contains("credit is not allowed", validation.SafeMessage);

            var orphan = OutboxPayload.Serialize(new ReceivablePayment(UuidV7.NewGuid(), UuidV7.NewGuid(), null,
                owner.BranchId, owner.DeviceId, "cash", 1m, null, null, now, owner.StaffId, now));
            var dependency = await CaptureFailure(() => rest.PushInsertsAsync("receivable_payments", [orphan], session, CancellationToken.None));
            Assert.Equal("23503", dependency.PostgresCode); Assert.Equal(SyncFailureKind.Dependency, SyncFailureClassifier.Classify(dependency, "receivable_payments", false));

            var phone = "039" + Random.Shared.Next(10000000, 99999999).ToString();
            await ExecuteAsync("insert into public.customers (phone,full_name) values (@phone,'S32 conflict');", ("phone", phone));
            var duplicate = OutboxPayload.Serialize(new Customer(UuidV7.NewGuid(), phone, "S32 duplicate", null,
                null, null, false, null, true, owner.DeviceId, owner.StaffId, now, now));
            var conflict = await CaptureFailure(() => rest.PushInsertsAsync("customers", [duplicate], session, CancellationToken.None));
            Assert.Equal("23505", conflict.PostgresCode); Assert.Equal(SyncFailureKind.Conflict, SyncFailureClassifier.Classify(conflict, "customers", false));
            Assert.DoesNotContain(phone, conflict.SafeMessage);
            await ExecuteAsync("delete from public.customers where phone = @phone;", ("phone", phone));

            await ExecuteAsync("update public.app_state set is_read_only = true where id = 1;");
            var branch = OutboxPayload.Serialize(new Branch(UuidV7.NewGuid(), "S32 license", null, null, true, now, now));
            using var db = _host.OpenInitialized("license");
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                context.Outbox.Add(OutboxMessage.Create("branches", "insert", UuidV7.NewGuid(), branch, owner.StaffId)); context.SaveChanges();
            }
            var worker = new OutboxPushWorker(db, new FakeActorSessions().Add(owner.StaffId, owner.Token), rest);
            await worker.PushPendingAsync();
            Assert.True(worker.LicensePaused); // local app_state is deliberately absent; server state decides.
            using var verify = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
            Assert.Equal("license", verify.Outbox.Single().ErrorClass);

            await ExecuteAsync("update public.app_state set is_read_only = false where id = 1; update public.staff set is_active = false where id = @actor;", ("actor", owner.StaffId));
            using var inactiveDb = _host.OpenInitialized("inactive");
            using (var context = new SalonDbContext(inactiveDb.CreateContextOptions<SalonDbContext>()))
            {
                context.Outbox.Add(OutboxMessage.Create("branches", "insert", UuidV7.NewGuid(), branch, owner.StaffId)); context.SaveChanges();
            }
            var inactiveWorker = new OutboxPushWorker(inactiveDb, new FakeActorSessions().Add(owner.StaffId, owner.Token), rest);
            await inactiveWorker.PushPendingAsync();
            Assert.False(inactiveWorker.LicensePaused); Assert.True(inactiveWorker.IsActorPaused(owner.StaffId));
            using var inactiveVerify = new SalonDbContext(inactiveDb.CreateContextOptions<SalonDbContext>());
            Assert.Equal("auth", inactiveVerify.Outbox.Single().ErrorClass);
        }
        finally
        {
            await ExecuteAsync("update public.app_state set is_read_only = false where id = 1; update public.staff set is_active = true where id = @actor; delete from public.branches where name = 'S32 license';", ("actor", owner.StaffId));
            await ExecuteAsync("delete from public.bill_payments where id = @payment; delete from public.bills where id = @bill; delete from public.customers where phone = @phone;",
                ("payment", paymentId), ("bill", billId), ("phone", creditPhone));
        }
    }

    private static async Task<SalonRestException> CaptureFailure(Func<Task> push)
    { var error = await Assert.ThrowsAsync<SalonRestException>(push); Assert.False(string.IsNullOrWhiteSpace(error.SafeMessage)); return error; }
    public void Dispose() => _host.Dispose();

    private static ActorSession OwnerSession(OwnerHarness owner) => new(owner.StaffId, owner.Token);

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

    private static async Task<long> CountAsync(string table, string column, Guid id)
    {
        Assert.Contains(table, new[] { "branches", "bills", "bill_items", "bill_payments", "journal_entries" });
        await using var connection = new NpgsqlConnection(TestDb.ConnString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($@"select count(*) from public.{table} where {column} = @id;", connection);
        command.Parameters.AddWithValue("id", id);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task<long> JournalLineCountAsync(Guid billId)
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            select count(*) from public.journal_lines
            where entry_id in (select id from public.journal_entries where bill_id = @id);
            """, connection);
        command.Parameters.AddWithValue("id", billId);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private static async Task ExecuteAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class OwnerHarness(Guid staffId, Guid branchId, Guid deviceId, string token)
    {
        public Guid StaffId { get; } = staffId;
        public Guid BranchId { get; } = branchId;
        public Guid DeviceId { get; } = deviceId;
        public string Token { get; } = token;
    }

    private sealed class RecordingOrderHandler : DelegatingHandler
    {
        public RecordingOrderHandler() => InnerHandler = new HttpClientHandler();
        public List<string> Tables { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Tables.Add(request.RequestUri!.AbsolutePath.Trim('/'));
            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class CancelAfterSuccessHandler(CancellationTokenSource cancellation) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            SendThenCancelAsync(request, cancellationToken);

        private async Task<HttpResponseMessage> SendThenCancelAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            InnerHandler ??= new HttpClientHandler();
            var response = await base.SendAsync(request, cancellationToken);
            if (response.StatusCode == HttpStatusCode.Created) cancellation.Cancel();
            return response;
        }
    }
}
