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
        using var db = Open("buy"); var f = SeedWithTill(db); using var c = Context(db);
        var vm = Expenses(db, f.Actor);
        Assert.False(vm.SaveSupplier(new("Bad", "not-a-phone")));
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
        using var db = Open("supply"); var f = SeedWithTill(db); using var c = Context(db);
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

    [Fact(DisplayName = "FIN-12 K7: warn on negative branch stock without manufacturing receipts")]
    public void FIN12_NegativeStock()
    {
        using var db = Open("warning"); var f = Seed(db); using var c = Context(db);
        c.Products.Add(new(f.Branch, null, "Oil", null, 100, true, 0, true, Now, Now));
        c.StockMovements.Add(new(Guid.NewGuid(), f.Branch, f.Device, f.Branch, -2, "sale",
            null, null, null, Now, f.Actor, default));
        c.SaveChanges();
        var vm = Expenses(db, f.Actor);
        Assert.True(vm.SaveSupplier(new("Wholesale")));
        var supplier = Assert.Single(vm.Suppliers);
        Assert.True(vm.Buy(supplier.Id, [new("", "stock", 1, 5, f.Branch)]), vm.Error);
        Assert.Contains("Oil", Assert.Single(vm.StockWarnings));
        Assert.Single(c.StockMovements);
        Assert.DoesNotContain(c.Outbox, x => x.Table == "stock_movements");
        c.Staff.ExecuteUpdate(s => s.SetProperty(x => x.Role, "helper"));
        Assert.Empty(vm.StockWarnings);
    }

    [Fact(DisplayName = "FIN-12 FIN-13 K5 K6: bank cash cash, server costs and stock, equipment asset, helper denial and replay")]
    public async Task FIN13_PurchaseHarness()
    {
        Guid? supplier = null;
        try
        {
            await WithTill(async (db, owner, device, till, worker, clock) =>
            {
                var b = owner.Branch;
                var (helper, token) = await BranchActor(db, b, "helper");
                await ExecuteAsync("insert into products(id,name,sale_price,track_stock) values (@b,'Shampoo',100,true)", ("b", b));
                using var c = Context(db);
                c.Products.Add(new(b, null, "Shampoo", null, 100, true, 0, true, Now, Now));
                // Simulate a product whose ACK was lost and whose next retry is delayed.
                c.Outbox.Add(OutboxMessage.Create("products", "insert", b,
                    OutboxPayload.Serialize(c.Products.Local.Single(p => p.Id == b)), owner.Staff)
                    with { NextAttemptAt = DateTimeOffset.UtcNow.AddDays(1) });
                c.SaveChanges();
                Assert.True(till.Open(5000, Notes(5000)));
                var vm = Expenses(db, owner.Staff);
                Assert.True(vm.SaveSupplier(new("Depot")), vm.Error);
                var vendor = Assert.Single(vm.Suppliers);
                supplier = vendor.Id;
                Assert.True(vm.SaveSupplier(vendor with { Name = "Supply House" }), vm.Error);
                Assert.True(vm.Buy(vendor.Id, [new("", "stock", 2, 35.25m, b),
                    new("Oil", "consumable", 1, 29.50m), new("Chair", "equipment", 1, 200)],
                    100, "bank_transfer"), vm.Error);
                var bill = Assert.Single(vm.Invoices).Order;
                Assert.Equal(300, bill.TotalAmount);
                Assert.True(vm.PayPurchase(bill.Id, 80, "cash"), vm.Error);
                Assert.Equal(120, Assert.Single(vm.SupplierBalances).Remaining);
                Assert.True(vm.PayPurchase(bill.Id, 120, "cash"), vm.Error);
                Assert.False(vm.PayPurchase(bill.Id, .01m, "cash"));
                Assert.Equal(0, Assert.Single(vm.SupplierBalances).Remaining);
                Assert.Equal(3, c.PayablePayments.Count());
                Assert.Empty(c.StockMovements);
                Assert.True(await till.RefreshAsync(false));
                Assert.Equal(4800, till.State!.Expected);
                var stock = vm.Items(bill.Id).Single(x => x.ProductId == b);
                var count = c.Outbox.Count();
                Assert.Equal(11, count);
                Assert.Equal(3, await worker.PushPendingAsync()); // till, supplier and its edit
                Assert.Equal(0, await ScalarAsync<long>("select count(*) from purchases where branch_id=@b", ("b", b)));
                Assert.Equal(1, c.Database.ExecuteSqlRaw("update outbox set next_attempt_at=null where [table]='products'"));
                Assert.Equal(3, c.Outbox.Count(x => x.Table == "purchase_items"));
                Assert.All(c.Outbox.Where(x => x.Table == "purchase_items"), x => Assert.Contains("\"unit_cost\"", x.Payload));
                const string trial = " from rpt_trial_balance(now(),@b)";
                Task<decimal> Trial(string sql) => OwnerScalarAsync<decimal>(sql, ("b", b));
                for (var pass = 0; pass < 2; pass++)
                {
                    if (pass == 1) Assert.Equal(count, c.Database.ExecuteSqlRaw("update outbox set status='pending'"));
                    Assert.Equal(pass == 0 ? count - 3 : count, await worker.PushPendingAsync());
                    Assert.True(await till.RefreshAsync(true), till.Error);
                    Assert.False(till.State!.Offline);
                    Assert.Equal(4800, till.State.Expected);
                    Assert.Equal("Supply House", await ScalarAsync<string>("select name from suppliers where id=@s", ("s", vendor.Id)));
                    Assert.Equal(35.25m, await ScalarAsync<decimal>("select cost_price from product_costs where product_id=@b", ("b", b)));
                    Assert.Equal(35.25m, await ScalarAsync<decimal>("select unit_cost from purchase_items where id=@i", ("i", stock.Id)));
                    Assert.Equal(1, await ScalarAsync<long>("select count(*) from stock_movements where branch_id=@b", ("b", b)));
                    Assert.Equal(2, await ScalarAsync<decimal>("select quantity_change from stock_movements where ref_id=@i and reason='purchase'", ("i", stock.Id)));
                    Assert.Equal(6, await ScalarAsync<long>("select count(*) from journal_entries where branch_id=@b and source_type in ('purchase_item','payable_payment')", ("b", b)));
                    Assert.Equal(0, await Trial("select sum(debit-credit)" + trial));
                    Assert.Equal(0, await Trial("select credit-debit" + trial + " where code='2000'"));
                    Assert.Equal(4800, await Trial("select debit-credit" + trial + " where code='1000'"));
                    Assert.Equal(100, await Trial("select credit-debit" + trial + " where code='1010'"));
                    Assert.Equal(70.50m, await Trial("select debit" + trial + " where code='1200'"));
                    Assert.Equal(29.50m, await Trial("select debit" + trial + " where code='5700'"));
                    Assert.Equal(200, await Trial("select debit" + trial + " where code='1500'"));
                }
                // An older purchase synchronized after the current invoice must not roll back cost.
                await ExecuteAsync("""
                    insert into purchase_items(purchase_id,device_id,product_id,description,category,quantity,unit_cost,line_total,created_at,created_by)
                    select purchase_id,device_id,product_id,description,category,1,9,9,created_at-interval '1 day',created_by
                      from purchase_items where id=@i
                    """, ("i", stock.Id));
                Assert.Equal(35.25m, await ScalarAsync<decimal>("select cost_price from product_costs where product_id=@b", ("b", b)));
                var rest = new SalonRestClient(Rest);
                Assert.Contains("unit_cost", await rest.FetchRowAsync("purchase_items", stock.Id,
                    new(owner.Staff, owner.Token), default));
                var session = new ActorSession(helper, token);
                var directory = new PullPageRequest("supplier_directory", null, null, null, null, ["id"]);
                Assert.Contains(await rest.PullPageAsync(directory, new(owner.Staff, owner.Token), default),
                    x => x.Contains(vendor.Id.ToString()));
                Assert.Empty(await rest.PullPageAsync(directory, session, default));
                var denied = await Assert.ThrowsAsync<HttpRequestException>(() =>
                    rest.FetchRowAsync("purchase_items", stock.Id, session, default));
                Assert.Contains("did not return exactly one row", denied.Message);
                await Assert.ThrowsAsync<HttpRequestException>(() => rest.FetchRowAsync("suppliers", vendor.Id, session, default));
            });
        }
        finally
        {
            if (supplier.HasValue) await ExecuteAsync("delete from suppliers where id=@s; delete from audit_log where record_id=@s::text", ("s", supplier.Value));
        }
    }
}
