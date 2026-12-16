using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Salon.Core;
using Salon.Data;
using Salon.Services.Checkout;
using Salon.ViewModels;

namespace Salon.Tests;

[Collection("Salon harness")]
public sealed partial class CheckoutSaveTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
    private readonly SyncTestHost _host = new();

    [Fact(DisplayName = "BIL-08/BIL-11/BIL-19/SYN-01/SYN-02/SYN-04/D1: save writes bill, items, payment and outbox atomically")]
    public void BIL08_BIL11_BIL19_SYN01_SYN02_SYN04_D1_Save_RowsAndOutbox()
    {
        using var db = Open("rows"); var f = Seed(db);
        var cart = Cart(f); var vm = Vm(cart);
        vm.SetPayments([new PaymentLine("cash", 1000m)]); vm.SetCashTendered(1200m);
        var result = new CheckoutSaveService(db, new FixedTimeProvider(Now)).Save(vm, f.Actor);
        using var context = Context(db);
        var bill = Assert.Single(context.Bills); var item = Assert.Single(context.BillItems);
        var payment = Assert.Single(context.BillPayments);
        Assert.Equal((result.BillId, cart.Snapshot.CheckoutId, "D1-000001", 1000m), (bill.Id, bill.Id, bill.BillNo, bill.Total));
        Assert.Equal((f.Branch, f.Device, f.Actor, f.Customer), (bill.BranchId, bill.DeviceId, bill.CreatedBy, bill.CustomerId));
        Assert.Equal((f.Branch, f.Device, f.Actor, "service", f.Service, f.Actor), (item.BranchId, item.DeviceId, item.CreatedBy, item.ItemType, item.ServiceId, item.StaffId));
        Assert.Equal((f.Branch, f.Device, f.Actor, "cash", 1000m), (payment.BranchId, payment.DeviceId, payment.CreatedBy, payment.Method, payment.Amount));
        Assert.All(new[] { bill.Id, item.Id, payment.Id }, id => Assert.Equal('7', id.ToString()[14]));
        Assert.All(new[] { bill.CreatedAt, item.CreatedAt, payment.CreatedAt }, at => Assert.Equal(TimeSpan.Zero, at.Offset));
        Assert.Empty(context.StockMovements);
        var outbox = context.Outbox.OrderBy(row => row.Seq).ToList();
        Assert.Equal(new[] { "bills", "bill_items", "bill_payments" }, outbox.Select(row => row.Table));
        Assert.Equal(new Guid?[] { null, outbox[0].Id, outbox[0].Id }, outbox.Select(row => row.DependsOn));
        Assert.All(outbox, row => Assert.Equal(f.Actor, row.ActorStaffId));
        using var billPayload = JsonDocument.Parse(outbox[0].Payload);
        Assert.False(billPayload.RootElement.TryGetProperty("synced_at", out _));
        Assert.Equal(f.Branch, billPayload.RootElement.GetProperty("branch_id").GetGuid());
        Assert.Equal(f.Device, billPayload.RootElement.GetProperty("device_id").GetGuid());
        Assert.Equal(f.Actor, billPayload.RootElement.GetProperty("created_by").GetGuid());
        foreach (var row in outbox)
        {
            using var payload = JsonDocument.Parse(row.Payload);
            Assert.Equal(("insert", f.Actor, f.Device, f.Branch), (row.Op,
                payload.RootElement.GetProperty("created_by").GetGuid(), payload.RootElement.GetProperty("device_id").GetGuid(),
                payload.RootElement.GetProperty("branch_id").GetGuid()));
            Assert.Equal(Now, payload.RootElement.GetProperty("created_at").GetDateTimeOffset());
            Assert.Equal(7, row.Id.Version);
            Assert.False(payload.RootElement.TryGetProperty("synced_at", out _));
            Assert.False(payload.RootElement.TryGetProperty("unit_cost", out _));
            Assert.DoesNotContain(payload.RootElement.EnumerateObject(), p => p.Name.StartsWith("commission_", StringComparison.Ordinal));
        }
    }

    [Theory(DisplayName = "BIL-11/SYN-01: a fault at each save stage rolls back everything; retry uses a fresh number and one bill")]
    [InlineData("bill")] [InlineData("items")] [InlineData("payments")] [InlineData("outbox")] [InlineData("before-commit")]
    public void BIL11_SYN01_FaultStages_RollBackAndBurnNumber(string stage)
    {
        using var db = Open("fault-" + stage); var f = Seed(db);
        var service = new CheckoutSaveService(db, new FixedTimeProvider(Now));
        // AFTER INSERT exercises actual writes. The deferred FK fails only at COMMIT.
        var table = stage switch { "bill" => "bills", "items" => "bill_items", "payments" => "bill_payments", _ => "outbox" };
        using var command = db.Connection.CreateCommand();
        var failure = stage == "before-commit" ? "insert into fault values ('missing');" : "select raise(abort,'injected');";
        var when = table == "outbox" ? "when (select count(*) from outbox)=3" : "";
        command.CommandText = $"""
            create table fault (id text references bills(id) deferrable initially deferred);
            create trigger inject after insert on {table} {when} begin {failure} end;
            """;
        command.ExecuteNonQuery();
        var vm = Vm(Cart(f));
        Assert.Throws<CheckoutSaveException>(() => service.Save(vm, f.Actor));
        using (var context = Context(db))
        {
            Assert.Empty(context.Bills); Assert.Empty(context.BillItems); Assert.Empty(context.BillPayments); Assert.Empty(context.Outbox);
            Assert.Equal(1, context.BillCounters.Single().LastNumber);
        }
        command.CommandText = "drop trigger inject"; command.ExecuteNonQuery();
        var result = service.Save(vm, f.Actor);
        using var after = Context(db);
        Assert.Equal("D1-000002", result.BillNo);
        Assert.Equal(result.BillId, Assert.Single(after.Bills).Id);
        Assert.Equal(3, after.Outbox.Count());
    }

    [Fact(DisplayName = "BIL-08/BIL-09/K1/K2/SEC-06: payment mismatch and zero-total saves are revalidated inside the service")]
    public void BIL08_K1_SEC06_Save_RevalidatesMoney_AndZeroTotalHasNoPayment()
    {
        using var db = Open("money"); var f = Seed(db);
        var shortVm = Vm(Cart(f)); shortVm.SetPayments([new PaymentLine("cash", 999.99m)]);
        var error = Assert.Throws<CheckoutSaveException>(() => new CheckoutSaveService(db).Save(shortVm, f.Actor));
        Assert.DoesNotContain("Private Customer", error.ToString()); Assert.DoesNotContain("03001234567", error.ToString());
        using (var context = Context(db))
        {
            Assert.Empty(context.Bills); Assert.Empty(context.Outbox); Assert.Empty(context.BillCounters);
        }
        var huge = Cart(f);
        huge.AddCustom("Large sale", 9999999999.99m);
        var oversized = Vm(huge);
        oversized.SetPayments([new("cash", 9999999999.99m), new("cash", 1000m)]);
        Assert.Throws<CheckoutSaveException>(() => new CheckoutSaveService(db).Save(oversized, f.Actor));
        using (var check = Context(db)) { Assert.Empty(check.Bills); Assert.Empty(check.Outbox); }
        var free = new CartViewModel(); free.AddCustom("Free consultation", 500m);
        free.SetBillDiscount(DiscountType.Percent, 100m, "owner");
        var freeVm = new CheckoutPaymentViewModel(free, _ => null);
        var result = new CheckoutSaveService(db, new FixedTimeProvider(Now)).Save(freeVm, f.Actor);
        using var after = Context(db);
        Assert.Equal(0m, result.Total); Assert.Equal(0m, after.Bills.Single(row => row.Id == result.BillId).Total);
        Assert.Empty(after.BillPayments.Where(row => row.BillId == result.BillId));
        var ghost = Guid.NewGuid(); var bad = new CartViewModel();
        bad.SetStaffDirectory([new CheckoutStaff(ghost, "Ghost")]);
        bad.AddService(f.Service, "Haircut", 1000m);
        bad.AssignHelper(bad.Snapshot.Lines[0].LineId, ghost);
        bad.SetCustomer(f.Customer);
        var writeError = Assert.Throws<CheckoutSaveException>(() => new CheckoutSaveService(db).Save(Vm(bad), f.Actor));
        Assert.DoesNotContain("Private Customer", writeError.ToString());
        Assert.DoesNotContain("03001234567", writeError.ToString());
        Assert.DoesNotContain("Ghost", writeError.ToString());
        using (var context = Context(db))
        {
            var row = context.Customers.AsNoTracking().Single(row => row.Id == f.Customer);
            context.Customers.Update(row with { CreditLimit = 100m }); context.SaveChanges();
        }
        var creditVm = Vm(Cart(f)); creditVm.SetPayments([new PaymentLine("credit", 1000m)]);
        var creditError = Assert.Throws<CheckoutSaveException>(() => new CheckoutSaveService(db).Save(creditVm, f.Actor));
        Assert.Equal(CheckoutBlockers.CreditLimit, Assert.Single(creditError.Blockers));
        using (var context = Context(db))
        {
            context.SalonSettings.Add(new SalonSettings(1, "pin", null, null, "", false, 10m, 0, Now));
            context.SaveChanges();
        }
        var taxVm = Vm(Cart(f));
        var taxError = Assert.Throws<CheckoutSaveException>(() => new CheckoutSaveService(db).Save(taxVm, f.Actor));
        Assert.Equal(CheckoutBlockers.TaxRateInvalid, Assert.Single(taxError.Blockers));
    }

    [Fact(DisplayName = "SYN-01/SYN-02: the cart checkout id is the idempotency key; two payment ViewModels make one bill")]
    public async Task SYN01_SYN02_DoubleSubmitAndConcurrentViewModels_OneBill()
    {
        using var db = Open("idem"); var f = Seed(db);
        var cart = Cart(f); var key = cart.Snapshot.CheckoutId;
        var firstVm = Vm(cart);
        var service = new CheckoutSaveService(db, new FixedTimeProvider(Now));

        var secondVm = Vm(cart);
        using var barrier = new Barrier(2);
        var a = Task.Run(() => { Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(5))); return service.Save(firstVm, f.Actor); });
        var b = Task.Run(() => { Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(5))); return service.Save(secondVm, f.Actor); });
        var results = await Task.WhenAll(a, b);
        Assert.All(results, result => Assert.Equal(key, result.BillId));
        Assert.Single(results, result => !result.AlreadySaved);
        Assert.True(service.Save(firstVm, f.Actor).AlreadySaved);
        using (var context = Context(db))
        {
            Assert.Single(context.Bills); Assert.Equal(3, context.Outbox.Count());
        }
        cart.SetBillDiscount(DiscountType.Amount, 900m, "owner");
        var discounted = cart.Snapshot;
        Assert.NotEqual(key, discounted.CheckoutId);
        var line = discounted.Lines[0].LineId;
        Assert.Throws<BillValidationException>(() => cart.ChangeQuantity(line, 0.5m));
        // A rejected quantity edit must preserve the key.
        Assert.Equal(discounted.CheckoutId, cart.Snapshot.CheckoutId);
        cart.Clear(); Assert.NotEqual(discounted.CheckoutId, cart.Snapshot.CheckoutId);
    }

    [Fact(DisplayName = "BIL-16/BIL-18/SYN-10: discounted retail with tax queues only sale inserts")]
    public void BIL16_BIL18_SYN10_Retail_NoStock()
    {
        using var db = Open("retail"); var f = Seed(db);
        using var context = Context(db);
        var product = new Product(Guid.NewGuid(), null, "Shampoo", null, 100m, true, 0m, true, Now, Now);
        context.Products.Add(product);
        context.SalonSettings.Add(new SalonSettings(1, "pin", null, null, "", false, 10m, 0, Now));
        context.SaveChanges();
        var cart = new CartViewModel(); cart.AddProduct(product.Id, product.Name, product.SalePrice);
        cart.SetLineDiscount(cart.Snapshot.Lines[0].LineId, DiscountType.Percent, 10m, "owner");
        cart.SetBillDiscount(DiscountType.Amount, 5m, "owner"); cart.SetTaxRate(10m);
        var vm = new CheckoutPaymentViewModel(cart, _ => null, new LocalTaxSettings(db).Read);
        vm.SetPayments([new PaymentLine("cash", 93.50m)]);
        new CheckoutSaveService(db).Save(vm, f.Actor);
        var bill = Assert.Single(context.Bills);
        Assert.Equal((90m, 5m, 8.5m, 93.5m), (bill.Subtotal, bill.DiscountAmount, bill.TaxAmount, bill.Total));
        Assert.Equal(10m, Assert.Single(context.BillItems).DiscountAmount);
        Assert.Empty(context.StockMovements);
        Assert.Equal(3, context.Outbox.Count());
        Assert.All(context.Outbox, row => Assert.Equal("insert", row.Op));
    }

    [Fact(DisplayName = "BIL-09/SYN-01: credit retry at limit returns the original sale")]
    public void BIL09_SYN01_CreditRetry_DoesNotChargeTwice()
    {
        using var db = Open("credit"); var f = Seed(db);
        using var context = Context(db);
        context.Customers.Update(context.Customers.AsNoTracking().Single() with { CreditLimit = 1000m });
        context.SaveChanges();
        var vm = new CheckoutPaymentViewModel(Cart(f), new LocalCreditLookup(db).Find);
        vm.SetPayments([new PaymentLine("credit", 1000m)]);
        var service = new CheckoutSaveService(db);
        var result = service.Save(vm, f.Actor);
        Assert.Equal(result with { AlreadySaved = true }, service.Save(vm, f.Actor));
        Assert.Single(context.BillPayments);
    }

    [Theory(DisplayName = "BIL-06/SYN-01: helper and directory edits create a new checkout, preserving the sale")]
    [InlineData(true)] [InlineData(false)]
    public void BIL06_R641_NewCartAfterStaffEdit(bool directory)
    {
        using var db = Open("helper"); var f = Seed(db);
        using var context = Context(db);
        var helper = Guid.NewGuid();
        context.Staff.Add(context.Staff.AsNoTracking().Single() with { Id = helper, FullName = "Other" });
        context.StaffBranches.Add(new StaffBranch(helper, f.Branch)); context.SaveChanges();
        var cart = Cart(f);
        cart.SetStaffDirectory([new(f.Actor, "Owner"), new(helper, "Other")]);
        var vm = Vm(cart); var service = new CheckoutSaveService(db);
        var original = service.Save(vm, f.Actor);
        var line = cart.Snapshot.Lines.Single().LineId;
        cart.AssignHelper(line, f.Actor);
        Assert.True(service.Save(vm, f.Actor).AlreadySaved);
        if (directory) cart.SetStaffDirectory([new(helper, "Other")]);
        else cart.AssignHelper(line, helper);
        Assert.NotEqual(original.BillId, cart.Snapshot.CheckoutId);
        Assert.Empty(vm.Payments);
        Assert.Throws<CheckoutSaveException>(() => service.Save(vm, f.Actor));
        if (directory) cart.AssignHelper(line, helper);
        vm.SetPayments([new("cash", 1000m)]);
        var next = service.Save(vm, f.Actor);
        Assert.False(next.AlreadySaved);
        Assert.Equal(f.Actor, context.BillItems.Single(x => x.BillId == original.BillId).StaffId);
        Assert.Equal(helper, context.BillItems.Single(x => x.BillId == next.BillId).StaffId);
        Assert.Equal(2, context.Bills.Count());
    }

    [Fact(DisplayName = "BIL-11/SYN-01: changing a committed note requires a new cart")]
    public void SYN01_R641_NoteRetry()
    {
        using var db = Open("note"); var f = Seed(db);
        var vm = Vm(Cart(f)); var service = new CheckoutSaveService(db);
        service.Save(vm, f.Actor, note: "First");
        Assert.True(service.Save(vm, f.Actor, note: " First ").AlreadySaved);
        Assert.Throws<CheckoutSaveException>(() => service.Save(vm, f.Actor, note: "Corrected"));
        using var context = Context(db);
        Assert.Equal("First", Assert.Single(context.Bills).Note);
        Assert.Equal(1, context.BillCounters.Single().LastNumber);
    }

    [Theory(DisplayName = "BIL-11/SEC-03/K3: invalid actor or foreign retry burns no number")]
    [InlineData("inactive")] [InlineData("missing")] [InlineData("unassigned")] [InlineData("retry")]
    public void BIL11_R643_ActorBeforeNumber(string scenario)
    {
        using var db = Open("actor"); var f = Seed(db);
        using var context = Context(db);
        var actor = Guid.NewGuid();
        if (scenario != "missing")
        {
            context.Staff.Add(context.Staff.AsNoTracking().Single() with { Id = actor, Role = scenario == "unassigned" ? "manager" : "owner", IsActive = scenario != "inactive" });
            if (scenario != "unassigned") context.StaffBranches.Add(new StaffBranch(actor, f.Branch));
            context.SaveChanges();
        }
        var vm = Vm(Cart(f)); var service = new CheckoutSaveService(db);
        if (scenario == "retry") service.Save(vm, f.Actor);
        var error = Assert.Throws<CheckoutSaveException>(() => service.Save(vm, actor));
        Assert.DoesNotContain(actor.ToString(), error.ToString());
        if (scenario == "retry") Assert.Equal(1, context.BillCounters.Single().LastNumber);
        else
        {
            Assert.Empty(context.BillCounters); Assert.Empty(context.Bills); Assert.Empty(context.Outbox);
            Assert.Equal("D1-000001", service.Save(vm, f.Actor).BillNo);
        }
    }

    [Fact(DisplayName = "SYN-01/BIL-11: another connection commits between preflight lookup and transaction")]
    public void SYN01_R645_TransactionRecheck()
    {
        using var db = Open("race"); var f = Seed(db);
        using var other = _host.Reopen("race");
        var cart = Cart(f);
        CheckoutSaveResult? winner = null;
        var vm = new CheckoutPaymentViewModel(cart, _ => null, () =>
        {
            // Tax is read after the first lookup. Commit on a second connection in that exact gap.
            winner = new CheckoutSaveService(other).Save(Vm(cart), f.Actor);
            return new TaxRateSetting(0m, true);
        });
        vm.SetPayments([new("cash", 1000m)]);
        var result = new CheckoutSaveService(db).Save(vm, f.Actor);
        Assert.NotNull(winner);
        Assert.False(winner.AlreadySaved);
        Assert.Equal(winner with { AlreadySaved = true }, result);
        using var context = Context(db);
        Assert.Single(context.Bills); Assert.Equal(3, context.Outbox.Count());
        Assert.Equal(2, context.BillCounters.Single().LastNumber); // ADR-003 gap
    }

    [Fact(DisplayName = "BIL-11/K3: deactivation during preflight cannot burn a number")]
    public void BIL11_R643_DeactivatedBeforeAllocation()
    {
        using var db = Open("deactivate"); var f = Seed(db);
        using var other = _host.Reopen("deactivate");
        var vm = new CheckoutPaymentViewModel(Cart(f), _ => null, () =>
        {
            using var update = Context(other);
            update.Staff.Update(update.Staff.AsNoTracking().Single() with { IsActive = false });
            update.SaveChanges();
            return new TaxRateSetting(0m, true);
        });
        vm.SetPayments([new("cash", 1000m)]);
        Assert.Throws<CheckoutSaveException>(() => new CheckoutSaveService(db).Save(vm, f.Actor));
        using var context = Context(db);
        Assert.False(context.Staff.Single().IsActive);
        Assert.Empty(context.BillCounters); Assert.Empty(context.Bills); Assert.Empty(context.Outbox);
    }

    private static CartViewModel Cart(Fixture f)
    {
        var cart = new CartViewModel();
        cart.SetStaffDirectory([new CheckoutStaff(f.Actor, "Owner")]);
        cart.AddService(f.Service, "Haircut", 1000m);
        cart.AssignHelper(cart.Snapshot.Lines[0].LineId, f.Actor);
        cart.SetCustomer(f.Customer);
        return cart;
    }
    private static CheckoutPaymentViewModel Vm(CartViewModel cart)
    {
        var vm = new CheckoutPaymentViewModel(cart,
            id => new CreditStanding(id, "03001234567", true, null, 0m), () => new TaxRateSetting(0m, true));
        vm.SetPayments([new PaymentLine("cash", 1000m)]);
        return vm;
    }
    private static Fixture Seed(LocalDatabase db)
    {
        var actor = Guid.NewGuid(); var branch = Guid.NewGuid(); var device = Guid.NewGuid();
        var customer = Guid.NewGuid(); var service = Guid.NewGuid();
        using (var context = Context(db))
        {
            context.Staff.Add(new Staff(actor, null, "Owner", "owner", null, null, new DateOnly(2026, 1, 1), null, true, Now, Now));
            context.StaffBranches.Add(new StaffBranch(actor, branch));
            context.Branches.Add(new Branch(branch, "Main", null, null, true, Now, Now));
            context.Devices.Add(new Device(device, branch, "PC", "D1", "windows", true, false, Now, Now));
            context.Services.Add(new Service(service, null, "Haircut", 1000m, 30, true, "local", null, Now, Now));
            context.Customers.Add(new Customer(customer, "03001234567", "Private Customer", null, null, null, true, null, true, device, actor, Now, Now));
            context.SaveChanges();
        }
        DeviceIdentityStore.Activate(db, device);
        return new Fixture(actor, branch, device, customer, service);
    }
    private LocalDatabase Open(string name) => _host.OpenInitialized(name);
    private static SalonDbContext Context(LocalDatabase db) => new(db.CreateContextOptions<SalonDbContext>());
    public void Dispose() => _host.Dispose();
    private sealed record Fixture(Guid Actor, Guid Branch, Guid Device, Guid Customer, Guid Service);
}
