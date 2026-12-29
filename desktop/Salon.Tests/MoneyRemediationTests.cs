using Microsoft.EntityFrameworkCore;
using Salon.Data;
using Salon.Sync;
using Salon.ViewModels;

namespace Salon.Tests;

public sealed partial class CheckoutSaveTests
{
    [Fact]
    public async Task UXX03_B04_LoadingOffline()
    {
        using var db = Open("loading"); var f = Seed(db);
        var turn = new TaskCompletionSource();
        var vm = new MoneyScreenViewModel(Expenses(db, f.Actor), "owner", () => true,
            new FakeActorSessions(), new RecordingRestClient(), _ => { }, () => turn.Task, () => false);
        vm.Page = "Expenses";
        Assert.Contains("Loading", vm.Message);
        Assert.Contains("Offline", vm.Availability);
        Assert.False(vm.Browsing);
        turn.SetResult();
        await vm.Loaded;
        Assert.True(vm.Browsing);
        Assert.NotEmpty(vm.Fields);
    }

    [Fact]
    public async Task SYN05_B06_BlockedPage()
    {
        using var db = Open("issues"); var f = Seed(db); var vm = Expenses(db, f.Actor);
        var writable = true;
        MoneyScreenViewModel Screen(string role) => new(vm, role, () => writable, new FakeActorSessions(),
            new RecordingRestClient(), _ => { }) { Page = "Sync issues" };
        Assert.DoesNotContain("Sync issues", Screen("helper").Menu);
        Assert.True(vm.SaveSupplier(new("Depot")));
        using var c = Context(db);
        Assert.True(vm.Buy(vm.Suppliers.Single().Id, [new("Oil", "consumable", 1, 20)]));
        c.Database.ExecuteSqlRaw("update outbox set status='dead' where [table]='suppliers'");
        var screen = Screen("manager");
        Assert.Contains(screen.History, x => x.Contains("purchases") && x.Contains("dependency"));
        writable = false; screen.Extra!.Execute(null);
        Assert.Single(c.Outbox.Where(x => x.Status == "dead"));
        writable = true; screen.Extra.Execute(null);
        Assert.Empty(c.Outbox.Where(x => x.Status == "dead"));
        c.Database.ExecuteSqlRaw("update outbox set status='dead' where [table]='suppliers'");
        screen.Refresh.Execute(null);
        screen.Fields[1].Text = "Verified at supplier";
        screen.Review.Execute(null);
        await screen.ConfirmAsync();
        Assert.True(DeadLetters.List(db, f.Actor, table: "suppliers").Single().Resolved);
    }

    [Fact]
    public void FIN10_B08_CategoryEnvelope()
    {
        using var db = Open("typed"); var f = Seed(db);
        Assert.True(Expenses(db, f.Actor).AddCategory("5651", "Uniforms"));
        using var c = Context(db);
        var row = Assert.Single(c.Outbox);
        Assert.Equal(row.Payload, OutboxMessage.Create(row.Table, "insert", row.RecordId, row.Payload, f.Actor).Payload);
        foreach (var op in new[] { "insert", "update" })
            Assert.Throws<ArgumentException>(() => OutboxMessage.Create(row.Table, op, row.RecordId, "{}", f.Actor));
    }

    [Fact]
    public async Task FIN12_FIN10_B01_B07_Directory()
    {
        using var db = Open("directory"); var f = Seed(db);
        var supplier = Guid.NewGuid(); var category = Guid.NewGuid();
        var client = new FakePullClient((r, _) => r.Table switch
        {
            "supplier_directory" => [$$"""{"id":"{{supplier}}","name":"Depot","phone":null,"address":null,"notes":null,"is_active":true}"""],
            "expense_directory" => [$$"""{"id":"{{category}}","code":"5651","name":"Uniforms","is_active":true}"""],
            _ => []
        });
        var pull = new PullWorker(db, new FakeActorSessions().Add(f.Actor).UseSyncDown(f.Actor), client);
        await pull.PullAsync();
        var vm = Expenses(db, f.Actor);
        Assert.Equal("Uniforms", Assert.Single(vm.CustomCategories).Name);
        Assert.Equal(supplier, Assert.Single(vm.Suppliers).Id);
        Assert.True(vm.Buy(supplier, [new("Oil", "consumable", 1, 50)]));
        Assert.True(vm.Save("5651", "Apron", 10, "other"));
        Assert.Equal("Depot", Assert.Single(vm.SupplierBalances).Name);
        Assert.True(vm.SaveSupplier(new("Local", Id: supplier)));
        await pull.PullAsync();
        Assert.Equal("Local", Assert.Single(vm.Suppliers).Name);
    }

