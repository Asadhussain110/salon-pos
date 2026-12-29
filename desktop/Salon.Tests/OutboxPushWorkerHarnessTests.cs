using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Salon.Data;
using Salon.Services.Auth;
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

    [Fact(DisplayName = "SYN-03 R5R-4: an interrupted push resets inflight rows for the next attempt")]
    public async Task SYN03_R5R_4_InterruptedPush_ResetsInflight()
    {
        var owner = await OwnerHarnessAsync();
        var branchId = UuidV7.NewGuid();
        var now = new DateTimeOffset(2026, 11, 22, 12, 0, 0, TimeSpan.Zero);
        var payload = OutboxPayload.Serialize(new Branch(branchId, "Interrupt fixture", null, null, true, now, now));
        try
        {
            using var db = _host.OpenInitialized("interrupt");
            using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
            context.Outbox.Add(OutboxMessage.Create("branches", "insert", branchId, payload, owner.StaffId) with
            {
                Attempts = 4,
                NextAttemptAt = now,
            });
            context.SaveChanges();
            using var cancellation = new CancellationTokenSource();
            using var http = new HttpClient(new CancelAfterSuccessHandler(cancellation));
            var worker = new OutboxPushWorker(db, new FakeActorSessions().Add(owner.StaffId, owner.Token),
                new SalonRestClient(SalonRest, http), new FixedTimeProvider(now));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.PushPendingAsync(cancellation.Token));
            Assert.Equal("inflight", context.Outbox.AsNoTracking().Single().Status);
            worker.ResetInflightAfterInterruption();
            var pending = context.Outbox.AsNoTracking().Single();
            Assert.Equal("pending", pending.Status);
            Assert.Equal(5, pending.Attempts);
            Assert.Null(pending.ErrorClass);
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

    [Fact(DisplayName = "SYN-09/SYN-02/SYN-04: two offline PCs reconcile one customer, bills, ledger and dues")]
    public async Task SYN09_SYN02_SYN04_RealPostgREST_TwoPcCustomerRemap()
    {
        var owner = await OwnerHarnessAsync(); var firstCustomer = UuidV7.NewGuid(); var secondCustomer = UuidV7.NewGuid();
        var firstBill = UuidV7.NewGuid(); var secondBill = UuidV7.NewGuid(); var secondDevice = UuidV7.NewGuid();
        var phone = "037" + Random.Shared.Next(10000000, 99999999).ToString();
        try
        {
            await ExecuteAsync("insert into public.devices (id,branch_id,name,bill_prefix,platform) values (@id,@branch,'S34 PC two','S342','windows');", ("id", secondDevice), ("branch", owner.BranchId));
            using var first = _host.OpenInitialized("pc-one"); using var second = _host.OpenInitialized("pc-two");
            SeedOfflineSale(first, owner, owner.DeviceId, "S341", firstCustomer, firstBill, phone, "PC one");
            SeedOfflineSale(second, owner, secondDevice, "S342", secondCustomer, secondBill, phone, "PC two");
            using var http = new HttpClient(); var rest = new SalonRestClient(SalonRest, http);
            Assert.Equal(4, await new OutboxPushWorker(first, new FakeActorSessions().Add(owner.StaffId, owner.Token), rest).PushPendingAsync());
            var secondSent = await new OutboxPushWorker(second, new FakeActorSessions().Add(owner.StaffId, owner.Token), rest).PushPendingAsync();
            using (var diagnose = new SalonDbContext(second.CreateContextOptions<SalonDbContext>()))
                Assert.True(secondSent == 4, string.Join(" | ", diagnose.Outbox.AsNoTracking().Select(row => row.Table + ":" + row.Status + ":" + row.ErrorClass + ":" + row.ErrorMessage)));
            Assert.Equal(4, secondSent);
            using (var verify = new SalonDbContext(second.CreateContextOptions<SalonDbContext>()))
            {
                Assert.Null(verify.Customers.Find(secondCustomer)); Assert.NotNull(verify.Customers.Find(firstCustomer));
                Assert.Equal(firstCustomer, verify.Bills.Find(secondBill)!.CustomerId);
                Assert.All(verify.Outbox.AsNoTracking().ToList(), row => Assert.Equal("done", row.Status));
            }
            Assert.Equal(1L, await ScalarAsync<long>("select count(*) from public.customers where phone=@phone;", ("phone", phone)));
            Assert.Equal(2L, await ScalarAsync<long>("select count(*) from public.bills where customer_id=@customer;", ("customer", firstCustomer)));
            Assert.Equal(0L, await ScalarAsync<long>("select count(*) from public.bills b left join public.customers c on c.id=b.customer_id where b.id in (@first,@second) and c.id is null;", ("first", firstBill), ("second", secondBill)));
            var balanced = await ScalarAsync<decimal>("select coalesce(sum(l.debit-l.credit),0) from public.journal_lines l join public.journal_entries e on e.id=l.entry_id where e.bill_id in (@first,@second);", ("first", firstBill), ("second", secondBill));
            Assert.Equal(0m, balanced);
            Assert.Equal(200m, await ScalarAsync<decimal>("select coalesce(sum(l.debit-l.credit),0) from public.journal_lines l join public.journal_entries e on e.id=l.entry_id join public.ledger_accounts a on a.id=l.account_id where a.code='1100' and e.customer_id=@customer;", ("customer", firstCustomer)));
            var sessions = new FakeActorSessions().Add(owner.StaffId, owner.Token).UseSyncDown(owner.StaffId);
            var pull = new PullWorker(second, sessions, rest); await pull.PullAsync(); Assert.Null(pull.FailureKind);
            Assert.Equal(200m, LocalMirrors.CustomerDues(second).Single(row => row.CustomerId == firstCustomer).Dues);
        }
        finally
        {
            await ExecuteAsync("""
                delete from public.journal_lines where entry_id in (select id from public.journal_entries where bill_id in (@first,@second));
                delete from public.journal_entries where bill_id in (@first,@second);
                delete from public.bill_payments where bill_id in (@first,@second);
                delete from public.bill_items where bill_id in (@first,@second);
                delete from public.bills where id in (@first,@second);
                delete from public.customers where phone=@phone;
                delete from public.devices where id=@device;
                """, ("first", firstBill), ("second", secondBill), ("phone", phone), ("device", secondDevice));
        }
    }

    [Fact(DisplayName = "STF-05/SEC-04: real PostgREST manager sets helper PIN, refuses manager/owner/helper, repeat is harmless")]
    public async Task STF05_RealPostgREST_SetStaffPin_RoleEnforcementAndVerify()
    {
        const string pin = "1357";
        var owner = await OwnerHarnessAsync();
        var managerAuth = Guid.Parse("11111111-0000-0000-0000-000000000002");
        var helperAuth = Guid.Parse("11111111-0000-0000-0000-000000000004");
        var manager = await ScalarAsync<Guid>("select id from public.staff where auth_user_id=@auth;", ("auth", managerAuth));
        var helper = await ScalarAsync<Guid>("select id from public.staff where auth_user_id=@auth;", ("auth", helperAuth));
        var managerToken = await ScalarAsync<string>("select public.test_jwt(@auth,'authenticated',null)::text;", ("auth", managerAuth));
        var helperToken = await ScalarAsync<string>("select public.test_jwt(@auth,'authenticated',null)::text;", ("auth", helperAuth));
        var original = await PrivateAsync(helper);
        try
        {
            using var db = _host.OpenInitialized("rpc-harness");
            SeedLocal(db, manager, "manager", "4210100000002");
            SeedLocal(db, helper, "helper", "4210100000003");
            new StaffPinAdminService(db, new FixedTimeProvider(DateTimeOffset.UtcNow)).SetPin(manager, helper, pin);
            using var http = new HttpClient();
            var rest = new SalonRestClient(SalonRest, http);
            var worker = new OutboxPushWorker(db, new FakeActorSessions().Add(manager, managerToken), rest);
            Assert.Equal(1, await worker.PushPendingAsync());
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                var row = context.Outbox.Single();
                Assert.Equal("done", row.Status);
                Assert.Equal(StaffPinRpc.Scrubbed(helper), row.Payload);
                Assert.False(Leaks(row.Payload, pin));
            }
            Assert.True(await VerifyAsync(managerToken, helper, pin));
            var beforeRepeat = await PrivateAsync(helper);
            Assert.Equal(0, await worker.PushPendingAsync()); // a done row is not sent again
            var afterRepeat = await PrivateAsync(helper);
            Assert.True(beforeRepeat.Hash == afterRepeat.Hash);
            Assert.Equal((beforeRepeat.Failed, beforeRepeat.Locked), (afterRepeat.Failed, afterRepeat.Locked));
            await rest.PushRpcAsync(StaffPinRpc.Function, StaffPinRpc.Params(StaffPinRpc.Envelope(helper, pin)),
                new ActorSession(manager, managerToken), CancellationToken.None);
            Assert.True(await VerifyAsync(managerToken, helper, pin));
            Assert.Equal(1L, await ScalarAsync<long>(
                "select count(*) from public.staff_private where staff_id=@id;", ("id", helper)));

            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                context.Outbox.AddRange(
                    OutboxMessage.Create(StaffPinRpc.Table, "rpc", manager, StaffPinRpc.Envelope(manager, pin), manager),
                    OutboxMessage.Create(StaffPinRpc.Table, "rpc", owner.StaffId, StaffPinRpc.Envelope(owner.StaffId, pin), manager));
                context.SaveChanges();
            }
            Assert.Equal(0, await worker.PushPendingAsync());
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                var refused = context.Outbox.Where(row => row.Status == "dead").ToList();
                Assert.Equal(2, refused.Count);
                Assert.All(refused, row =>
                {
                    Assert.Equal(StaffPinRpc.Scrubbed(row.RecordId), row.Payload);
                    Assert.False(Leaks(row.ErrorMessage, pin, managerToken, helperToken, beforeRepeat.Hash));
                    Assert.False(Leaks(row.ToString(), pin, managerToken, helperToken, beforeRepeat.Hash));
                });
                var deadText = string.Join("|", DeadLetters.List(db, manager)
                    .Select(entry => entry.ToString() + "|" + entry.ServerMessage));
                Assert.False(Leaks(deadText, pin, managerToken, helperToken, beforeRepeat.Hash));
            }

            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                context.Outbox.Add(OutboxMessage.Create(StaffPinRpc.Table, "rpc", helper,
                    StaffPinRpc.Envelope(helper, pin), helper));
                context.SaveChanges();
            }
            var helperWorker = new OutboxPushWorker(db, new FakeActorSessions().Add(helper, helperToken), rest);
            Assert.Equal(0, await helperWorker.PushPendingAsync());
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                var row = context.Outbox.Single(row => row.ActorStaffId == helper);
                Assert.Equal("dead", row.Status);
                Assert.Equal(StaffPinRpc.Scrubbed(helper), row.Payload);
                Assert.False(Leaks(row.ErrorMessage, pin, helperToken, beforeRepeat.Hash));
                Assert.False(Leaks(row.ToString(), pin, helperToken, beforeRepeat.Hash));
            }
        }
        finally
        {
            await RestorePrivateAsync(helper, original);
        }
    }

    [Fact(DisplayName = "STF-05/SYN-06/SEC-06: local set, queued send, scrub and real pull converge on the server hash")]
    public async Task STF05_SYN06_RealPostgREST_LocalSetQueueSendScrubPull()
    {
        const string pin = "2468";
        var owner = await OwnerHarnessAsync();
        var managerAuth = Guid.Parse("11111111-0000-0000-0000-000000000002");
        var helperAuth = Guid.Parse("11111111-0000-0000-0000-000000000004");
        var manager = await ScalarAsync<Guid>("select id from public.staff where auth_user_id=@auth;", ("auth", managerAuth));
        var helper = await ScalarAsync<Guid>("select id from public.staff where auth_user_id=@auth;", ("auth", helperAuth));
        var managerToken = await ScalarAsync<string>("select public.test_jwt(@auth,'authenticated',null)::text;", ("auth", managerAuth));
        var original = await PrivateAsync(helper);
        try
        {
            using var db = _host.OpenInitialized("rpc-e2e");
            SeedLocal(db, manager, "manager", "4210100000002");
            SeedLocal(db, helper, "helper", "4210100000003");
            var localClock = new FixedTimeProvider(DateTimeOffset.UtcNow.AddMinutes(-5));
            new StaffPinAdminService(db, localClock).SetPin(manager, helper, pin);
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                var queued = context.Outbox.Single();
                Assert.Equal("pending", queued.Status);
                Assert.True(queued.Payload.Contains(pin, StringComparison.Ordinal));
            }
            using var http = new HttpClient();
            var rest = new SalonRestClient(SalonRest, http);
            var worker = new OutboxPushWorker(db, new FakeActorSessions().Add(manager, managerToken), rest);
            Assert.Equal(1, await worker.PushPendingAsync());
            var server = await PrivateAsync(helper);
            Assert.False(string.IsNullOrEmpty(server.Hash));
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                var row = context.Outbox.Single();
                Assert.Equal("done", row.Status);
                Assert.Equal(StaffPinRpc.Scrubbed(helper), row.Payload);
                Assert.False(Leaks(row.Payload, pin));
                Assert.False(Leaks(row.ErrorMessage, pin));
            }
            var sessions = (FakeActorSessions)new FakeActorSessions()
                .Add(owner.StaffId, owner.Token).UseSyncDown(owner.StaffId);
            var pull = new PullWorker(db, sessions, rest);
            await pull.PullAsync();
            Assert.Null(pull.FailureKind);
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                var local = context.StaffPrivate.Single(row => row.StaffId == helper);
                Assert.True(local.PinHash == server.Hash);
                Assert.Equal(0, local.PinFailedCount);
                Assert.Null(local.PinLockedUntil);
            }
        }
        finally
        {
            await RestorePrivateAsync(helper, original);
        }
    }

    private static void SeedLocal(LocalDatabase db, Guid id, string role, string cnic)
    {
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        var now = DateTimeOffset.UtcNow;
        context.Staff.Add(new Staff(id, null, role + " name", role, null, null,
            new DateOnly(2026, 1, 1), null, true, now, now));
        context.StaffPrivate.Add(new StaffPrivate(id, cnic, null, 0, null, null, null, now));
        context.SaveChanges();
    }

    private static bool Leaks(string? text, params string?[] secrets) =>
        text is not null && secrets.Any(secret => !string.IsNullOrEmpty(secret) &&
            text.Contains(secret, StringComparison.Ordinal));

    private static async Task<bool> VerifyAsync(string token, Guid staff, string pin)
    {
        using var http = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(SalonRest, "rpc/verify_staff_pin"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = new StringContent(JsonSerializer.Serialize(new { p_staff = staff, p_pin = pin }),
            Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"HTTP {(int)response.StatusCode}");
        return bool.Parse(body);
    }

    private static async Task<(string? Hash, int Failed, DateTimeOffset? Locked, DateTimeOffset UpdatedAt)> PrivateAsync(Guid staff)
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "select pin_hash,pin_failed_count,pin_locked_until,updated_at from public.staff_private where staff_id=@id;", connection);
        command.Parameters.AddWithValue("id", staff);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.IsDBNull(0) ? null : reader.GetString(0), reader.GetInt32(1),
            reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2), reader.GetFieldValue<DateTimeOffset>(3));
    }

    private static async Task RestorePrivateAsync(Guid staff,
        (string? Hash, int Failed, DateTimeOffset? Locked, DateTimeOffset UpdatedAt) original)
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString);
        await connection.OpenAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand("""
            alter table public.staff_private disable trigger trg_staff_private_updated;
            update public.staff_private set pin_hash=@hash,pin_failed_count=@failed,pin_locked_until=@locked,updated_at=@updated where staff_id=@id;
            alter table public.staff_private enable trigger trg_staff_private_updated;
            """, connection, transaction);
        command.Parameters.AddWithValue("hash", (object?)original.Hash ?? DBNull.Value);
        command.Parameters.AddWithValue("failed", original.Failed);
        command.Parameters.AddWithValue("locked", (object?)original.Locked ?? DBNull.Value);
        command.Parameters.AddWithValue("updated", original.UpdatedAt);
        command.Parameters.AddWithValue("id", staff);
        await command.ExecuteNonQueryAsync();
        await transaction.CommitAsync();
    }

    private static void SeedOfflineSale(LocalDatabase db, OwnerHarness owner, Guid deviceId, string prefix, Guid customerId, Guid billId, string phone, string name)
    {
        var now = DateTimeOffset.UtcNow; var itemId = UuidV7.NewGuid(); var paymentId = UuidV7.NewGuid();
        var customer = new Customer(customerId, phone, name, null, null, null, true, null, true, deviceId, owner.StaffId, now, now);
        var bill = new Bill(billId, "S34-" + Guid.NewGuid().ToString("N"), owner.BranchId, deviceId, customerId,
            null, null, 100m, "none", 0m, 0m, 0m, 100m, "completed", null, null, null, null, now, owner.StaffId, now);
        var item = new BillItem(itemId, billId, owner.BranchId, deviceId, "custom", null, null, null,
            "Offline sale", 1m, 100m, "none", 0m, 0m, 100m, null, 0m, 0m, 0m, now, owner.StaffId, now);
        var payment = new BillPayment(paymentId, billId, owner.BranchId, deviceId, "credit", 100m, null, now, owner.StaffId, now);
        var customerOutbox = OutboxMessage.Create("customers", "insert", customerId, OutboxPayload.Serialize(customer), owner.StaffId);
        var billOutbox = OutboxMessage.Create("bills", "insert", billId, OutboxPayload.Serialize(bill), owner.StaffId, customerOutbox.Id);
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        context.AddRange(new Staff(owner.StaffId, null, "Owner", "owner", null, null, DateOnly.FromDateTime(now.Date), null, true, now, now),
            new Branch(owner.BranchId, "Main", null, null, true, now, now),
            new Device(deviceId, owner.BranchId, "PC", prefix, "windows", true, false, now, now), customer, bill, item, payment,
            customerOutbox, billOutbox,
            OutboxMessage.Create("bill_items", "insert", itemId, OutboxPayload.Serialize(item), owner.StaffId, billOutbox.Id),
            OutboxMessage.Create("bill_payments", "insert", paymentId, OutboxPayload.Serialize(payment), owner.StaffId, billOutbox.Id));
        context.SaveChanges();
    }

    private static async Task<T> ScalarAsync<T>(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString); await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return (T)(await command.ExecuteScalarAsync() ?? throw new InvalidOperationException("Scalar query returned no value."));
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
