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
        new(cart, _ => standing);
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