    [Theory, InlineData("Purchases"), InlineData("Suppliers"), InlineData("Dues"), InlineData("Salary"), InlineData("Advances")]
    public void LIC03_B11_B12_ReadOnly(string page)
    {
        using var db = Open("read-only"); var f = Seed(db); OnCredit(db, f);
        var vm = Expenses(db, f.Actor);
        Assert.True(vm.SaveSupplier(new("Depot")));
        var launched = false;
        var screen = new MoneyScreenViewModel(vm, "owner", () => false,
            new FakeActorSessions(), new RecordingRestClient(), _ => launched = true) { Page = page };
        if (page is "Salary" or "Advances") { Assert.False(screen.Empty); return; }
        if (page == "Suppliers") screen.Fields[0].Selected = screen.Fields[0].Choices!.Last();
        var before = screen.Fields.Select(x => x.Text).ToArray();
        screen.Extra!.Execute(null);
        Assert.False(launched);
        Assert.Equal(before, screen.Fields.Select(x => x.Text));
    }

    [Theory, InlineData("report"), InlineData("helper"), InlineData("stale")]
    public Task FIN14_A13_A14_Balances(string check) => WithTill(async (db, owner, device, _, worker, clock) =>
    {
        using var c = Context(db); var b = owner.Branch;
        await SeedDay(c, owner, device);
        var (helper, jwt) = await BranchActor(db, b, "helper");
        var cart = Make(owner with { ServicePrice = 700 }); cart.SetCustomer(b);
        var bill = new CheckoutSaveService(db, clock).Save(Pay(db, cart, new PaymentLine("credit", 700)), owner.Staff).BillId;
        Assert.True(Expenses(db, owner.Staff).WriteOff(bill, 100, "private"));
        Assert.Equal(4, await worker.PushPendingAsync());
        var rest = new SalonRestClient(Rest);
        if (check == "stale")
        {
            var receipt = new ReceivablePayment(Guid.NewGuid(), b, bill, b, device, "other", 601, null, null, Now, helper, default);
            Assert.Equal("P0001", (await Assert.ThrowsAsync<SalonRestException>(() => rest.PushInsertsAsync(
                "receivable_payments", [OutboxPayload.Serialize(receipt)], new(helper, jwt), default))).PostgresCode);
            var other = await ScalarAsync<Guid>("select branch_id from staff_branches where staff_id=@h and branch_id<>@b limit 1",
                ("h", helper), ("b", b));
            Assert.Equal("P0001", (await Assert.ThrowsAsync<SalonRestException>(() => rest.PushInsertsAsync(
                "receivable_payments", [OutboxPayload.Serialize(receipt with { BranchId = other, Amount = 1 })],
                new(helper, jwt), default))).PostgresCode);
            Assert.Equal(600, await OwnerScalarAsync<decimal>("select dues from customer_dues_list() where customer_id=@b", ("b", b)));
            Assert.Equal(0, await OwnerScalarAsync<decimal>("select sum(debit-credit) from rpt_trial_balance(now(),@b)", ("b", b)));
            return;
        }
        using var fresh = Open("helper-mirror");
        var sessions = new FakeActorSessions().Add(helper, jwt).UseSyncDown(helper);
        var pull = new PullWorker(fresh, sessions, rest);
        await pull.PullAsync(); Assert.Null(pull.FailureKind);
        using var mirror = Context(fresh);
        Assert.Empty(mirror.ReceivableWriteoffs);
        if (check == "report")
        {
            var other = mirror.StaffBranches.First(x => x.StaffId == helper && x.BranchId != b).BranchId;
            var pc = Guid.NewGuid();
            mirror.Devices.Add(mirror.Devices.Single(x => x.Id == device) with { Id = pc, BranchId = other, BillPrefix = "X9" });
            mirror.SaveChanges();
            DeviceIdentityStore.Activate(fresh, pc);
            Assert.Empty(Expenses(fresh, helper).DueBills(b));
            var screen = new MoneyScreenViewModel(Expenses(fresh, helper), "helper", () => true, sessions, rest, _ => { }) { Page = "Dues" };
            Assert.Contains(screen.History, line => line.Contains("Salon") && line.Contains("Test") && line.Contains("600"));
            var reports = await rest.PullPageAsync(new("salon_dues", null, null, null, null, ["customer_id"]),
                new(helper, jwt), default);
            Assert.Contains(reports, row => row.Contains(b.ToString()) && row.Contains("600"));
            return;
        }
        Assert.Equal(600, LocalMirrors.CustomerOpenBills(fresh, b).Single().Balance);
        Assert.Equal(600, LocalMirrors.CustomerDues(mirror, branch: b).Single(x => x.CustomerId == b).Dues);
    });

