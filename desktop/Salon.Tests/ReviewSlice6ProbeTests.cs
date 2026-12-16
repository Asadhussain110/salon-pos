using Microsoft.EntityFrameworkCore;
using Salon.Core;
using Salon.Data;
using Salon.Services.Auth;
using Salon.Services.Checkout;
using Salon.ViewModels;

namespace Salon.Tests;

public sealed partial class CheckoutSaveTests
{
    [Theory]
    [InlineData("unknown")] [InlineData("inactive")] [InlineData("departed")]
    [InlineData("unassigned")] [InlineData("wrong branch")] [InlineData("wrong device")]
    public void BIL07_P1_InvalidCustomerActor(string scenario)
    {
        using var db = Open("actor"); var f = Seed(db);
        using var c = Context(db);
        var actor = Guid.NewGuid();
        var other = Guid.NewGuid();
        c.Branches.Add(new(other, "Other", null, null, true, Now, Now));
        c.Devices.Add(new(other, f.Branch, "Other", "D2", "windows", false, false, Now, Now));
        if (scenario != "unknown")
        {
            c.Staff.Add(c.Staff.Single() with { Id = actor, Role = "helper", IsActive = scenario != "inactive",
                LeftOn = scenario == "departed" ? new DateOnly(2026, 6, 1) : null });
            if (scenario != "unassigned") c.StaffBranches.Add(new(actor, scenario == "wrong branch" ? other : f.Branch));
        }
        c.SaveChanges();
        var error = Assert.Throws<CustomerWriteException>(() => new LocalCustomerDirectory(db)
            .CreateOrGet("Private", "03211234567", actor, scenario == "wrong device" ? other : null));
        Assert.Equal("Customer could not be saved on this PC.", error.Message);
        Assert.Equal(f.Customer, Assert.Single(c.Customers).Id);
        Assert.Empty(c.Outbox);
    }

    [Theory]
    [InlineData("owner")] [InlineData("manager")] [InlineData("helper")]
    public async Task BIL06_BIL17_BIL20_P2_UnlinkedBranch(string role)
    {
        using var db = Open("owner"); var f = Seed(db);
        using var c = Context(db);
        var other = Guid.NewGuid();
        c.Branches.Add(new(other, "First", null, null, true, Now, Now));
        c.StaffBranches.Remove(c.StaffBranches.Single());
        c.StaffBranches.Add(new(f.Actor, other));
        c.Entry(c.Staff.Single()).Property(s => s.Role).CurrentValue = role;
        c.SaveChanges();
        var receipts = new ReceiptActions(db, () => false);
        var roster = new LocalCheckoutStaff(db).ActiveForBranch(f.Branch);
        CheckoutSaveResult Save() => new CheckoutSaveService(db).Save(Vm(Cart(f)), f.Actor);
        if (role != "owner")
        {
            Assert.Empty(roster);
            Assert.Throws<CheckoutSaveException>(() => Save());
            Assert.Throws<CheckoutSaveException>(() => receipts.Recent(f.Actor));
            return;
        }
        Assert.Equal(f.Actor, Assert.Single(roster).Id);
        Assert.Empty(receipts.Recent(f.Actor));
        var id = Save().BillId;
        Assert.Equal(id, Assert.Single(receipts.Recent(f.Actor)).BillId);
        await receipts.VoidAsync(id, f.Actor, "mistake");
        Assert.Equal("void", Assert.Single(receipts.Recent(f.Actor)).Status);
    }

    [Fact]
    public void BIL06_P4_DepartedStaffHidden()
    {
        using var db = Open("departed"); var f = Seed(db);
        using var c = Context(db);
        c.Entry(c.Staff.Single()).Property(s => s.LeftOn).CurrentValue = new DateOnly(2026, 6, 1);
        c.SaveChanges();
        Assert.Empty(new LocalCheckoutStaff(db).ActiveForBranch(f.Branch));
        Assert.Null(new OfflinePinService(db, TimeProvider.System).GetActiveActor(f.Actor));
        Assert.Throws<CheckoutSaveException>(() => new CheckoutSaveService(db).Save(Vm(Cart(f)), f.Actor));
    }
}
