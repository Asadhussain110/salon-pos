using Microsoft.EntityFrameworkCore;
using Salon.Core;
using Salon.Data;
using Salon.Services.Checkout;
using Salon.Sync;
using Salon.ViewModels;

namespace Salon.Tests;

public sealed partial class CheckoutSaveTests
{
    private static async Task SeedDay(SalonDbContext c, HarnessOwner owner, Guid device)
    {
        var b = owner.Branch;
        var phone = "038" + Random.Shared.Next(10_000_000, 99_999_999);
        var package = b.ToString("N");
        await ExecuteAsync("""
            insert into customers(id,phone,full_name,credit_allowed) values (@b,@phone,'Test',true);
            insert into packages(id,name,price) values (@b,@p,6000);
            insert into package_items(package_id,service_id,quantity) values (@b,@s,2);
            insert into products(id,name,sale_price,track_stock) values (@b,'Shampoo',800,false);
            insert into product_costs(product_id,cost_price) values (@b,500);
            """, ("b", b), ("p", package), ("s", owner.Service), ("phone", phone));
        c.Products.Add(new(b, null, "Shampoo", null, 800, false, 0, true, Now, Now));
        c.Packages.Add(new(b, package, null, 6000, true, "local", null, Now, Now));
        c.PackageItems.Add(new Salon.Data.PackageItem(b, owner.Service, 2));
        c.Customers.Add(new(b, phone, "Test", null, null, null, true, null, true, device, owner.Staff, Now, Now));
        c.SaveChanges();
    }