    private static Fixture SeedWithTill(LocalDatabase db)
    {
        var f = Seed(db);
        using var c = Context(db);
        // An already synced open till leaves the outbox available for exact operation counts.
        c.TillSessions.Add(new(Guid.NewGuid(), f.Branch, f.Device, Now, f.Actor, 5000, null,
            null, null, null, null, null, null, null, Now, Now, Now));
        c.SaveChanges();
        return f;
    }

    [Theory, InlineData("suppliers"), InlineData("ledger_accounts")]
    public async Task SYN06_A01_PushOnly(string table)
    {
        using var db = Open("pushonly"); var f = Seed(db); using var c = Context(db);
        var vm = Expenses(db, f.Actor);
        Assert.True(table == "suppliers" ? vm.SaveSupplier(new("Vendor")) : vm.AddCategory("5650", "Uniforms"));
        var sessions = new FakeActorSessions().Add(f.Actor).UseSyncDown(f.Actor);
        foreach (var status in new[] { "pending", "inflight", "dead" })
        {
            c.Outbox.ExecuteUpdate(s => s.SetProperty(x => x.Status, status));
            var pull = new PullWorker(db, sessions, new FakePullClient((_, _) => []));
            await pull.PullAsync();
            Assert.Null(pull.FailureKind);
        }
    }

    [Theory, InlineData(false), InlineData(true)]
    public async Task FIN10_A02_CategoryCollision(bool previouslyDead)
    {
        var canonical = Guid.NewGuid();
        try
        {
            await WithTill(async (db, owner, _, _, worker, _) =>
            {
                var code = await ScalarAsync<string>("select n::text from generate_series(5650,5699) n except select code from ledger_accounts limit 1");
                await ExecuteAsync("insert into ledger_accounts(id,code,name,type,is_system) values (@id,@c,'Uniforms','expense',false)",
                    ("id", canonical), ("c", code));
                var lookup = new PullPageRequest("expense_directory", null, null, null, null, ["id"]);
                var directory = await new SalonRestClient(Rest).PullPageAsync(lookup, new(owner.Staff, owner.Token), default);
                Assert.Contains(directory, x => x.Contains(canonical.ToString()));
                var vm = Expenses(db, owner.Staff);
                Assert.True(vm.AddCategory(code, "Uniforms"));
                Assert.True(vm.Save(code, "Aprons", 80, "other"));
                using var c = Context(db);
                if (previouslyDead)
                    Assert.Equal(1, c.Database.ExecuteSqlRaw("update outbox set status='dead',error_class='conflict' where [table]='ledger_accounts'"));
                for (int i = 0; i < 2; i++)
                {
                    if (i == 1) Assert.Equal(2, c.Database.ExecuteSqlRaw("update outbox set status='pending'"));
                    await worker.PushPendingAsync();
                    Assert.Empty(DeadLetters.List(db, owner.Staff));
                    Assert.Equal(canonical, Assert.Single(vm.CustomCategories).Id);
                    Assert.Equal(2, c.Outbox.Count(x => x.Status == "done"));
                    Assert.Equal(1, await ScalarAsync<long>("select count(*) from journal_entries where branch_id=@b", ("b", owner.Branch)));
                    Assert.Equal(0, await OwnerScalarAsync<decimal>("select sum(debit-credit) from rpt_trial_balance(now(),@b)", ("b", owner.Branch)));
                }
            });
        }
        finally { await ExecuteAsync("delete from ledger_accounts where id=@id", ("id", canonical)); }
    }

