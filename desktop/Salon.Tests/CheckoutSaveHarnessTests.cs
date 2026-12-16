using System.Diagnostics;
using System.Net;
using Npgsql;
using Salon.Core;
using Salon.Data;
using Salon.Services.Checkout;
using Salon.Services.Licensing;
using Salon.Sync;
using Salon.ViewModels;

namespace Salon.Tests;

public sealed partial class CheckoutSaveTests
{
    private static readonly Uri Rest = new("http://127.0.0.1:3001/");

    [Theory(DisplayName = "SYN-01/SYN-04: checkout interrupts a slow pull or an HTTP push mid-send")]
    [InlineData(true)] [InlineData(false)]
    public async Task SYN01_Save_WriterGate_BoundedAndNoDeadlock(bool slowPull)
    {
        using var db = Open("gate"); var f = Seed(db);
        var save = new CheckoutSaveService(db);
        if (!slowPull) save.Save(Vm(Cart(f)), f.Actor);
        var vm = Vm(Cart(f));
        var delay = new DelayedSync(slowPull);
        using var http = new HttpClient(delay);
        var push = new OutboxPushWorker(db, new FakeActorSessions().Add(f.Actor), new SalonRestClient(Rest, http));
        var loop = new SyncLoop(push, delay, new ActiveLicense(), db, TimeProvider.System);
        var limit = TimeSpan.FromSeconds(2);
        try
        {
            loop.Start();
            await delay.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var timer = Stopwatch.StartNew();
            var result = await Task.Run(() => save.Save(vm, f.Actor)).WaitAsync(limit);
            Assert.True(delay.Interrupted.Task.IsCompletedSuccessfully);
            Assert.True(timer.Elapsed < limit);
            Assert.Equal(vm.Snapshot.CheckoutId, result.BillId);
        }
        finally { await loop.DisposeAsync().AsTask().WaitAsync(limit); }
        using var context = Context(db);
        Assert.Equal(slowPull ? 1 : 2, context.Bills.Count());
        Assert.DoesNotContain(context.Outbox, row => row.Status == "inflight");
    }

