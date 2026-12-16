using Microsoft.EntityFrameworkCore;
using Salon.Core;
using Salon.Data;
using Salon.Services.Auth;
using Salon.Services.Checkout;
using Salon.ViewModels;

namespace Salon.Tests;

public sealed partial class CheckoutSaveTests
{
    [Fact]
    public void BIL07_SYN01_ValidActorOutboxFailureRollsBack()
    {
        using var db = Open("customer-rollback"); var f = Seed(db);
        using var c = Context(db);
        c.Database.ExecuteSqlRaw("create trigger reject before insert on outbox begin select raise(abort,'private'); end;");
        Assert.Throws<CustomerWriteException>(() => new LocalCustomerDirectory(db)
            .CreateOrGet("Guest", "03211234567", f.Actor, f.Device));
        Assert.Equal(f.Customer, Assert.Single(c.Customers).Id);
        Assert.Empty(c.Outbox);
    }

    [Fact]
    public void BIL06_BIL07_InactiveBranchBlocksEvenOwner()
    {
        using var db = Open("closed"); var f = Seed(db);
        using var c = Context(db);
        c.Entry(c.Branches.Single()).Property(x => x.IsActive).CurrentValue = false;
        c.SaveChanges();
        Assert.Empty(new LocalCheckoutStaff(db).ActiveForBranch(f.Branch));
        Assert.Throws<CustomerWriteException>(() => new LocalCustomerDirectory(db)
            .CreateOrGet("Guest", "03001234567", f.Actor));
        var error = Assert.Throws<CheckoutSaveException>(() => new ReceiptActions(db, () => false).Recent(f.Actor));
        Assert.Equal("Active staff assigned to this branch are required.", error.Message);
        Assert.Empty(c.Outbox);
    }

    [Fact]
    public void BIL19_Clock()
    {
        using var db = Open("clock"); var f = Seed(db);
        var clock = new FixedTimeProvider(Now);
        var customer = new LocalCustomerDirectory(db, clock).CreateOrGet("Guest", "03211234567", f.Actor);
        new CheckoutSaveService(db, clock).Save(Vm(Cart(f)), f.Actor);
        using var c = Context(db);
        var row = c.Customers.Single(x => x.Id == customer.Id);
        Assert.Equal((Now, Now, Now), (row.CreatedAt, row.UpdatedAt, c.BillCounters.Single().UpdatedAt));
    }

    [Fact]
    public void BIL07_P5_InactivePhoneRefused()
    {
        using var db = Open("inactive"); var f = Seed(db);
        using var c = Context(db);
        c.Entry(c.Customers.Single()).Property(x => x.IsActive).CurrentValue = false;
        c.SaveChanges();
        var error = Assert.Throws<CustomerWriteException>(() => new LocalCustomerDirectory(db)
            .CreateOrGet("Private", "+92 3001234567", f.Actor));
        Assert.Equal("Customer is inactive. Use the existing record or ask the owner to reactivate.", error.Message);
        Assert.False(Assert.Single(c.Customers.AsNoTracking()).IsActive);
        Assert.Empty(c.Outbox);
    }

    [Fact]
    public async Task BIL13_P6_DuplicatePendingParents()
    {
        using var db = Open("duplicate"); var f = Seed(db);
        var actions = new ReceiptActions(db, () => true);
        using var c = Context(db);
        var id = new CheckoutSaveService(db).Save(Vm(Cart(f)), f.Actor).BillId;
        c.Outbox.Add(c.Outbox.Single(x => x.Table == "bills") with { Seq = 0, Id = Guid.NewGuid() });
        c.SaveChanges();
        var printer = new RecordingPrinter();
        Assert.Throws<CheckoutSaveException>(() => actions.Print(id, f.Actor, printer, false));
        await Assert.ThrowsAsync<CheckoutSaveException>(() => actions.VoidAsync(id, f.Actor, "error"));
        Assert.Equal(0, printer.Prints);
        Assert.Empty(c.BillShares);
        Assert.Equal("completed", c.Bills.Single().Status);
        for (var i = 0; i < 2; i++)
            c.Outbox.Add(OutboxMessage.Create("customers", "insert", f.Customer, "{}", f.Actor));
        c.SaveChanges();
        Assert.Throws<CheckoutSaveException>(() => new CheckoutSaveService(db).Save(Vm(Cart(f)), f.Actor));
        Assert.Single(c.Bills);
    }

    [Fact]
    public async Task BIL13_BIL17_P7_Void()
    {
        using var db = Open("void-receipt"); var f = Seed(db);
        var clock = new FixedTimeProvider(Now);
        var actions = new ReceiptActions(db, () => true, clock);
        var id = new CheckoutSaveService(db, clock).Save(Vm(Cart(f)), f.Actor).BillId;
        await actions.VoidAsync(id, f.Actor, "sensitive");
        var link = new RecordingLink();
        Assert.Throws<CheckoutSaveException>(() => actions.Share(id, f.Actor, BillShareChannel.WhatsApp, link));
        Assert.Equal(0, link.Opens);
        using var c = Context(db);
        Assert.Empty(c.BillShares);
        actions.Print(id, f.Actor, new VoidPrinter(), false);
        Assert.Equal("print", Assert.Single(c.BillShares).Channel);
    }

    private sealed class VoidPrinter : IReceiptPrinter
    {
        public void Print(IReadOnlyList<string> lines)
        {
            Assert.Contains("VOID 14/12/2026", lines);
            Assert.DoesNotContain("sensitive", string.Join(" ", lines));
        }
    }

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