    [Theory, InlineData("5300"), InlineData("5310")]
    public Task FIN10_A03_Payroll(string code) => WithTill(async (db, owner, device, _, _, clock) =>
    {
        var (manager, jwt) = await BranchActor(db, owner.Branch, "manager");
        var allowed = Expenses(db, manager).Save(code, "Payroll", 100, "bank_transfer");
        var row = new Expense(UuidV7.NewGuid(), owner.Branch, device, code, "Payroll", 100, "paid",
            "bank_transfer", null, null, clock.Now, manager, default);
        var error = await Record.ExceptionAsync(() => new SalonRestClient(Rest).PushInsertsAsync("expenses",
            [OutboxPayload.Serialize(row)], new(manager, jwt), default));
        Assert.True(!allowed && error is SalonRestException { PostgresCode: "42501" },
            $"local={allowed}, server accepted={error == null}");
        Assert.Equal(0, await ScalarAsync<long>("select count(*) from journal_entries where branch_id=@b", ("b", owner.Branch)));
    });

    [Fact]
    public Task FIN17_A04_Recovery() => WithTill(async (db, owner, _, _, worker, _) =>
    {
        var vm = Expenses(db, owner.Staff);
        var sessions = new FakeActorSessions().Add(owner.Staff, owner.Token);
        var rest = new SalonRestClient(Rest);
        Assert.True(vm.Advance(owner.Staff, 100, "other"));
        Assert.Equal(1, await worker.PushPendingAsync());
        var pay = vm.Payment(owner.Staff, "salary", 200, 100, "bank_transfer");
        Assert.True(await pay.SubmitAsync(sessions, rest), vm.Error);
        Assert.False(await vm.Payment(owner.Staff, "salary", 100, 1, "other").SubmitAsync(sessions, rest));
        Assert.True(await pay.SubmitAsync(sessions, rest), vm.Error);
        Assert.Equal(1, await ScalarAsync<long>("select count(*) from salary_payments where branch_id=@b", ("b", owner.Branch)));
        Assert.Equal(0, await OwnerScalarAsync<decimal>("select sum(debit-credit) from rpt_trial_balance(now(),@b)", ("b", owner.Branch)));
    });

