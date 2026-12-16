using Salon.Core;
using Salon.Services.Checkout;
using Salon.ViewModels;
namespace Salon.Tests;

public sealed class CheckoutDiscountTests
{
    [Theory]
    [InlineData("helper", true)] [InlineData("helper", false)]
    [InlineData("manager", true)] [InlineData("manager", false)]
    [InlineData("owner", true)] [InlineData("owner", false)]
    public void BIL04_BIL05_TinyBasis(string role, bool line)
    {
        var cart = new CartViewModel();
        cart.AddService(Guid.NewGuid(), "Cut", 0.01m);
        var id = Assert.Single(cart.Snapshot.Lines).LineId;
        var error = Assert.Throws<BillValidationException>(() =>
        {
            if (line) cart.SetLineDiscount(id, DiscountType.Percent, 100.01m, role);
            else cart.SetBillDiscount(DiscountType.Percent, 100.01m, role);
        });
        Assert.Equal("Percent discount cannot exceed 100", error.Message);
        Assert.Equal(0.01m, cart.Snapshot.Total);
    }

    private static readonly Guid StaffA = Guid.NewGuid();
    private static readonly Guid StaffB = Guid.NewGuid();
    private static readonly CheckoutStaff[] Directory = [new(StaffA, "Ayesha"), new(StaffB, "Bilal")];

    [Fact(DisplayName = "BIL-04/05: line percent 0/1/33.33/100 and fractional rupees store BillMath values")]
    public void BIL04_LineDiscount_PercentAndAmount()
    {
        var cart = new CartViewModel();
        cart.AddService(Guid.NewGuid(), "Haircut", 100.05m);
        var id = cart.Snapshot.Lines[0].LineId;
        cart.SetLineDiscount(id, DiscountType.Percent, 0m, "helper");
        AssertLine(cart, DiscountType.Percent, 0m, 0m, 100.05m);
        cart.SetLineDiscount(id, DiscountType.Percent, 1m, "helper");
        AssertLine(cart, DiscountType.Percent, 1m, 1.00m, 99.05m);
        cart.SetLineDiscount(id, DiscountType.Percent, 33.33m, "manager");
        AssertLine(cart, DiscountType.Percent, 33.33m, 33.35m, 66.70m);
        cart.SetLineDiscount(id, DiscountType.Percent, 100m, "owner");
        AssertLine(cart, DiscountType.Percent, 100m, 100.05m, 0m);
        cart.SetLineDiscount(id, DiscountType.Amount, 10.55m, "helper");
        AssertLine(cart, DiscountType.Amount, 10.55m, 10.55m, 89.50m);
        cart.SetLineDiscount(id, DiscountType.Amount, 100.05m, "helper");
        AssertLine(cart, DiscountType.Amount, 100.05m, 100.05m, 0m);
    }

    [Fact(DisplayName = "BIL-04/05: invalid line discount rejected with clear message, never clamped")]
    public void BIL04_LineDiscount_InvalidRejected()
    {
        var cart = new CartViewModel();
        cart.AddService(Guid.NewGuid(), "Haircut", 100m);
        var id = cart.Snapshot.Lines[0].LineId;
        var ex = Assert.Throws<BillValidationException>(() => cart.SetLineDiscount(id, DiscountType.Amount, 100.01m, "helper"));
        Assert.Contains("cannot exceed", ex.Message);
        Assert.Throws<BillValidationException>(() => cart.SetLineDiscount(id, DiscountType.Percent, 100.01m, "helper"));
        Assert.Throws<BillValidationException>(() => cart.SetLineDiscount(id, DiscountType.Percent, -1m, "helper"));
        Assert.Throws<BillValidationException>(() => cart.SetLineDiscount(id, DiscountType.Amount, 1.234m, "helper"));
        Assert.Throws<BillValidationException>(() => cart.SetLineDiscount(id, DiscountType.None, 1m, "helper"));
        Assert.Throws<BillValidationException>(() => cart.SetLineDiscount(id, DiscountType.Percent, 10m, "cashier"));
        var line = Assert.Single(cart.Snapshot.Lines);
        Assert.Equal((DiscountType.None, 0m, 0m, 100m), (line.DiscountType, line.DiscountValue, line.DiscountAmount, line.LineTotal));
    }

