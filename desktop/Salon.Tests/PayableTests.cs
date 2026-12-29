using Microsoft.EntityFrameworkCore;
using Salon.Data;
using Salon.Sync;

namespace Salon.Tests;

public sealed partial class CheckoutSaveTests
{
    [Fact(DisplayName = "FIN-11 K5: all five methods, exact balance, two quick submits and append-only history")]
    public async Task FIN11_PayableRace()
    {
        using var db = Open("parts"); var f = SeedWithTill(db); using var c = Context(db);
        c.Staff.ExecuteUpdate(s => s.SetProperty(x => x.Role, "manager"));
        var vm = Expenses(db, f.Actor);
        Assert.True(vm.Save("5200", "Power", 50.01m, null, Due));
        var bill = Assert.Single(vm.Rows);
        foreach (var method in new[] { "bank_transfer", "other", "easypaisa", "jazzcash" })
            Assert.True(vm.Pay(bill.Id, 10, method), vm.Error);
        Assert.Equal(10.01m, Assert.Single(vm.Payables).Remaining);
        Assert.False(vm.Pay(bill.Id, 10.02m, "cash"));
        Assert.False(vm.Pay(bill.Id, 1, "credit"));
        Assert.False(vm.Pay(bill.Id, 0, "cash"));
        Assert.False(vm.Pay(bill.Id, 1.001m, "cash"));
        Assert.False(Expenses(db, f.Actor, false).Pay(bill.Id, 1, "cash"));
        using var go = new ManualResetEventSlim();
        Task<bool> Submit() => Task.Run(() => { go.Wait(); return Expenses(db, f.Actor).Pay(bill.Id, 10.01m, "cash"); });
        var first = Submit(); var second = Submit(); go.Set();
        Assert.Single(await Task.WhenAll(first, second), ok => ok);
        Assert.Empty(vm.Payables);
        Assert.False(vm.Pay(bill.Id, 0.01m, "cash"));
        Assert.Equal(bill, Assert.Single(vm.Rows));
        var parent = c.Outbox.Single(x => x.RecordId == bill.Id);
        Assert.Equal(5, c.PayablePayments.Count());
        Assert.All(c.PayablePayments, p =>
        {
            Assert.Equal((bill.Id, f.Branch, f.Device, f.Actor), (p.ExpenseId, p.BranchId, p.DeviceId, p.CreatedBy));
            Assert.Null(p.PurchaseId);
            Assert.Equal(parent.Id, c.Outbox.Single(x => x.RecordId == p.Id).DependsOn);
        });
    }

    [Fact(DisplayName = "FIN-11: helper, wrong branch, paid parent and outbox fault cannot settle a debt")]
    public void FIN11_PayableAccess()
    {
        using var db = Open("access"); var f = SeedWithTill(db); using var c = Context(db);
        var vm = Expenses(db, f.Actor);
        Assert.True(vm.Save("5100", "Paid", 100, "cash"));
        Assert.False(vm.Pay(vm.Rows.Single().Id, 10, "cash"));
        Assert.True(vm.Save("5100", "Unpaid", 100, null, Due));
        var bill = Assert.Single(vm.Payables).Bill;
        var other = Guid.NewGuid();
        c.Branches.Add(c.Branches.Single() with { Id = other, Name = "Other" });
        var foreign = bill with { BranchId = other, Id = Guid.NewGuid() };
        c.Expenses.Add(foreign); c.SaveChanges();
        Assert.False(vm.Pay(foreign.Id, 1, "cash"));
        c.Database.ExecuteSqlRaw("create trigger fail before insert on outbox begin select raise(abort,'private'); end;");
        Assert.False(vm.Pay(bill.Id, 10, "cash"));
        c.Database.ExecuteSqlRaw("drop trigger fail");
        Assert.Equal(100, Assert.Single(vm.Payables).Remaining);
        c.Staff.ExecuteUpdate(s => s.SetProperty(x => x.Role, "helper"));
        Assert.Empty(vm.Payables); Assert.Empty(vm.Rows);
        Assert.False(vm.Pay(bill.Id, 10, "cash"));
        Assert.Empty(c.PayablePayments);
    }

