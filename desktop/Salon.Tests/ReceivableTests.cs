using Microsoft.EntityFrameworkCore;
using Salon.Data;
using Salon.Sync;
using Salon.ViewModels;

namespace Salon.Tests;

public sealed partial class CheckoutSaveTests
{
    private static Guid OnCredit(LocalDatabase db, Fixture f, int days = 0)
    {
        var sale = Vm(Cart(f)); sale.SetPayments([new("credit", 1000)]);
        return new CheckoutSaveService(db, new FixedTimeProvider(Now.AddDays(-days))).Save(sale, f.Actor).BillId;
    }

    [Theory(DisplayName = "FIN-14 FIN-15 K5 K9: all roles, age, payment methods and linked balance")]
    [InlineData("owner")] [InlineData("manager")] [InlineData("helper")]
    public async Task FIN14_PartialCollectionAndOverpayment(string role)
    {
        using var db = Open("collect"); var f = Seed(db); using var c = Context(db);
        var id = OnCredit(db, f, 8); OnCredit(db, f, 2);
        var vm = Expenses(db, f.Actor);
        Assert.False(vm.Receive(id, 1, "cash"));
        Assert.True(Till(db, f.Actor, new FixedTimeProvider(Now)).Open(5000, Notes(5000)));
        c.Staff.ExecuteUpdate(s => s.SetProperty(x => x.Role, role));
        Assert.Equal(8, Assert.Single(vm.Dues()).AgeDays);
        Assert.Equal(2, vm.DueBills(f.Customer).Count);
        Assert.False(vm.Receive(id, 0, "cash")); Assert.False(vm.Receive(id, 1, "credit"));
        Assert.False(Expenses(db, f.Actor, false).Receive(id, 1, "cash"));
        foreach (var method in new[] { "cash", "bank_transfer", "jazzcash", "easypaisa", "other" })
            Assert.True(vm.Receive(id, 100, method), vm.Error);
        Assert.Equal(5100, LocalMirrors.TillExpected(db, c.TillSessions.Single().Id).ExpectedCash);
        Assert.False(vm.Receive(id, 500.01m, "cash"));
        Assert.True(vm.Receive(id, 500, "other"));
        Assert.Equal(2, Assert.Single(vm.Dues()).AgeDays);
        Assert.Single(vm.DueBills(f.Customer)); Assert.Equal(2, vm.DueBills(f.Customer, false).Count);
        Assert.All(c.Outbox.Where(o => o.Table == "receivable_payments"),
            o => Assert.Equal(c.Outbox.Single(x => x.RecordId == id).Id, o.DependsOn));
        c.Staff.ExecuteUpdate(s => s.SetProperty(x => x.Role, "owner"));
        var ex = await Assert.ThrowsAsync<CheckoutSaveException>(() =>
            new ReceiptActions(db, () => false).VoidAsync(id, f.Actor, "mistake"));
        Assert.Contains("dues payment", ex.Message);
    }