    [Theory, InlineData(true), InlineData(false)]
    public async Task FIN17_A05_A06_Session(bool rejected)
    {
        using var db = Open("salary-session"); var f = Seed(db);
        var rest = new RecordingRestClient { Failure = _ => rejected
            ? new SalonRestException("salary_payments", System.Net.HttpStatusCode.BadRequest, "P0001")
            : new HttpRequestException() };
        var generation = 0;
        MoneyScreenViewModel Start(int session) => new(new ExpenseViewModel(db, f.Actor, new FixedTimeProvider(Now),
            () => generation == session), "owner", () => generation == session,
            new FakeActorSessions().Add(f.Actor), rest, _ => { }) { Page = "Salary" };
        var screen = Start(0);
        screen.Fields[2].Text = "100"; screen.Fields[4].Selected = screen.Fields[4].Choices![1];
        screen.Review.Execute(null); await screen.ConfirmAsync();
        Assert.Equal(rejected, screen.CanCancel);
        Assert.Equal(!rejected, screen.Reviewing);
        typeof(MoneyScreenViewModel).GetMethod("EndSession",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(screen, null);
        Assert.Empty(screen.Fields); Assert.Empty(screen.Summary);
        generation++;
        var next = Start(1);
        Assert.Equal(!rejected, next.Reviewing);
        if (rejected) { Assert.True(next.CanReview); return; }
        Assert.False(next.CanCancel);
        var forged = Expenses(db, f.Actor).Payment(f.Actor, "bonus", 10, 0, "other");
        Assert.False(await forged.SubmitAsync(new FakeActorSessions().Add(f.Actor), rest));
        Assert.Single(rest.Batches);
        rest.Failure = null;
        await next.ConfirmAsync();
        Assert.Equal(rest.Batches[0].Payloads.Single(), rest.Batches[1].Payloads.Single());
        Assert.True(Start(1).CanReview);
    }

    [Fact]
    public void SYN05_A07_BlockedTree()
    {
        using var db = Open("blocked"); var f = Seed(db); using var c = Context(db);
        var vm = Expenses(db, f.Actor);
        var id = Guid.NewGuid();
        c.Products.Add(new(id, null, "Oil", null, 20, true, 0, true, Now, Now));
        c.Outbox.Add(OutboxMessage.Create("products", "insert", id, OutboxPayload.Serialize(c.Products.Local.Single(p => p.Id == id)),
            f.Actor) with { Status = "dead", ErrorClass = "validation" });
        c.SaveChanges();
        Assert.True(vm.SaveSupplier(new("Depot")));
        Assert.True(vm.Buy(vm.Suppliers.Single().Id, [new("Oil", "stock", 2, 10, id)], 5, "other"));
        var screen = new MoneyScreenViewModel(vm, "owner", () => true, new FakeActorSessions(),
            new RecordingRestClient(), _ => { }) { Page = "Sync issues" };
        foreach (var table in new[] { "purchases", "purchase_items", "payable_payments" })
            Assert.Contains(screen.History, line => line.Contains(table) && line.Contains("dependency"));
        Assert.Equal(3, DeadLetters.List(db, f.Actor, errorClass: "dependency").Count);
    }

    [Fact]
    public async Task SYN06_A08_ExpenseVisibility()
    {
        using var db = Open("cursor"); var f = Seed(db); using var c = Context(db);
        var helper = Guid.NewGuid();
        c.Staff.Add(c.Staff.Single() with { Id = helper, Role = "helper" });
        c.StaffBranches.Add(new(helper, f.Branch)); c.SaveChanges();
        var sessions = new FakeActorSessions().Add(helper).Add(f.Actor).UseSyncDown(helper);
        async Task Pull(Guid actor, DateTimeOffset stamp)
        {
            var exp = new Expense(UuidV7.NewGuid(), f.Branch, f.Device, "5400", "Tea", 5, "paid", "cash",
                null, null, stamp, actor, stamp);
            var fake = new FakePullClient((r, _) => r.Table == "expenses" && !(r.Since > stamp)
                ? [System.Text.Json.JsonSerializer.Serialize(exp, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower })] : []);
            var worker = new PullWorker(db, sessions.UseSyncDown(actor), fake);
            await worker.PullAsync();
            Assert.Null(worker.FailureKind);
        }
        await Pull(helper, Now);
        await Pull(f.Actor, Now.AddHours(-2));
        Assert.Equal(2, c.Expenses.Count());
    }

    [Fact]
    public Task FIN11_A09_ServerCap() => WithTill(async (db, owner, device, _, worker, clock) =>
    {
        var vm = Expenses(db, owner.Staff);
        Assert.True(vm.Save("5100", "Rent", 100, null, Due));
        var id = Assert.Single(vm.Payables).Bill.Id;
        Assert.True(vm.Pay(id, 60, "other"));
        Assert.Equal(2, await worker.PushPendingAsync());
        var rest = new SalonRestClient(Rest);
        Task Pay(Guid key, decimal n) => rest.PushInsertsAsync("payable_payments",
            [OutboxPayload.Serialize(new PayablePayment(key, id, null, owner.Branch, device, n, "other",
                null, null, clock.Now, owner.Staff, default))], new(owner.Staff, owner.Token), default);
        Assert.Equal("P0001", (await Assert.ThrowsAsync<SalonRestException>(() => Pay(Guid.NewGuid(), 60))).PostgresCode);
        var last = Guid.NewGuid();
        await Pay(last, 40); await Pay(last, 40);
        Assert.Equal(100, await ScalarAsync<decimal>("select sum(amount) from payable_payments where expense_id=@i", ("i", id)));
        Assert.Equal(0, await OwnerScalarAsync<decimal>("select sum(debit-credit) from rpt_trial_balance(now(),@b)", ("b", owner.Branch)));
    });