    [Fact(DisplayName = "FIN-05/FIN-07/FIN-19 E1: five sales, void, helper payout, withdrawal and approved day")]
    public async Task FIN05_TillGoldenDay()
    {
        await WithTill(async (db, owner, device, vm, worker, clock) =>
        {
            using var c = Context(db);
            await SeedDay(c, owner, device);
            var b = owner.Branch;
            var (helper, jwt) = await BranchActor(db, b, "helper");
            var sessions = new FakeActorSessions().Add(owner.Staff, owner.Token).Add(helper, jwt);
            var rest = new SalonRestClient(Rest);
            var push = new OutboxPushWorker(db, sessions, rest);
            Task<decimal> Ledger(string sql) => OwnerScalarAsync<decimal>(sql, ("b", b));
            const string lines = " from journal_lines l join journal_entries e on e.id=l.entry_id where e.branch_id=@b";
            const string trial = " from rpt_trial_balance(now(),@b)";
            decimal gross = 0;
            async Task Event(decimal drawer, decimal posted)
            {
                Assert.True(await push.PushPendingAsync() > 0);
                Assert.Empty(c.Outbox.AsNoTracking().Where(x => x.Status != "done"));
                Assert.Equal(drawer, await Ledger("select debit-credit" + trial + " where code='1000'"));
                gross += posted;
                Assert.Equal(gross, await Ledger("select sum(l.debit)" + lines));
                Assert.Equal(gross, await Ledger("select sum(l.credit)" + lines));
                clock.Now = clock.Now.AddMinutes(1);
            }
            Guid Sale(CartViewModel cart, params PaymentLine[] payments) =>
                new CheckoutSaveService(db, clock).Save(Pay(db, cart, payments), owner.Staff).BillId;
            Assert.True(vm.Open(5000, Notes(5000)));
            var id = c.TillSessions.Single().Id;
            await Event(5000, 5000);
            Assert.True(vm.TopUp(id, 2000, Notes(2000)));
            await Event(7000, 2000);
            var split = Make(owner with { ServicePrice = 3000 });
            split.SetCustomer(b);
            split.SetLineDiscount(split.Snapshot.Lines.Single().LineId, DiscountType.Amount, 100, "owner");
            split.SetBillDiscount(DiscountType.Amount, 100, "owner");
            Sale(split, new("cash", 1000), new("easypaisa", 1000), new("credit", 800));
            await Event(8000, 5200);
            var retail = new CartViewModel(); retail.AddProduct(b, "Shampoo", 800);
            retail.ChangeQuantity(retail.Snapshot.Lines.Single().LineId, 2);
            Sale(retail, new PaymentLine("cash", 1600));
            await Event(9600, 4200);
            var custom = new CartViewModel(); custom.AddCustom("Custom", 500);
            custom.SetBillDiscount(DiscountType.Amount, 50, "owner");
            var voided = Sale(custom, new PaymentLine("cash", 450));
            await Event(10050, 1000);
            Sale(Make(owner, new CataloguePackage(b, b.ToString("N"), 6000,
                [new CataloguePackageItem(owner.Service, owner.ServiceName, 2, owner.ServicePrice)])), new PaymentLine("cash", 6000));
            await Event(16050, 12000);
            var credit = Make(owner with { ServicePrice = 700 }); credit.SetCustomer(b);
            Sale(credit, new PaymentLine("credit", 700));
            await Event(16050, 700);
            await new ReceiptActions(db, () => false, clock).VoidAsync(voided, owner.Staff, "duplicate");
            await Event(15600, 1000);
            Payout(db, owner with { Staff = helper }, device, clock.Now);
            await Event(15300, 300);
            Assert.True(vm.Withdraw(id, 1000));
            await Event(14300, 1000);
            Assert.True(await vm.RefreshAsync(true));
            Assert.Equal(1000, vm.State!.NonCash["easypaisa"]);
            Assert.Equal(1500, vm.State.NonCash["credit"]);
            Assert.True(await vm.PrepareCloseAsync(id, true));
            Assert.Equal(14300, vm.ExpectedBeforeCount);
            Assert.True(await vm.CloseAsync(id, 13800, Denominations.FromCounts([(5000m,2),(1000m,3),(500m,1),(100m,3)])));
            await Event(13800, 500);
            Assert.Equal(32900, gross);
            Assert.True(vm.Approve(id));
            Assert.Equal(1, await push.PushPendingAsync());
            const string count = "select count(*)";
            var entries = await ScalarAsync<long>(count + " from journal_entries where branch_id=@b", ("b", b));
            var lineCount = await ScalarAsync<long>(count + lines, ("b", b));
            var replay = c.Database.ExecuteSqlRaw("update outbox set status='pending'");
            Assert.Equal(replay, await push.PushPendingAsync());
            Assert.Equal(entries, await ScalarAsync<long>(count + " from journal_entries where branch_id=@b", ("b", b)));
            Assert.Equal(lineCount, await ScalarAsync<long>(count + lines, ("b", b)));
            Assert.Equal(5, await ScalarAsync<long>(count + " from bills where branch_id=@b", ("b", b)));
            Assert.True(await vm.LoadResultAsync(id, true));
            Assert.Equal(new TillResult(id, 13800, 14300, -500, false), vm.Result);
            Assert.True(await ScalarAsync<bool>("select approved_by=@a and closing_cash_counted=13800 from till_sessions where id=@id", ("a", owner.Staff), ("id", id)));
            Assert.Equal(1500, await Ledger("select dues from customer_dues_list() where customer_id=@b"));
            foreach (var (code, net) in new (string, int)[] { ("1000",13800), ("1020",1000), ("1100",1500),
                ("1200",-1000), ("3000",-7000), ("3100",1000), ("4000",-9700), ("4100",-1600),
                ("4900",200), ("5000",1000), ("5400",300), ("5800",500) })
                Assert.Equal(net, await Ledger("select debit-credit" + trial + $" where code='{code}'"));
            Assert.Equal(19300, await Ledger("select sum(debit)" + trial));
            Assert.Equal(19300, await Ledger("select sum(credit)" + trial));
            var patch = c.Outbox.Single(x => x.Op == "update" && x.Payload.Contains("closing_cash_counted"));
            var changed = System.Text.Json.Nodes.JsonNode.Parse(OutboxUpdates.Sanitize(patch.Table, patch.Payload))!;
            changed["closing_cash_counted"] = 13900;
            var error = await Assert.ThrowsAsync<SalonRestException>(() => rest.PushUpdateAsync(patch.Table, id,
                changed.ToJsonString(), new(owner.Staff, owner.Token), default));
            Assert.Equal("a closed till session cannot be changed", error.SafeMessage);
        });
    }
}