    [Fact(DisplayName = "FIN-15 FIN-14: unlinked payment, reminder, owner write-off and rollback")]
    public void FIN15_DuesWriteOff()
    {
        using var db = Open("baddebt"); var f = Seed(db); using var c = Context(db);
        var id = OnCredit(db, f); var vm = Expenses(db, f.Actor);
        c.Customers.ExecuteUpdate(s => s.SetProperty(x => x.FullName, "A&B?"));
        c.ReceivablePayments.Add(new(Guid.NewGuid(), f.Customer, null, f.Branch, f.Device, "other",
            250, null, null, Now, f.Actor, default)); c.SaveChanges();
        var url = Assert.Single(vm.Dues("A&B")).Reminder;
        Assert.StartsWith("https://wa.me/923001234567?text=", url);
        Assert.Contains("A%26B%3F", url); Assert.Contains("PKR%20750", url); Assert.DoesNotContain(" ", url);
        Assert.False(vm.Receive(id, 750.01m, "other"));
        Assert.False(vm.WriteOff(id, 750.01m, "bad debt"));
        Assert.False(vm.WriteOff(id, 750, " ")); Assert.False(vm.WriteOff(id, 1, new string('x', 10000)));
        foreach (var role in new[] { "helper", "manager" })
        {
            c.Staff.ExecuteUpdate(s => s.SetProperty(x => x.Role, role));
            Assert.False(vm.WriteOff(id, 750, "bad debt"));
        }
        c.Staff.ExecuteUpdate(s => s.SetProperty(x => x.Role, "owner"));
        c.Database.ExecuteSqlRaw("create trigger fail before insert on outbox begin select raise(abort,'test'); end;");
        Assert.False(vm.WriteOff(id, 750, "bad debt")); Assert.Empty(c.ReceivableWriteoffs);
        c.Database.ExecuteSqlRaw("drop trigger fail");
        Assert.True(vm.WriteOff(id, 750, " bad debt "), vm.Error);
        Assert.Equal("bad debt", c.ReceivableWriteoffs.Single().Reason);
        Assert.Empty(vm.DueBills(f.Customer));
        Assert.Empty(vm.Dues()); Assert.Null(Assert.Single(vm.Dues(hasDues: false)).Reminder);
    }

    [Fact(DisplayName = "FIN-14 FIN-15: helper receipt, owner write-off, real RLS, no extra revenue on replay")]
    public Task FIN14_ReceivableHarness() => WithTill(async (db, owner, device, till, _, clock) =>
    {
        using var c = Context(db); var b = owner.Branch;
        await SeedDay(c, owner, device);
        var (helper, jwt) = await BranchActor(db, b, "helper");
        var (manager, token) = await BranchActor(db, b, "manager");
        var rest = new SalonRestClient(Rest);
        var push = new OutboxPushWorker(db, new FakeActorSessions().Add(owner.Staff, owner.Token).Add(helper, jwt), rest);
        Assert.True(till.Open(5000, Notes(5000)));
        var cart = Make(owner with { ServicePrice = 700 }); cart.SetCustomer(b);
        var id = new CheckoutSaveService(db, clock).Save(Pay(db, cart, new PaymentLine("credit", 700)), owner.Staff).BillId;
        Assert.True(Expenses(db, helper).Receive(id, 250, "cash"));
        var vm = Expenses(db, owner.Staff);
        Assert.True(vm.WriteOff(id, 100, "unrecoverable"));
        var due = Assert.Single(vm.Dues()).Amount;
        Assert.Equal(350, due);
        Assert.True(await till.RefreshAsync(false)); Assert.Equal(5250, till.State!.Expected);
        const string trial = " from rpt_trial_balance(now(),@b)";
        Task<decimal> Ledger(string sql) => OwnerScalarAsync<decimal>(sql, ("b", b));
        for (var pass = 0; pass < 2; pass++)
        {
            if (pass == 1) Assert.Equal(c.Outbox.Count(), c.Database.ExecuteSqlRaw("update outbox set status='pending'"));
            Assert.Equal(c.Outbox.Count(), await push.PushPendingAsync());
            Assert.Equal(due, await Ledger("select dues from customer_dues_list() where customer_id=@b"));
            Assert.True(await till.RefreshAsync(true)); Assert.Equal(5250, till.State.Expected);
            Assert.Equal(0, await Ledger("select sum(debit-credit)" + trial));
            Assert.Equal(700, await Ledger("select credit" + trial + " where code='4000'"));
            Assert.Equal(100, await Ledger("select debit" + trial + " where code='5900'"));
        }
        foreach (var session in new ActorSession[] { new(manager, token), new(helper, jwt) })
        {
            var row = c.ReceivableWriteoffs.Single() with { Id = Guid.NewGuid(), CreatedBy = session.ActorStaffId };
            var denial = await Assert.ThrowsAsync<SalonRestException>(() =>
                rest.PushInsertsAsync("receivable_writeoffs", [OutboxPayload.Serialize(row)], session, default));
            Assert.Equal("42501", denial.PostgresCode);
        }
    });
}
