using Microsoft.EntityFrameworkCore;
using Salon.Data;
using Salon.Sync;
using Salon.ViewModels;

namespace Salon.Tests;

public sealed partial class CheckoutSaveTests
{
    private static readonly DateOnly Due = new(2027, 1, 1);
    private static ExpenseViewModel Expenses(LocalDatabase db, Guid actor, bool write = true) =>
        new(db, actor, new FixedTimeProvider(Now), () => write);

    [Fact(DisplayName = "FIN-09: helper sees own cash payouts and cannot use other codes or methods")]
    public void FIN09_HelperPayouts()
    {
        using var db = Open("payout"); var f = SeedWithTill(db); using var c = Context(db);
        var id = Guid.NewGuid();
        c.Staff.Add(c.Staff.Single() with { Id = id, Role = "helper" });
        c.StaffBranches.Add(new(id, f.Branch)); c.SaveChanges();
        var vm = Expenses(db, id);
        Assert.True(Expenses(db, f.Actor).Save("5400", "Other payout", 5, "cash"));
        foreach (var code in new[] { "5200", "5400", "5500", "5600", "5700" })
            Assert.True(vm.Save(code, "Tea", 1.25m, "cash"), vm.Error);
        Assert.False(vm.Save("5100", "Rent", 1, "cash"));
        Assert.False(vm.Save("5400", "Tea", 1, "other"));
        Assert.False(vm.Save("5400", "Tea", 1, null, Due));
        Assert.False(vm.AddCategory("5650", "Uniforms"));
        Assert.Equal(5, vm.Rows.Count);
        Assert.All(vm.Rows, x => Assert.Equal((id, f.Branch, f.Device, "paid", "cash"),
            (x.CreatedBy, x.BranchId, x.DeviceId, x.PaymentStatus, x.PaidVia)));
        Assert.Equal(5, c.Outbox.Count(x => x.ActorStaffId == id));
        c.StaffBranches.ExecuteDelete();
        Assert.Empty(vm.Rows);
        Assert.False(vm.Save("5400", "Tea", 1, "cash"));
    }

    [Fact(DisplayName = "FIN-10: owner creates custom categories, manager posts paid or dated unpaid")]
    public void FIN10_Categories()
    {
        using var db = Open("category"); var f = SeedWithTill(db); using var c = Context(db);
        var vm = Expenses(db, f.Actor);
        foreach (var code in new[] { "5100", "5000", "5800", "5900", "4567", "5abc", "5", "56789", "5٠٠١" })
            Assert.False(vm.AddCategory(code, "Uniforms"));
        Assert.False(vm.AddCategory("5650", " "));
        Assert.True(vm.AddCategory("5650", "Uniforms"), vm.Error);
        Assert.False(vm.AddCategory("5650", "Duplicate"));
        var category = c.Outbox.Single();
        Assert.Equal(("ledger_accounts", "insert", f.Actor), (category.Table, category.Op, category.ActorStaffId));
        c.Staff.ExecuteUpdate(s => s.SetProperty(x => x.Role, "manager"));
        Assert.False(vm.AddCategory("5651", "Manager"));
        Assert.True(vm.Save("5650", "Uniforms", 15, null, Due), vm.Error);
        var unpaid = Assert.Single(vm.Rows);
        Assert.Equal(("unpaid", Due, null), (unpaid.PaymentStatus, unpaid.DueDate, unpaid.PaidVia));
        Assert.Equal(category.Id, c.Outbox.Single(x => x.RecordId == unpaid.Id).DependsOn);
        foreach (var code in new[] { "5100", "5200", "5300", "5310", "5400", "5500", "5600", "5700" })
        {
            if (code is "5300" or "5310")
            {
                Assert.False(vm.Save(code, "Paid", 10, "bank_transfer"));
                Assert.False(vm.Save(code, "Unpaid", 10, null, Due));
                c.Staff.ExecuteUpdate(s => s.SetProperty(x => x.Role, "owner"));
            }
            Assert.True(vm.Save(code, "Paid", 10, "bank_transfer"), vm.Error);
            c.Staff.ExecuteUpdate(s => s.SetProperty(x => x.Role, "manager"));
        }
        foreach (var code in new[] { "5000", "5800", "5900", "1000", "5651" })
            Assert.False(vm.Save(code, "Invalid", 10, "cash"));
        Assert.False(vm.Save("5400", "Tea", 10, null));
        Assert.False(vm.Save("5400", "Tea", 10, "cash", Due));
        Assert.False(vm.Save("5400", "Tea", 10, "credit"));
        Assert.False(vm.Save("5400", new string('x', 10000), 1, "cash"));
        foreach (var amount in new[] { -1, 0, 1.001m, 10000000000m })
            Assert.False(vm.Save("5400", "Tea", amount, "cash"));
        Assert.Equal(9, vm.Rows.Count);
    }

    [Fact(DisplayName = "FIN-09/FIN-10: write gate, departed staff and failed outbox insert leave no rows")]
    public void FIN10_ExpenseRollback()
    {
        using var db = Open("rollback"); var f = SeedWithTill(db); using var c = Context(db);
        void Refused(ExpenseViewModel vm)
        {
            Assert.False(vm.AddCategory("5650", "Uniforms"));
            Assert.False(vm.Save("5400", "Tea", 5, "cash"));
            Assert.Empty(vm.Rows); Assert.Empty(c.Outbox);
            Assert.Equal(0, c.Database.SqlQueryRaw<int>("select count(*) as Value from local_expense_categories").Single());
        }
        Refused(Expenses(db, f.Actor, false));
        c.Database.ExecuteSqlRaw("create trigger fail before insert on outbox begin select raise(abort,'private'); end;");
        Refused(Expenses(db, f.Actor));
        c.Database.ExecuteSqlRaw("drop trigger fail");
        c.Staff.ExecuteUpdate(s => s.SetProperty(x => x.LeftOn, Due));
        Refused(Expenses(db, f.Actor));
    }

    [Fact(DisplayName = "FIN-09/FIN-10: real helper cannot post rent, spoof another actor or add categories")]
    public async Task FIN09_ExpenseRls()
    {
        await WithTill(async (db, owner, device, _, _, clock) =>
        {
            var (helper, jwt) = await BranchActor(db, owner.Branch, "helper");
            using var http = new HttpClient(); var rest = new SalonRestClient(Rest, http);
            Task Push(string table, object row) => rest.PushInsertsAsync(table,
                [OutboxPayload.Serialize(row)], new ActorSession(helper, jwt), default);
            Expense Tea() => new(UuidV7.NewGuid(), owner.Branch, device, "5400", "Tea", 1, "paid", "cash",
                null, null, clock.Now, helper, default);
            await Push("expenses", Tea());
            foreach (var forged in new[] { Tea() with { PaidVia = "other" },
                Tea() with { PaymentStatus = "unpaid", PaidVia = null, DueDate = Due },
                Tea() with { AccountCode = "5100" }, Tea() with { CreatedBy = owner.Staff } })
                Assert.Equal("42501", (await Assert.ThrowsAsync<SalonRestException>(() => Push("expenses", forged))).PostgresCode);
            Assert.Equal("42501", (await Assert.ThrowsAsync<SalonRestException>(() => Push("ledger_accounts",
                new { Id = UuidV7.NewGuid(), Code = "5650", Name = "Test", Type = "expense", IsSystem = false }))).PostgresCode);
        });
    }
}
