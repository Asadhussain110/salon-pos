using Microsoft.EntityFrameworkCore;
using Salon.Data;
using Salon.Sync;
using Salon.ViewModels;

namespace Salon.Tests;

public sealed partial class CheckoutSaveTests
{
    [Fact(DisplayName = "FIN-12 K6 K5: line totals, supplier balances and immediate payment share one transaction")]
    public void FIN12_PurchaseItems_TotalAndSupplierBalance()
    {
        using var db = Open("buy"); var f = Seed(db); using var c = Context(db);
        var vm = Expenses(db, f.Actor);
        Assert.True(vm.SaveSupplier(new("Salon Supply", "03001234567")), vm.Error);
        var supplier = Assert.Single(vm.Suppliers);
        Assert.True(vm.SaveSupplier(supplier with { Name = "Wholesale" }), vm.Error);
        Assert.Equal("Wholesale", Assert.Single(vm.Suppliers).Name);
        var create = c.Outbox.Single(x => x.Op == "insert");
        Assert.Equal(create.Id, c.Outbox.Single(x => x.Op == "update").DependsOn);
        ExpenseViewModel.Line[] lines = [new("Oil", "consumable", 1.5m, 1.01m), new("Dryer", "equipment", 2, 50)];
        Assert.True(vm.Buy(supplier.Id, lines, 10, "bank_transfer"), vm.Error);
        var bill = Assert.Single(vm.Invoices);
        Assert.Equal(101.52m, bill.Order.TotalAmount);
        Assert.Equal(91.52m, bill.Remaining);
        Assert.Equal(101.52m, vm.Items(bill.Order.Id).Sum(x => x.LineTotal));
        var header = c.Outbox.Single(x => x.Table == "purchases");
        Assert.Equal(create.Id, header.DependsOn);
        Assert.All(c.Outbox.Where(x => x.Table == "purchase_items" || x.Table == "payable_payments"),
            x => Assert.Equal(header.Id, x.DependsOn));
        Assert.False(vm.PayPurchase(bill.Order.Id, 91.53m, "cash"));
        Assert.True(vm.PayPurchase(bill.Order.Id, 91.52m, "cash"), vm.Error);
        Assert.True(vm.Buy(supplier.Id, lines));
        Assert.Equal(101.52m, Assert.Single(vm.SupplierBalances).Remaining);
        Assert.False(vm.PayPurchase(bill.Order.Id, 0.01m, "cash"));
        Assert.Equal(2, c.PayablePayments.Count());
    }

    [Fact(DisplayName = "FIN-12: manager access, invalid lines, licence, rollback and helper isolation")]
    public void FIN12_HelperCost()
    {
        using var db = Open("supply"); var f = Seed(db); using var c = Context(db);
        c.Staff.ExecuteUpdate(s => s.SetProperty(x => x.Role, "manager"));
        var vm = Expenses(db, f.Actor);
        Assert.True(vm.SaveSupplier(new("Vendor")), vm.Error);
        var supplier = Assert.Single(vm.Suppliers);
        ExpenseViewModel.Line item = new("Mirror", "equipment", 1, 40);
        foreach (var bad in new[] { item with { Category = "asset" }, item with { Quantity = 0 },
            item with { UnitCost = 0.001m }, item with { Description = "" }, item with { ProductId = Guid.NewGuid() } })
            Assert.False(vm.Buy(supplier.Id, [bad]));
        Assert.False(vm.Buy(supplier.Id, []));
        Assert.False(vm.Buy(supplier.Id, [item], 41, "cash"));
        Assert.False(vm.Buy(supplier.Id, [item], 1, "credit"));
        Assert.False(Expenses(db, f.Actor, false).Buy(supplier.Id, [item]));
        c.Database.ExecuteSqlRaw("create trigger fail before insert on outbox when new.[table]='purchase_items' begin select raise(abort,'test'); end;");
        Assert.False(vm.Buy(supplier.Id, [item], 20, "cash"));
        c.Database.ExecuteSqlRaw("drop trigger fail");
        Assert.Empty(c.Purchases); Assert.Empty(c.PurchaseItems); Assert.Empty(c.PayablePayments);
        Assert.Single(c.Outbox);
        Assert.True(vm.Buy(supplier.Id, [item]), vm.Error);
        var id = Assert.Single(vm.Invoices).Order.Id;
        Assert.Equal(40, Assert.Single(vm.Items(id)).UnitCost);
        c.Staff.ExecuteUpdate(s => s.SetProperty(x => x.Role, "helper"));
        Assert.Empty(vm.Items(id));
        Assert.Empty(vm.Invoices); Assert.Empty(vm.Suppliers); Assert.Empty(vm.SupplierBalances);
        Assert.False(vm.SaveSupplier(new("Fake"))); Assert.False(vm.SaveSupplier(supplier));
        Assert.False(vm.Buy(supplier.Id, [item])); Assert.False(vm.PayPurchase(id, 1, "cash"));
    }
}
