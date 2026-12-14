using System.Net;
using System.Runtime.CompilerServices;
using Salon.Core;
using Salon.Data;
using Salon.Services.Checkout;
using Salon.ViewModels;
namespace Salon.Tests;
public sealed class CheckoutPaymentTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid StaffId = Guid.NewGuid();
    private static readonly Guid CustomerId = Guid.NewGuid();
    private static readonly Guid Product1 = Guid.NewGuid();
    private static readonly Guid Product2 = Guid.NewGuid();
    private static readonly Guid PackageId = Guid.NewGuid();
    private static readonly Guid OtherCustomerId = Guid.NewGuid();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "SalonPos64PaymentTests", Guid.NewGuid().ToString("N"));
    [Fact(DisplayName = "BIL-08: all six methods mix; non-cash references are optional, bounded information")]
    public void BIL08_PaymentLines_MethodsAndReferences()
    {
        var vm = Vm(Cart(2800m));
        vm.SetPayments([
            new("cash", 1000m), new("easypaisa", 500m, " EP-1\u0000 "),
            new("jazzcash", 400m), new("bank_transfer", 400m, "Bank"),
            new("other", 500m)]);
        Assert.Equal(2800m, vm.PaymentTotal);
        Assert.Equal(0m, vm.Remaining);
        Assert.Equal("EP-1", vm.Payments[1].Reference);
        Assert.Throws<BillValidationException>(() => vm.SetPayments([new("cash", 1m, "x")]));
        Assert.Throws<BillValidationException>(() => vm.SetPayments([new("other", 1m, new string('x', 61))]));
        Assert.Throws<BillValidationException>(() => vm.SetPayments([new("cash", 1.001m)]));
        Assert.Throws<BillValidationException>(() => vm.SetPayments([new("cash", 0m)]));
        Assert.Throws<BillValidationException>(() => vm.SetPayments([new("paypal", 1m)]));
    }
    [Theory(DisplayName = "BIL-08/K1: payment sum one paisa over or under blocks checkout")]
    [InlineData(9999)]
    [InlineData(10001)]
    public void BIL08_PaymentMismatch_OnePaisa(int cents)
    {
        var vm = Vm(Cart(100m));
        vm.SetPayments([new("cash", cents / 100m)]);
        var ready = vm.ReadyToSave();
        Assert.False(ready.IsReady);
        Assert.Contains(CheckoutBlockers.PaymentMismatch, ready.Blockers);
    }
    [Fact(DisplayName = "BIL-08/D5: a zero-total bill has no payment rows")]
    public void BIL08_ZeroTotal_NoPaymentRows()
    {
        var cart = Cart(100m);
        cart.SetBillDiscount(DiscountType.Percent, 100m, "owner");
        var vm = Vm(cart);
        vm.SetPayments([]);
        Assert.True(vm.ReadyToSave().IsReady);
        vm.SetPayments([new("cash", 0.01m)]);
        Assert.Contains(CheckoutBlockers.PaymentMismatch, vm.ReadyToSave().Blockers);
    }
    [Theory(DisplayName = "BIL-09/K2: credit at the limit passes, one paisa over blocks, balance is shown")]
    [InlineData(40000, true)]
    [InlineData(40001, false)]
    public void BIL09_Credit_LimitAndResultingBalance(int cents, bool expected)
    {
        var credit = cents / 100m;
        var cart = Cart(credit);
        cart.SetCustomer(CustomerId);
        var vm = Vm(cart, new CreditStanding(CustomerId, "03211234567", true, 500m, 100m));
        vm.SetPayments([new("credit", credit)]);
        var ready = vm.ReadyToSave();
        Assert.Equal(expected, ready.IsReady);
        Assert.Equal(100m + credit, vm.ResultingCreditBalance);
        Assert.Equal(MoneyFormatter.Format(100m + credit), vm.ResultingCreditBalanceDisplay);
        if (!expected) Assert.Contains(CheckoutBlockers.CreditLimit, ready.Blockers);
    }
    [Fact(DisplayName = "BIL-09: credit needs a customer, valid phone and credit_allowed; walk-in rule")]
    public void BIL09_Credit_RequirementsAndWalkIn()
    {
        var noCustomer = Vm(Cart(100m));
        noCustomer.SetPayments([new("credit", 100m)]);
        Assert.Contains(CheckoutBlockers.CustomerRequired, noCustomer.ReadyToSave().Blockers);
        var cart = Cart(100m);
        cart.SetCustomer(CustomerId);
        var badPhone = Vm(cart, new CreditStanding(CustomerId, "123", true, null, 0m));
        badPhone.SetPayments([new("credit", 100m)]);
        Assert.Contains(CheckoutBlockers.CreditCustomer, badPhone.ReadyToSave().Blockers);
        var denied = Vm(cart, new CreditStanding(CustomerId, "03211234567", false, null, 0m));
        denied.SetPayments([new("credit", 100m)]);
        Assert.Contains(CheckoutBlockers.CreditNotAllowed, denied.ReadyToSave().Blockers);
        var missing = Vm(cart);
        missing.SetPayments([new("credit", 100m)]);
        Assert.Contains(CheckoutBlockers.CreditCustomer, missing.ReadyToSave().Blockers);
        var walkIn = Vm(Cart(100m));
        walkIn.SetPayments([new("cash", 100m)]);
        Assert.True(walkIn.ReadyToSave().IsReady);
        Assert.Contains(CheckoutBlockers.CustomerRequired, walkIn.ReadyToSave(isSharing: true).Blockers);
    }
    [Fact(DisplayName = "BIL-09/FIN-14: credit limit check uses the local dues mirror")]
    public void BIL09_Credit_UsesLocalDuesMirror()
    {
        using var db = Open();
        var customerId = Seed(db, 100m);
        var lookup = new LocalCreditLookup(db);
        Assert.Equal(100m, lookup.Find(customerId)!.CurrentDues);
        var cart = Cart(400m);
        cart.SetCustomer(customerId);
        var vm = new CheckoutPaymentViewModel(cart, lookup.Find);
        vm.SetPayments([new("credit", 400m)]);
        Assert.True(vm.ReadyToSave().IsReady);
        Assert.Equal(500m, vm.ResultingCreditBalance);
    }
    [Fact(DisplayName = "BIL-06/BIL-08/BIL-09: ReadyToSave lists every blocker with fixed escaped messages")]
    public void BIL_ReadyToSave_AllBlockersAreFixedAndEscaped()
    {
        var empty = Vm(new CartViewModel()).ReadyToSave();
        Assert.Contains(CheckoutBlockers.EmptyCart, empty.Blockers);
        var cart = Cart(100m, service: true);
        cart.SetCustomer(CustomerId);
        var vm = Vm(cart, new CreditStanding(CustomerId, "03211234567", false, null, 0m));
        vm.SetPayments([new("credit", 50m)]);
        var ready = vm.ReadyToSave();
        Assert.Contains(CheckoutBlockers.MissingHelper, ready.Blockers);
        Assert.Contains(CheckoutBlockers.PaymentMismatch, ready.Blockers);
        Assert.Contains(CheckoutBlockers.CreditNotAllowed, ready.Blockers);
        Assert.Equal(ready.Blockers.Count, ready.BlockersHtml.Count);
        for (var i = 0; i < ready.Blockers.Count; i++)
            Assert.Equal(WebUtility.HtmlEncode(ready.Blockers[i]), ready.BlockersHtml[i]);
        var text = string.Join(" ", ready.Blockers);
        Assert.DoesNotContain("03211234567", text);
        Assert.DoesNotContain("Test Customer", text);
    }
    [Fact(DisplayName = "BIL-10: tender exact/over gives change, only cash is stored; under/no-cash/zero is rejected")]
    public void BIL10_Tendered_ChangeAndRejections()
    {
        var vm = Vm(Cart(100m));
        vm.SetPayments([new("cash", 100m)]);
        vm.SetCashTendered(100m);
        Assert.Equal(0m, vm.Change);
        vm.SetCashTendered(150m);
        Assert.Equal(50m, vm.Change);
        Assert.Equal(MoneyFormatter.Format(50m), vm.ChangeDisplay);
        Assert.Equal(100m, Assert.Single(vm.Payments).Amount);
        var under = Assert.Throws<BillValidationException>(() => vm.SetCashTendered(99.99m));
        Assert.Equal(CheckoutBlockers.TenderedBelowCash, under.Message);
        Assert.Equal(150m, vm.CashTendered);
        var noCash = Vm(Cart(100m));
        noCash.SetPayments([new("other", 100m)]);
        var none = Assert.Throws<BillValidationException>(() => noCash.SetCashTendered(100m));
        Assert.Equal(CheckoutBlockers.NoCashLine, none.Message);
        var zero = Vm(Cart(0m));
        Assert.Throws<BillValidationException>(() => zero.SetCashTendered(0m));
    }
    [Theory(DisplayName = "BIL-18: tax uses BillMath on the discounted subtotal, including half-paisa rounding")]
    [InlineData(0, 100000, 0)][InlineData(125, 20000, 2500)][InlineData(50, 10, 1)]
    public void BIL18_TaxRates_FromBillMath(int rateTimesTen, int subtotalCents, int taxCents)
    {
        var cart = Cart(subtotalCents / 100m);
        cart.SetTaxRate(rateTimesTen / 10m);
        Assert.Equal((taxCents / 100m, (subtotalCents + taxCents) / 100m),
            (cart.Snapshot.TaxAmount, cart.Snapshot.Total));
        Assert.Equal(MoneyFormatter.Format(cart.Snapshot.TaxAmount), cart.Snapshot.TaxAmountDisplay);
        var vm = Vm(cart);
        Assert.Equal(MoneyFormatter.Format(cart.Snapshot.Total), vm.BillTotalDisplay);
        vm.SetPayments([new("cash", cart.Snapshot.Total)]);
        Assert.True(vm.ReadyToSave().IsReady);
    }
    [Fact(DisplayName = "BIL-18: 100% discount and zero-total bills have no tax and no payment rows")]
    public void BIL18_ZeroTaxBase_NoPaymentRows()
    {
        var discounted = Cart(1000m); discounted.SetTaxRate(16m);
        discounted.SetBillDiscount(DiscountType.Percent, 100m, "owner");
        Assert.Equal(0m, discounted.Snapshot.TaxAmount);
        Assert.Equal(0m, discounted.Snapshot.Total);
        var vm = Vm(discounted); vm.SetPayments([]);
        Assert.True(vm.ReadyToSave().IsReady);
        var zero = Cart(0m); zero.SetTaxRate(16m);
        Assert.Equal(0m, zero.Snapshot.TaxAmount);
        var zeroVm = Vm(zero); zeroVm.SetPayments([]);
        Assert.True(zeroVm.ReadyToSave().IsReady);
    }
    [Fact(DisplayName = "BIL-18: tax rate is read from the local salon_settings mirror, absent = 0")]
    public void BIL18_TaxSettings_LocalMirror()
    {
        using (var empty = Open("tax_empty"))
        {
            var setting = new LocalTaxSettings(empty).Read();
            Assert.True(setting.IsValid); Assert.Equal(0m, setting.RatePct);
        }
        using var db = Open("tax_valid");
        SeedSettings(db, 12.5m);
        var valid = new LocalTaxSettings(db).Read();
        Assert.True(valid.IsValid);
        var cart = Cart(200m); cart.SetTaxRate(valid.RatePct);
        Assert.Equal(25m, cart.Snapshot.TaxAmount);
    }
    [Theory(DisplayName = "BIL-18: negative, over-100 or over-scale settings fail closed to a blocker")]
    [InlineData(-1000)][InlineData(100010)][InlineData(12345)]
    public void BIL18_TaxSettings_InvalidFailsClosed(int scaledRate)
    {
        using var db = Open();
        SeedSettings(db, scaledRate / 1000m);
        var setting = new LocalTaxSettings(db).Read();
        Assert.False(setting.IsValid);
        var cart = Cart(100m);
        var vm = new CheckoutPaymentViewModel(cart, _ => null, () => setting);
        vm.SetPayments([new("cash", 100m)]);
        Assert.Contains(CheckoutBlockers.TaxRateInvalid, vm.ReadyToSave().Blockers);
        Assert.Throws<BillValidationException>(() => cart.SetTaxRate(scaledRate / 1000m));
        var stale = new CheckoutPaymentViewModel(cart, _ => null, () => new TaxRateSetting(10m, true));
        stale.SetPayments([new("cash", 100m)]);
        Assert.Contains(CheckoutBlockers.TaxRateInvalid, stale.ReadyToSave().Blockers);
    }
    [Fact(DisplayName = "C63-1: every line/discount/package/customer/tax change clears payments and tendered")]
    public void C63_1_CartChange_ClearsPaymentState()
    {
        foreach (var change in new[] { "add", "remove", "quantity", "lineDiscount", "billDiscount", "package", "customer", "tax" })
        {
            var cart = new CartViewModel();
            cart.AddProduct(Product1, "Shampoo", 100m);
            cart.AddProduct(Product2, "Soap", 50m);
            cart.SetCustomer(CustomerId);
            var vm = Vm(cart);
            vm.SetPayments([new("cash", 150m)]);
            vm.SetCashTendered(150m);
            ApplyChange(cart, change);
            var ready = vm.ReadyToSave();
            Assert.False(ready.IsReady, change);
            Assert.Empty(vm.Payments); Assert.Null(vm.CashTendered);
            Assert.True(vm.PaymentsCleared, change);
            Assert.Equal(CheckoutBlockers.PaymentsCleared, vm.PaymentNotice);
            Assert.Equal(change == "customer" ? OtherCustomerId : CustomerId, cart.CustomerId);
            vm.SetPayments([new("cash", cart.Snapshot.Total)]);
            Assert.False(vm.PaymentsCleared, change);
            Assert.Null(vm.PaymentNotice);
            Assert.True(vm.ReadyToSave().IsReady, change);
        }
    }
    private static void ApplyChange(CartViewModel cart, string change)
    {
        switch (change)
        {
            case "add": cart.AddProduct(Guid.NewGuid(), "Conditioner", 25m); break;
            case "remove": cart.Remove(cart.Snapshot.Lines.Single(line => line.ProductId == Product2).LineId); break;
            case "quantity": cart.ChangeQuantity(cart.Snapshot.Lines.First().LineId, 2m); break;
            case "lineDiscount": cart.SetLineDiscount(cart.Snapshot.Lines.First().LineId, DiscountType.Amount, 10m, "owner"); break;
            case "billDiscount": cart.SetBillDiscount(DiscountType.Percent, 10m, "owner"); break;
            case "package":
                cart.AddPackage(new CataloguePackage(PackageId, "Deal", 80m, [
                    new CataloguePackageItem(Product1, "Shampoo", 1m, 100m),
                    new CataloguePackageItem(Product2, "Soap", 1m, 50m)]));
                cart.SetStaffDirectory([new CheckoutStaff(StaffId, "Helper")]);
                foreach (var line in cart.Snapshot.Lines.Where(line => line.ItemType == "service" && line.StaffId is null))
                    cart.AssignHelper(line.LineId, StaffId);
                break;
            case "customer": cart.SetCustomer(OtherCustomerId); break;
            case "tax": cart.SetTaxRate(10m); break;
            default: throw new ArgumentOutOfRangeException(nameof(change));
        }
    }
    private static void SeedSettings(LocalDatabase db, decimal rate)
    {
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        context.SalonSettings.Add(new SalonSettings(1, "pin", null, null, "Thank you", true, rate, 0, Now));
        context.SaveChanges();
    }
    private static CartViewModel Cart(decimal amount, bool service = false)
    {
        var cart = new CartViewModel();
        if (service)
        {
            cart.SetStaffDirectory([new CheckoutStaff(StaffId, "Helper")]);
            cart.AddService(Guid.NewGuid(), "Haircut", amount);
        }
        else cart.AddProduct(Guid.NewGuid(), "Shampoo", amount);
        return cart;
    }
    private static CheckoutPaymentViewModel Vm(CartViewModel cart, CreditStanding? standing = null) =>
        new(cart, _ => standing, () => new TaxRateSetting(cart.Snapshot.TaxRatePct, true));
    private LocalDatabase Open([CallerMemberName] string name = "") =>
        LocalDatabase.Open(Path.Combine(_dir, name + ".db"), Path.Combine(_dir, name + ".key"), new XorProtector());
    private static Guid Seed(LocalDatabase db, decimal dues)
    {
        var branch = Guid.NewGuid();
        var device = Guid.NewGuid();
        var staff = Guid.NewGuid();
        var customer = Guid.NewGuid();
        var bill = Guid.NewGuid();
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        context.Branches.Add(new Branch(branch, "Main", null, null, true, Now, Now));
        context.Devices.Add(new Device(device, branch, "PC", "D1", "windows", true, false, Now, Now));
        context.Staff.Add(new Staff(staff, null, "Owner", "owner", null, null, new DateOnly(2026, 1, 1), null, true, Now, Now));
        context.Customers.Add(new Customer(customer, "03211234567", "Test Customer", null, null, null,
            true, 500m, true, null, null, Now, Now));
        context.Bills.Add(new Bill(bill, "D1-1", branch, device, customer, null, null, dues, "none", 0m, 0m, 0m,
            dues, "completed", null, null, null, null, Now, staff, Now));
        context.BillItems.Add(new BillItem(Guid.NewGuid(), bill, branch, device, "custom", null, null, null,
            "Due", 1m, dues, "none", 0m, 0m, dues, null, 0m, 0m, 0m, Now, staff, Now));
        context.BillPayments.Add(new BillPayment(Guid.NewGuid(), bill, branch, device, "credit", dues, null, Now, staff, Now));
        context.SaveChanges();
        return customer;
    }
    private sealed class XorProtector : ILocalKeyProtector
    {
        public byte[] Protect(byte[] plaintext) => plaintext.Select(value => (byte)(value ^ 0xa5)).ToArray();
        public byte[] Unprotect(byte[] protectedBytes) => protectedBytes.Select(value => (byte)(value ^ 0xa5)).ToArray();
    }
    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }
}