    private sealed class DelayedSync(bool pull) : HttpMessageHandler, IPullRunner
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Interrupted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool LicensePaused { get; private set; }
        public void ResumeLicenseAfterTokenRefresh() => LicensePaused = false;
        public SyncFailureKind? FailureKind => null;
        public async Task<PullResult> PullAsync(CancellationToken cancellationToken = default)
        {
            if (pull) await Block(cancellationToken);
            return new(0, 0);
        }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (!pull) await Block(token);
            return new(HttpStatusCode.Created);
        }
        private async Task Block(CancellationToken token)
        {
            Entered.TrySetResult();
            try { await Task.Delay(TimeSpan.FromSeconds(30), token); }
            finally { if (token.IsCancellationRequested) Interrupted.TrySetResult(); }
        }
    }

    [Theory(DisplayName = "BIL-11/SYN-01/D4: offline sale waits for its customer, dead insert blocks checkout")]
    [InlineData(false)] [InlineData(true)]
    public async Task SYN01_R642_OfflineCustomer(bool dead)
    {
        var owner = await HarnessOwnerAsync();
        var device = UuidV7.NewGuid(); var customer = UuidV7.NewGuid();
        var prefix = "R" + device.ToString("N")[^5..].ToUpperInvariant();
        await ExecuteAsync("insert into public.devices (id,branch_id,name,bill_prefix) values (@d,@b,'Probe',@p)",
            ("d", device), ("b", owner.Branch), ("p", prefix));
        try
        {
            var before = await TrialAsync();
            using var db = Open("offline");
            SeedHarnessLocal(db, owner, device, prefix, Guid.NewGuid(), "03001234567", Guid.NewGuid(), "Package");
            Guid parent;
            using (var session = LocalWriteSession.Begin(db, owner.Staff))
            {
                var phone = "038" + Random.Shared.Next(10_000_000, 99_999_999);
                parent = session.Add(new Customer(customer, phone, "Offline", null, null, null,
                    true, null, true, device, owner.Staff, Now, Now), "customers", "insert", customer).Id;
                session.Commit();
            }
            using var command = db.Connection.CreateCommand();
            command.CommandText = dead ? "update outbox set status='dead'" :
                "update outbox set next_attempt_at='9999-12-31T00:00:00+00:00'";
            Assert.Equal(1, command.ExecuteNonQuery());
            var cart = Make(owner); cart.SetCustomer(customer);
            var vm = Pay(db, cart, new PaymentLine("cash", owner.ServicePrice));
            CheckoutSaveResult Save() => new CheckoutSaveService(db).Save(vm, owner.Staff);
            using var context = Context(db);
            if (dead)
            {
                Assert.Throws<CheckoutSaveException>(() => Save());
                Assert.Empty(context.Bills); Assert.Empty(context.BillCounters); Assert.Single(context.Outbox);
                return;
            }
            var saved = Save();
            using var http = new HttpClient();
            var worker = new OutboxPushWorker(db, new FakeActorSessions().Add(owner.Staff, owner.Token),
                new SalonRestClient(Rest, http));
            for (var i = 0; i < 5; i++)
            {
                await worker.PushPendingAsync();
                command.CommandText = "update outbox set next_attempt_at=null where \"table\"<>'customers'";
                command.ExecuteNonQuery();
            }
            var bill = context.Outbox.Single(row => row.Table == "bills");
            Assert.Equal("pending", bill.Status);
            Assert.Equal(parent, bill.DependsOn); Assert.Equal(0, bill.Attempts);
            Assert.Equal(0, await CountAsync("bills", saved.BillId));
            command.CommandText = "update outbox set next_attempt_at=null where \"table\"='customers'";
            Assert.Equal(1, command.ExecuteNonQuery());
            Assert.Equal(4, await worker.PushPendingAsync());
            Assert.Equal(customer, await ScalarAsync<Guid>("select customer_id from public.bills where id=@id", ("id", saved.BillId)));
            Assert.Equal(owner.ServicePrice, await Payment(saved, "cash"));
            await AssertBalance(before.Cash + owner.ServicePrice);
        }
        finally
        {
            await ExecuteAsync("""
                delete from public.journal_entries where bill_id in (select id from public.bills where device_id=@d);
                delete from public.bill_payments where device_id=@d;
                delete from public.bill_items where device_id=@d;
                delete from public.bills where device_id=@d;
                delete from public.customers where id=@c;
                delete from public.devices where id=@d;
                delete from public.audit_log where record_id in (@d::text,@c::text);
                """, ("d", device), ("c", customer));
        }
    }

    [Fact(DisplayName = "SYN-01/SYN-04: non-cooperative pull returns a retryable busy error without writing")]
    public async Task SYN01_R644_StubbornRunner()
    {
        using var db = Open("busy"); var f = Seed(db);
        var vm = Vm(Cart(f)); var service = new CheckoutSaveService(db);
        var pull = new StubbornPull();
        using var http = new HttpClient();
        var push = new OutboxPushWorker(db, new FakeActorSessions(), new SalonRestClient(Rest, http));
        await using (var loop = new SyncLoop(push, pull, new ActiveLicense(), db, TimeProvider.System))
        {
            loop.Start();
            await pull.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var timer = Stopwatch.StartNew();
            var error = await Assert.ThrowsAsync<CheckoutSaveException>(() =>
                Task.Run(() => service.Save(vm, f.Actor, note: "Private Customer")));
            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(2));
            Assert.Equal("Sync is busy. Retry checkout.", error.Message);
            Assert.Contains("sync_busy", error.Blockers);
            Assert.False(db.IsWriteTransactionOpen);
        }
        Assert.False(db.SyncCancellationToken.IsCancellationRequested);
        using var context = Context(db);
        Assert.Empty(context.Bills); Assert.Empty(context.Outbox); Assert.Empty(context.BillCounters);
        Assert.Equal("D1-000001", service.Save(vm, f.Actor).BillNo);
    }

    private sealed class StubbornPull : IPullRunner
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool LicensePaused => false;
        public void ResumeLicenseAfterTokenRefresh() { }
        public SyncFailureKind? FailureKind => null;
        public async Task<PullResult> PullAsync(CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            await Task.Delay(TimeSpan.FromSeconds(3)); // deliberately ignore cancellation
            return new(0, 0);
        }
    }

    [Fact(DisplayName = "BIL-08/D1: invariant money strings round trip through Postgres numeric without a fixed scale")]
    public async Task BIL08_R647_DecimalRoundTrip()
    {
        using var db = Open("scale"); var f = Seed(db);
        var cart = Cart(f);
        cart.SetBillDiscount(DiscountType.Percent, 33.33m, "owner");
        var vm = Pay(db, cart, new PaymentLine("cash", 666.70m));
        new CheckoutSaveService(db).Save(vm, f.Actor);
        using var context = Context(db);
        var payload = context.Outbox.Single(row => row.Table == "bills").Payload;
        using var json = System.Text.Json.JsonDocument.Parse(payload);
        foreach (var (key, amount) in new[] { ("subtotal", 1000m), ("discount_amount", 333.30m), ("total", 666.70m) })
        {
            var value = json.RootElement.GetProperty(key);
            Assert.Equal(System.Text.Json.JsonValueKind.String, value.ValueKind);
            Assert.Equal(amount, decimal.Parse(value.GetString()!, System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(amount, await ScalarAsync<decimal>(
                "select (@payload::jsonb ->> @key)::numeric(12,2)", ("payload", payload), ("key", key)));
        }
    }

    private sealed class ActiveLicense : IIdleLicenseStateProvider
    {
        public LicenseStateResult? Current { get; } = new(
            LicenseState.Active, LicenseState.Active, false, false, true, true, null);
        public void BillOpened() { }
        public Task<LicenseStateResult> RefreshAsync(CancellationToken token) => Task.FromResult(Current!);
        public Task<LicenseStateResult> BillFinishedAndQueuedAsync(CancellationToken token) => Task.FromResult(Current!);
    }

    [Fact(DisplayName = "BIL-08/BIL-09/BIL-10/BIL-11/BIL-12/BIL-13/BIL-19/SYN-01/SYN-04: offline sale, ledger, dues and literal replay")]
    public async Task BIL08_BIL09_SYN04_RealHarness_SaveAndPush()
    {
        var owner = await HarnessOwnerAsync();
        var prefix = "T" + Guid.NewGuid().ToString("N")[..5].ToUpperInvariant();
        var device = UuidV7.NewGuid(); var customer = UuidV7.NewGuid(); var package = UuidV7.NewGuid();
        var phone = "038" + Random.Shared.Next(10_000_000, 99_999_999);
        var packageName = prefix + "-PKG";
        await ExecuteAsync("""
            insert into public.devices (id,branch_id,name,bill_prefix) values (@device,@branch,'Save test',@prefix);
            insert into public.customers (id,phone,full_name,credit_allowed) values (@customer,@phone,'Credit Customer',true);
            insert into public.packages (id,name,price) values (@package,@packageName,1200);
            insert into public.package_items (package_id,service_id,quantity) values (@package,@service,2);
            """, ("device", device), ("branch", owner.Branch), ("prefix", prefix),
            ("customer", customer), ("phone", phone), ("package", package),
            ("packageName", packageName), ("service", owner.Service));
        try
        {
            var before = await TrialAsync();
            CheckoutSaveResult cash;
            using (var offline = Open("harness"))
            {
                SeedHarnessLocal(offline, owner, device, prefix, customer, phone, package, packageName);
                var vm = Pay(offline, Make(owner), new PaymentLine("cash", owner.ServicePrice));
                vm.SetCashTendered(owner.ServicePrice + 100m);
                cash = new CheckoutSaveService(offline, new FixedTimeProvider(Now)).Save(vm, owner.Staff);
            }
            Assert.Equal(0, await CountAsync("bills", cash.BillId));
            using var db = _host.Reopen("harness");
            DateTimeOffset LocalStamp()
            {
                using var check = Context(db);
                return check.Bills.Single(b => b.Id == cash.BillId).SyncedAt;
            }
            Assert.Equal(default, LocalStamp());
            using var http = new HttpClient();
            var worker = new OutboxPushWorker(db, new FakeActorSessions().Add(owner.Staff, owner.Token),
                new SalonRestClient(Rest, http));
            Assert.Equal(3, await worker.PushPendingAsync());
            Assert.Equal(1, await CountAsync("bills", cash.BillId));
            Assert.Equal(1, await CountAsync("bill_items", cash.BillId));
            Assert.Equal(1, await CountAsync("bill_payments", cash.BillId));
            Assert.Equal(cash.BillNo, await ScalarAsync<string>(
                "select bill_no from public.bills where id=@id and device_id=@device and created_by=@actor and created_at=@at",
                ("id", cash.BillId), ("device", device), ("actor", owner.Staff), ("at", Now)));
            Assert.Equal(owner.ServicePrice, await Payment(cash, "cash"));
            var expectedCash = before.Cash + owner.ServicePrice;
            await AssertBalance(expectedCash);
            await CheckOtherSales(db, owner, customer, package, packageName, worker, expectedCash);
            await Replay(db, worker, device);
            var actions = new ReceiptActions(db, () => false);
            using (var local = Context(db))
            {
                var customerBill = local.Bills.First(row => row.CustomerId == customer).Id;
                actions.Share(customerBill, owner.Staff, BillShareChannel.WhatsApp, new RecordingLink());
                actions.Print(cash.BillId, owner.Staff, new RecordingPrinter(), thermal: false);
            }
            Assert.Equal(2, await worker.PushPendingAsync());
            using (var replayShares = db.Connection.CreateCommand())
            {
                replayShares.CommandText = "update outbox set status='pending' where \"table\"='bill_shares'";
                Assert.Equal(2, replayShares.ExecuteNonQuery());
            }
            Assert.Equal(2, await worker.PushPendingAsync());
            Assert.Equal(2L, await ScalarAsync<long>("select count(*) from public.bill_shares where device_id=@device and created_by=@actor and to_address is null and channel in ('print','whatsapp')",
                ("device", device), ("actor", owner.Staff)));
            await AssertBalance(expectedCash + 1600m);
            Assert.Equal(default, LocalStamp()); // a push acknowledgement has no server timestamp
            var sessions = new FakeActorSessions().Add(owner.Staff, owner.Token).UseSyncDown(owner.Staff);
            var pull = new PullWorker(db, sessions, new SalonRestClient(Rest, http));
            await pull.PullAsync();
            Assert.Null(pull.FailureKind);
            var server = await ScalarAsync<DateTime>("select synced_at from public.bills where id=@id", ("id", cash.BillId));
            Assert.NotEqual(default, server);
            Assert.Equal(server, LocalStamp().UtcDateTime);
        }
        finally
        {
            await ExecuteAsync("""
                delete from public.bill_shares where device_id=@device;
                delete from public.journal_entries where bill_id in (select id from public.bills where device_id=@device);
                delete from public.bill_payments where device_id=@device;
                delete from public.bill_items where device_id=@device;
                delete from public.bills where device_id=@device;
                delete from public.packages where id=@package;
                delete from public.customers where id=@customer;
                delete from public.devices where id=@device;
                delete from public.audit_log where record_id in (@device::text,@customer::text,@package::text);
                """, ("package", package), ("customer", customer), ("device", device));
        }
    }

    private static async Task CheckOtherSales(LocalDatabase db, HarnessOwner owner, Guid customer,
        Guid package, string packageName, OutboxPushWorker worker, decimal cash)
    {
        var service = new CheckoutSaveService(db, new FixedTimeProvider(Now));
        Task<decimal> Dues() => OwnerScalarAsync<decimal>(
            "select dues from public.customer_dues_list() where customer_id=@id", ("id", customer));
        var creditCart = Make(owner); creditCart.SetCustomer(customer);
        var credit = service.Save(Pay(db, creditCart, new PaymentLine("credit", owner.ServicePrice)), owner.Staff);
        Assert.Equal(3, await worker.PushPendingAsync());
        Assert.Equal(owner.ServicePrice, await Payment(credit, "credit"));
        Assert.Equal(owner.ServicePrice, await Dues());
        await AssertBalance(cash);

        var mixedCart = new CartViewModel(); mixedCart.AddCustom("Mixed payment", 1000m);
        mixedCart.SetCustomer(customer);
        var mixed = service.Save(Pay(db, mixedCart, new PaymentLine("cash", 400m),
            new PaymentLine("credit", 600m)), owner.Staff);
        Assert.Equal(4, await worker.PushPendingAsync());
        Assert.Equal(400m, await Payment(mixed, "cash"));
        Assert.Equal(600m, await Payment(mixed, "credit"));
        Assert.Equal(owner.ServicePrice + 600m, await Dues());
        await AssertBalance(cash + 400m);

        var pack = Make(owner, new CataloguePackage(package, packageName, 1200m,
            [new CataloguePackageItem(owner.Service, owner.ServiceName, 2m, owner.ServicePrice)]));
        var sale = service.Save(Pay(db, pack, new PaymentLine("cash", 1200m)), owner.Staff);
        Assert.Equal(4, await worker.PushPendingAsync());
        Assert.Equal(2, await ScalarAsync<long>("""
            select count(*) from public.bill_items where bill_id=@id and package_id=@package
            and quantity=1 and unit_price=600 and line_total=600 and staff_id=@actor
            """, ("id", sale.BillId), ("package", package), ("actor", owner.Staff)));
        await AssertBalance(cash + 1600m);

        var free = new CartViewModel(); free.AddCustom("Free", 500m);
        free.SetBillDiscount(DiscountType.Percent, 100m, "owner");
        var gift = service.Save(Pay(db, free), owner.Staff);
        Assert.Equal(2, await worker.PushPendingAsync());
        Assert.Equal(0m, await ScalarAsync<decimal>(
            "select total from public.bills where id=@id and discount_amount=500", ("id", gift.BillId)));
        Assert.Equal(0, await CountAsync("bill_payments", gift.BillId));
        await AssertBalance(cash + 1600m);
    }

    private static async Task Replay(LocalDatabase db, OutboxPushWorker worker, Guid device)
    {
        Task<long> Count(string sql) => ScalarAsync<long>(sql, ("id", device));
        const string entries = "select count(*) from public.journal_entries where device_id=@id";
        const string lines = "select count(*) from public.journal_lines where entry_id in (select id from public.journal_entries where device_id=@id)";
        var before = (await Count(entries), await Count(lines));
        Assert.True(before.Item1 > 0 && before.Item2 > 0);
        using var reset = db.Connection.CreateCommand();
        reset.CommandText = "update outbox set status='pending' where status='done';";
        Assert.Equal(16, reset.ExecuteNonQuery());
        Assert.Equal(16, await worker.PushPendingAsync());
        Assert.Equal(before, (await Count(entries), await Count(lines)));
        Assert.Equal(5, await Count("select count(*) from public.bills where device_id=@id"));
        Assert.Equal(6, await Count("select count(*) from public.bill_items where device_id=@id"));
        Assert.Equal(5, await Count("select count(*) from public.bill_payments where device_id=@id"));
    }

    [Fact(DisplayName = "BIL-17/FIN-05/D6/K9: real PATCH, cash and credit reversal, offline replay and refusal")]
    public async Task BIL17_FIN05_Harness()
    {
        var owner = await HarnessOwnerAsync();
        var device = UuidV7.NewGuid(); var customer = UuidV7.NewGuid();
        var prefix = "V" + device.ToString("N")[^5..].ToUpperInvariant();
        var phone = "038" + Random.Shared.Next(10_000_000, 99_999_999);
        await ExecuteAsync("""
            insert into public.devices (id,branch_id,name,bill_prefix) values (@d,@b,'Void test',@p);
            insert into public.customers (id,phone,full_name,credit_allowed) values (@c,@phone,'Void test',true);
            """, ("d", device), ("b", owner.Branch), ("p", prefix), ("c", customer), ("phone", phone));
        try
        {
            using var db = Open("voids");
            SeedHarnessLocal(db, owner, device, prefix, customer, phone, Guid.NewGuid(), "Package");
            using var http = new HttpClient();
            var rest = new SalonRestClient(Rest, http);
            var worker = new OutboxPushWorker(db, new FakeActorSessions().Add(owner.Staff, owner.Token), rest);
            var actions = new ReceiptActions(db, () => false);
            Guid Save(string method)
            {
                var cart = Make(owner); cart.SetCustomer(customer);
                var vm = Pay(db, cart, new PaymentLine(method, owner.ServicePrice));
                return new CheckoutSaveService(db).Save(vm, owner.Staff).BillId;
            }
            Task<decimal> Dues() => OwnerScalarAsync<decimal>(
                "select dues from public.customer_dues_list(false) where customer_id=@c", ("c", customer));
            var before = await TrialAsync(); var prior = await Dues();
            foreach (var (method, offline) in new[] { ("cash", false), ("credit", false), ("cash", true) })
            {
                var id = Save(method);
                if (!offline)
                {
                    Assert.Equal(3, await worker.PushPendingAsync());
                    await AssertBalance(before.Cash + (method == "cash" ? owner.ServicePrice : 0));
                    Assert.Equal(prior + (method == "credit" ? owner.ServicePrice : 0), await Dues());
                }
                await actions.VoidAsync(id, owner.Staff, "duplicate");
                if (offline) Assert.Equal(0, await CountAsync("bills", id));
                Assert.Equal(offline ? 4 : 1, await worker.PushPendingAsync());
                await actions.VoidAsync(id, owner.Staff, "duplicate");
                Assert.Equal(0, await worker.PushPendingAsync());
                Assert.Equal("void", await ScalarAsync<string>("select status from public.bills where id=@id", ("id", id)));
                Assert.True(await ScalarAsync<bool>("""
                    select count(*) > 0 and count(*) = 2 * count(distinct reverses_entry_id)
                    from public.journal_entries where bill_id=@id
                    """, ("id", id)));
                var late = await Assert.ThrowsAsync<PostgresException>(() => ExecuteAsync("""
                    insert into public.receivable_payments(customer_id,bill_id,branch_id,device_id,method,amount)
                    values (@c,@id,@b,@d,'cash',1)
                    """, ("c", customer), ("id", id), ("b", owner.Branch), ("d", device)));
                Assert.Equal("Cannot settle a void bill.", late.MessageText);
                Assert.Equal(prior, await Dues());
                await AssertBalance(before.Cash);
            }
            var writtenOff = Save("credit");
            Assert.Equal(3, await worker.PushPendingAsync());
            await ExecuteAsync("""
                insert into public.receivable_writeoffs(customer_id,bill_id,branch_id,device_id,amount,reason)
                values (@c,@id,@b,@d,1,'uncollectible')
                """, ("c", customer), ("id", writtenOff), ("b", owner.Branch), ("d", device));
            async Task Refused(Guid bill)
            {
                var refused = await Assert.ThrowsAsync<SalonRestException>(() => rest.PushUpdateAsync("bills", bill,
                    """{"status":"void","void_reason":"duplicate"}""", new ActorSession(owner.Staff, owner.Token), default));
                Assert.Equal("Cannot void a bill with a dues payment or write-off.", refused.SafeMessage);
                Assert.Equal("completed", await ScalarAsync<string>("select status from public.bills where id=@id", ("id", bill)));
            }
            await Refused(writtenOff);
            var blocked = Save("credit");
            Assert.Equal(3, await worker.PushPendingAsync());
            using (var session = LocalWriteSession.Begin(db, owner.Staff))
            {
                var receipt = new ReceivablePayment(UuidV7.NewGuid(), customer, blocked, owner.Branch, device,
                    "cash", 1, null, null, DateTimeOffset.UtcNow, owner.Staff, default);
                session.Add(receipt, "receivable_payments", "insert", receipt.Id);
                session.Commit();
            }
            Assert.Equal(1, await worker.PushPendingAsync());
            await Assert.ThrowsAsync<CheckoutSaveException>(() => actions.VoidAsync(blocked, owner.Staff, "duplicate"));
            await Refused(blocked);
            await AssertBalance(before.Cash + 1);
        }
        finally
        {
            await ExecuteAsync("""
                delete from public.journal_entries where bill_id in (select id from public.bills where device_id=@d);
                delete from public.audit_log where table_name='bills' and record_id in
                    (select id::text from public.bills where device_id=@d);
                delete from public.receivable_writeoffs where device_id=@d;
                delete from public.audit_log where table_name='receivable_writeoffs'
                    and coalesce(new_data,old_data)->>'device_id'=@d::text;
                delete from public.receivable_payments where device_id=@d;
                delete from public.bill_payments where device_id=@d;
                delete from public.bill_items where device_id=@d;
                delete from public.bills where device_id=@d;
                delete from public.customers where id=@c;
                delete from public.devices where id=@d;
                delete from public.audit_log where record_id in (@d::text,@c::text);
                """, ("d", device), ("c", customer));
        }
    }

    private static async Task AssertBalance(decimal expectedCash)
    {
        var trial = await TrialAsync();
        Assert.Equal(trial.Debit, trial.Credit);
        Assert.Equal(expectedCash, trial.Cash);
    }
    private static Task<decimal> Payment(CheckoutSaveResult bill, string method) =>
        ScalarAsync<decimal>("select amount from public.bill_payments where bill_id=@id and method=@method",
            ("id", bill.BillId), ("method", method));

    private static CartViewModel Make(HarnessOwner owner, CataloguePackage? package = null)
    {
        var cart = new CartViewModel();
        cart.SetStaffDirectory([new CheckoutStaff(owner.Staff, "Owner")]);
        if (package is null) cart.AddService(owner.Service, owner.ServiceName, owner.ServicePrice);
        else cart.AddPackage(package);
        foreach (var line in cart.Snapshot.Lines) cart.AssignHelper(line.LineId, owner.Staff);
        return cart;
    }
    private static CheckoutPaymentViewModel Pay(LocalDatabase db, CartViewModel cart, params PaymentLine[] lines)
    {
        var vm = new CheckoutPaymentViewModel(cart, new LocalCreditLookup(db).Find, new LocalTaxSettings(db).Read);
        vm.SetPayments(lines);
        return vm;
    }

    private static async Task<HarnessOwner> HarnessOwnerAsync()
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString); await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""
            select (select id from public.staff where auth_user_id='11111111-0000-0000-0000-000000000001'),
                   (select id from public.branches where name='Main Branch'),
                   (select id from public.services where name='Haircut'),
                   (select name from public.services where name='Haircut'),
                   (select price from public.services where name='Haircut'),
                   public.test_jwt('11111111-0000-0000-0000-000000000001','authenticated',null)::text;
            """, connection);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return new HarnessOwner(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2),
            reader.GetString(3), reader.GetDecimal(4), reader.GetString(5));
    }
    private static void SeedHarnessLocal(LocalDatabase db, HarnessOwner owner, Guid device, string prefix,
        Guid customer, string phone, Guid package, string packageName)
    {
        using var context = Context(db);
        context.Staff.Add(new Staff(owner.Staff, null, "Owner", "owner", null, null, new DateOnly(2026, 1, 1), null, true, Now, Now));
        context.StaffBranches.Add(new StaffBranch(owner.Staff, owner.Branch));
        context.Branches.Add(new Branch(owner.Branch, "Main", null, null, true, Now, Now));
        context.Devices.Add(new Device(device, owner.Branch, "Save test", prefix, "windows", false, false, Now, Now));
        context.Services.Add(new Service(owner.Service, null, owner.ServiceName, owner.ServicePrice, 30, true, "local", null, Now, Now));
        context.Customers.Add(new Customer(customer, phone, "Credit Customer", null, null, null, true, null, true, device, owner.Staff, Now, Now));
        context.Packages.Add(new Package(package, packageName, null, 1200m, true, "local", null, Now, Now));
        context.PackageItems.Add(new Salon.Data.PackageItem(package, owner.Service, 2m));
        context.SaveChanges();
        DeviceIdentityStore.Activate(db, device);
    }
    private static async Task<(decimal Debit, decimal Credit, decimal Cash)> TrialAsync()
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString); await connection.OpenAsync();
        await SetOwnerAsync(connection);
        await using var command = new NpgsqlCommand("""
            select coalesce(sum(debit),0),coalesce(sum(credit),0),
                   coalesce(sum(case when code='1000' then debit-credit else 0 end),0)
            from public.rpt_trial_balance(@asOf,null);
            """, connection);
        command.Parameters.AddWithValue("asOf", DateTimeOffset.UtcNow.AddDays(1));
        await using var reader = await command.ExecuteReaderAsync(); Assert.True(await reader.ReadAsync());
        return (reader.GetDecimal(0), reader.GetDecimal(1), reader.GetDecimal(2));
    }
    private static async Task<T> OwnerScalarAsync<T>(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString); await connection.OpenAsync();
        await SetOwnerAsync(connection);
        return await ScalarOnAsync<T>(connection, sql, parameters);
    }
    private static async Task SetOwnerAsync(NpgsqlConnection connection)
    {
        await using var command = new NpgsqlCommand(
            "set role authenticated; select set_config('request.jwt.claims',@claims,false);", connection);
        command.Parameters.AddWithValue("claims", "{\"sub\":\"11111111-0000-0000-0000-000000000001\",\"role\":\"authenticated\"}");
        await command.ExecuteNonQueryAsync();
    }
    private static async Task<long> CountAsync(string table, Guid id)
    {
        Assert.Contains(table, new[] { "bills", "bill_items", "bill_payments" });
        return await ScalarAsync<long>($"select count(*) from public.{table} where {(table == "bills" ? "id" : "bill_id")}=@id", ("id", id));
    }
    private static async Task<T> ScalarAsync<T>(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString); await connection.OpenAsync();
        return await ScalarOnAsync<T>(connection, sql, parameters);
    }
    private static async Task<T> ScalarOnAsync<T>(NpgsqlConnection connection, string sql,
        (string Name, object Value)[] parameters)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return (T)(await command.ExecuteScalarAsync() ?? throw new InvalidOperationException("No scalar value."));
    }
    private static async Task ExecuteAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(TestDb.ConnString); await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync();
    }
    private sealed record HarnessOwner(Guid Staff, Guid Branch, Guid Service, string ServiceName,
        decimal ServicePrice, string Token);

}