    [Fact(DisplayName = "BIL-04/D5: half-cent full-discount edge stores exactly BillMath's clamped amount")]
    public void BIL04_LineDiscount_HalfCentEdge()
    {
        var cart = new CartViewModel();
        cart.AddService(Guid.NewGuid(), "Edge", 0.50m);
        var id = cart.Snapshot.Lines[0].LineId;
        cart.ChangeQuantity(id, 2.01m);
        var expected = BillMath.ComputeLine("Edge", 2.01m, 0.50m, DiscountType.Percent, 100m);
        cart.SetLineDiscount(id, DiscountType.Percent, 100m, "helper");
        var line = Assert.Single(cart.Snapshot.Lines);
        Assert.Equal((expected.DiscountAmount, expected.LineTotal), (line.DiscountAmount, line.LineTotal));
        Assert.Equal((1.00m, 0.01m), (line.DiscountAmount, line.LineTotal));
    }

    [Fact(DisplayName = "BIL-04/05: bill discount applies after line discounts, both coexist, stored for report")]
    public void BIL04_BillDiscount_AfterLineDiscounts()
    {
        var cart = new CartViewModel();
        cart.AddService(Guid.NewGuid(), "Haircut", 1000m);
        cart.AddService(Guid.NewGuid(), "Facial", 2000m);
        cart.SetLineDiscount(cart.Snapshot.Lines[0].LineId, DiscountType.Percent, 10m, "helper");
        cart.SetBillDiscount(DiscountType.Amount, 100m, "helper");
        var snap = cart.Snapshot;
        Assert.Equal(2900m, snap.Subtotal);
        Assert.Equal((DiscountType.Amount, 100m, 100m, 2800m),
            (snap.BillDiscountType, snap.BillDiscountValue, snap.BillDiscountAmount, snap.Total));
        var expected = BillMath.ComputeTotals(
            snap.Lines.Select(line => new LineResult(line.Description, 0m, line.DiscountType,
                line.DiscountValue, line.DiscountAmount, line.LineTotal)).ToList(),
            DiscountType.Amount, 100m, 0m);
        Assert.Equal((expected.DiscountAmount, expected.Total), (snap.BillDiscountAmount, snap.Total));
        cart.SetBillDiscount(DiscountType.Percent, 10m, "manager");
        Assert.Equal((290m, 2610m), (cart.Snapshot.BillDiscountAmount, cart.Snapshot.Total));
    }

    [Theory(DisplayName = "BIL-04/D5: every role may discount up to 100 percent; zero total needs no payment rows")]
    [InlineData("helper")]
    [InlineData("manager")]
    [InlineData("owner")]
    public void BIL04_NoRoleCap_ZeroTotal(string role)
    {
        var cart = new CartViewModel();
        cart.AddService(Guid.NewGuid(), "Haircut", 500m);
        cart.SetBillDiscount(DiscountType.Percent, 100m, role);
        Assert.Equal((500m, 0m), (cart.Snapshot.BillDiscountAmount, cart.Snapshot.Total));
        Assert.False(cart.Snapshot.RequiresPayment);
        BillMath.ValidatePayments(cart.Snapshot.Total, []);
        Assert.Throws<BillValidationException>(() => BillMath.ValidatePayments(cart.Snapshot.Total, [new PaymentInput("cash", 1m)]));
    }

    [Fact(DisplayName = "BIL-04: bill discount above subtotal/percent over 100 rejected, prior state unchanged")]
    public void BIL04_BillDiscount_Invalid()
    {
        var cart = new CartViewModel();
        cart.AddService(Guid.NewGuid(), "Haircut", 100m);
        cart.SetBillDiscount(DiscountType.Amount, 100m, "helper");
        Assert.Throws<BillValidationException>(() => cart.SetBillDiscount(DiscountType.Amount, 100.01m, "helper"));
        Assert.Throws<BillValidationException>(() => cart.SetBillDiscount(DiscountType.Percent, 100.01m, "helper"));
        Assert.Throws<BillValidationException>(() => cart.SetBillDiscount(DiscountType.None, 1m, "helper"));
        Assert.Throws<BillValidationException>(() => cart.SetBillDiscount(DiscountType.Amount, -1m, "helper"));
        Assert.Throws<BillValidationException>(() => cart.SetBillDiscount(DiscountType.Amount, 1m, "cashier"));
        Assert.Throws<BillValidationException>(() => new CartViewModel().SetBillDiscount(DiscountType.Amount, 1m, "owner"));
        var snap = cart.Snapshot;
        Assert.Equal((DiscountType.Amount, 100m, 100m, 0m),
            (snap.BillDiscountType, snap.BillDiscountValue, snap.BillDiscountAmount, snap.Total));
    }