    [Fact]
    public async Task FIN12_A10_Free()
    {
        Guid supplier = default;
        try
        {
            await WithTill(async (db, owner, _, _, worker, _) =>
            {
                var vm = Expenses(db, owner.Staff);
                Assert.True(vm.SaveSupplier(new("Samples")));
                supplier = vm.Suppliers.Single().Id;
                Assert.False(vm.Buy(supplier, [new("Bad", "stock", 1, -1)]));
                Assert.True(vm.Buy(supplier, [new("Free", "stock", 1, 0), new("Small", "stock", .01m, .01m)]), vm.Error);
                var order = Assert.Single(vm.Invoices).Order;
                Assert.Equal(0, order.TotalAmount);
                using var c = Context(db);
                Assert.Equal(4, await worker.PushPendingAsync());
                Assert.Equal(4, c.Database.ExecuteSqlRaw("update outbox set status='pending'"));
                Assert.Equal(4, await worker.PushPendingAsync());
                Assert.Equal(2, await ScalarAsync<long>("select count(*) from purchase_items where purchase_id=@i", ("i", order.Id)));
                Assert.Equal(0, await ScalarAsync<long>("select count(*) from journal_entries where branch_id=@b", ("b", owner.Branch)));
            });
        }
        finally { await ExecuteAsync("delete from suppliers where id=@s", ("s", supplier)); }
    }

    [Theory, InlineData(0), InlineData(1), InlineData(2), InlineData(3)]
    public void FIN05_A11_NoDrawer(int path)
    {
        using var db = Open("closed"); var f = Seed(db); var vm = Expenses(db, f.Actor);
        Assert.True(vm.Save("5100", "Rent", 100, null, Due));
        Assert.True(vm.SaveSupplier(new("Vendor")));
        var supplier = vm.Suppliers.Single().Id;
        ExpenseViewModel.Line[] lines = [new("Stock", "stock", 1, 100)];
        Assert.True(vm.Buy(supplier, lines));
        Assert.False(path switch {
            0 => vm.Save("5400", "Tea", 10, "cash"),
            1 => vm.Pay(vm.Payables.Single().Bill.Id, 10, "cash"),
            2 => vm.Buy(supplier, lines, 10, "cash"),
            _ => vm.PayPurchase(vm.Invoices.Single().Order.Id, 10, "cash")
        });
        Assert.Single(vm.Invoices);
    }

    [Fact]
    public void FIN14_B02_UnlinkedPaymentsStayInBranch()
    {
        using var db = Open("allocation"); var f = Seed(db); using var c = Context(db);
        var first = OnCredit(db, f, 2); var last = OnCredit(db, f);
        var other = Guid.NewGuid();
        c.Branches.Add(c.Branches.Single() with { Id = other, Name = "Other" });
        foreach (var branch in new[] { f.Branch, other })
            c.ReceivablePayments.Add(new(Guid.NewGuid(), f.Customer, null, branch, f.Device, "other",
                1200, null, null, Now, f.Actor, default));
        c.SaveChanges();
        var vm = Expenses(db, f.Actor);
        Assert.Equal(800, vm.Dues().Single().Amount);
        var open = Assert.Single(vm.DueBills(f.Customer));
        Assert.Equal(last, open.BillId);
        Assert.Equal(800, open.Balance);
        Assert.False(vm.Receive(first, 1, "other"));
        Assert.True(vm.Receive(last, 800, "other"));
        Assert.Empty(vm.DueBills(f.Customer));
    }

    [Fact]
    public void FIN14_A12_LinkedCredit()
    {
        using var db = Open("linked"); var f = Seed(db); using var c = Context(db);
        var bill = OnCredit(db, f); var other = Guid.NewGuid();
        c.Branches.Add(c.Branches.Single() with { Id = other, Name = "Other" });
        c.ReceivablePayments.Add(new(Guid.NewGuid(), f.Customer, bill, other, f.Device, "other",
            400, null, null, Now, f.Actor, default));
        c.SaveChanges();
        var vm = Expenses(db, f.Actor);
        Assert.Equal(600, vm.DueBills(f.Customer).Single().Balance);
        Assert.Equal(600, vm.Dues().Single().Amount);
        Assert.All(LocalMirrors.CustomerDues(c, branch: other, onlyWithDues: false), x => Assert.Equal(0, x.Dues));
    }
}