    [Fact(DisplayName = "FIN-09/FIN-10/FIN-11/FIN-19: real categories, expense ledger, helper refusal, cash parity and replay")]
    public async Task FIN11_PayableHarness()
    {
        Guid? category = null;
        try
        {
            await WithTill(async (db, owner, device, till, _, clock) =>
            {
                var (helper, token) = await BranchActor(db, owner.Branch, "helper");
                var (manager, jwt) = await BranchActor(db, owner.Branch, "manager");
                var sessions = new FakeActorSessions().Add(owner.Staff, owner.Token).Add(helper, token).Add(manager, jwt);
                var rest = new SalonRestClient(Rest);
                var worker = new OutboxPushWorker(db, sessions, rest);
                var vm = Expenses(db, manager);
                Assert.True(till.Open(5000, Notes(5000)));
                Assert.True(Expenses(db, helper).Save("5400", "Tea", 20, "cash"));
                var code = await ScalarAsync<string>("select n::text from generate_series(5650,5699) n except select code from ledger_accounts limit 1");
                Assert.True(Expenses(db, owner.Staff).AddCategory(code, "Uniforms"));
                category = Assert.Single(vm.CustomCategories).Id;
                Assert.Empty(Expenses(db, helper).CustomCategories);
                Assert.True(vm.Save(code, "Uniforms", 150, "bank_transfer"));
                Assert.True(vm.Save("5200", "Power", 100, null, Due));
                var id = Assert.Single(vm.Payables).Bill.Id;
                Assert.True(vm.Pay(id, 40, "cash"));
                Assert.True(vm.Pay(id, 25, "jazzcash"));
                Assert.True(await till.RefreshAsync(false));
                Assert.Equal(4940, till.State!.Expected);
                using var c = Context(db);
                for (var pass = 0; pass < 2; pass++)
                {
                    if (pass == 1) Assert.Equal(7, c.Database.ExecuteSqlRaw("update outbox set status='pending'"));
                    Assert.Equal(7, await worker.PushPendingAsync());
                    Assert.True(await till.RefreshAsync(true), till.Error);
                    Assert.False(till.State!.Offline);
                    Assert.Equal(4940, till.State.Expected);
                    const string trial = " from rpt_trial_balance(now(),@b)";
                    Task<decimal> Trial(string query) => OwnerScalarAsync<decimal>(query, ("b", owner.Branch));
                    Assert.Equal(0, await Trial("select sum(debit-credit)" + trial));
                    Assert.Equal(35, await Trial("select credit-debit" + trial + " where code='2100'"));
                    Assert.Equal(150, await OwnerScalarAsync<decimal>("select debit" + trial + " where code=@code",
                        ("b", owner.Branch), ("code", code)));
                    Assert.Equal(5, await ScalarAsync<long>("select count(*) from journal_entries where branch_id=@b and source_type in ('expense','payable_payment')", ("b", owner.Branch)));
                }
                var own = Assert.Single(Expenses(db, helper).Rows);
                var session = new ActorSession(helper, token);
                Assert.Contains(own.Id.ToString(), await rest.FetchRowAsync("expenses", own.Id, session, default));
                var hidden = await Assert.ThrowsAsync<HttpRequestException>(() => rest.FetchRowAsync("expenses", id, session, default));
                Assert.Contains("did not return exactly one row", hidden.Message);
                var payment = new PayablePayment(UuidV7.NewGuid(), id, null, owner.Branch, device, 1,
                    "cash", null, null, clock.Now, helper, default);
                Assert.Equal("42501", (await Assert.ThrowsAsync<SalonRestException>(() => rest.PushInsertsAsync(
                    "payable_payments", [OutboxPayload.Serialize(payment)], new(helper, token), default))).PostgresCode);
            });
        }
        finally
        {
            if (category.HasValue) await ExecuteAsync("delete from ledger_accounts where id=@id", ("id", category.Value));
        }
    }
}