    [Fact(DisplayName = "BIL-06: service lines need active branch helper, product optional, readiness reports missing")]
    public void BIL06_Helper_RequiredPerServiceLine()
    {
        var cart = new CartViewModel();
        cart.SetStaffDirectory(Directory);
        cart.AddService(Guid.NewGuid(), "Haircut", 100m);
        cart.AddProduct(Guid.NewGuid(), "Shampoo", 50m);
        Assert.False(cart.IsCheckoutReady);
        Assert.Equal("Haircut", Assert.Single(cart.LinesMissingHelper).Description);
        var service = cart.Snapshot.Lines[0];
        var product = cart.Snapshot.Lines[1];
        cart.AssignHelper(service.LineId, StaffA);
        Assert.True(cart.IsCheckoutReady);
        Assert.Empty(cart.LinesMissingHelper);
        cart.AssignHelper(product.LineId, StaffB);
        Assert.Equal(StaffB, cart.Snapshot.Lines[1].StaffId);
        Assert.Throws<BillValidationException>(() => cart.AssignHelper(service.LineId, Guid.NewGuid()));
        Assert.Throws<BillValidationException>(() => cart.AssignHelper(Guid.NewGuid(), StaffA));
    }

    [Fact(DisplayName = "BIL-06: package-expanded service lines each need a helper")]
    public void BIL06_Helper_PackageLines()
    {
        var package = new CataloguePackage(Guid.NewGuid(), "Bridal", 5000m, [
            new CataloguePackageItem(Guid.NewGuid(), "Haircut", 1m, 1500m),
            new CataloguePackageItem(Guid.NewGuid(), "Facial", 2m, 1000m)]);
        var cart = new CartViewModel();
        cart.SetStaffDirectory(Directory);
        cart.AddPackage(package);
        Assert.Equal(3, cart.Snapshot.Lines.Count);
        Assert.Equal(3, cart.LinesMissingHelper.Count);
        cart.AssignHelper(cart.Snapshot.Lines[0].LineId, StaffA);
        Assert.False(cart.IsCheckoutReady);
        cart.AssignHelper(cart.Snapshot.Lines[1].LineId, StaffA);
        cart.AssignHelper(cart.Snapshot.Lines[2].LineId, StaffB);
        Assert.True(cart.IsCheckoutReady);
    }

    [Fact(DisplayName = "BIL-06: directory refresh clears a helper who is no longer active in branch")]
    public void BIL06_Helper_DirectoryRefresh()
    {
        var cart = new CartViewModel();
        cart.SetStaffDirectory(Directory);
        cart.AddService(Guid.NewGuid(), "Haircut", 100m);
        var line = cart.Snapshot.Lines[0];
        cart.AssignHelper(line.LineId, StaffA);
        Assert.True(cart.IsCheckoutReady);
        cart.SetStaffDirectory([new CheckoutStaff(StaffB, "Bilal")]);
        Assert.Null(cart.Snapshot.Lines[0].StaffId);
        Assert.False(cart.IsCheckoutReady);
        Assert.Equal("Haircut", Assert.Single(cart.LinesMissingHelper).Description);
    }

    private static void AssertLine(CartViewModel cart, DiscountType type, decimal value, decimal amount, decimal total)
    {
        var line = Assert.Single(cart.Snapshot.Lines);
        Assert.Equal((type, value, amount, total), (line.DiscountType, line.DiscountValue, line.DiscountAmount, line.LineTotal));
    }
}
