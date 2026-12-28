using Microsoft.EntityFrameworkCore;
using Salon.Core;
using Salon.Data;
using Salon.Sync;
using Salon.ViewModels;

namespace Salon.Tests;

public sealed partial class CheckoutSaveTests
{
    private static int[] Notes(int amount) => Denominations.FromCounts([(100m, amount / 100)]);
    private static TillViewModel Till(LocalDatabase db, Guid actor, FixedTimeProvider clock,
        SalonRestClient? server = null, string token = "offline", Func<bool>? writable = null) =>
        new(db, actor, clock, writable ?? (() => true), new FakeActorSessions().Add(actor, token),
            server ?? new SalonRestClient(Rest));

    [Theory(DisplayName = "FIN-01: only active managers and owners open on the main PC")]
    [InlineData("owner", false, false)]
    [InlineData("manager", true, true)]
    [InlineData("helper", true, false)]
    public async Task FIN01_TillPermissions(string role, bool main, bool allowed)
    {
        using var db = Open("role"); var f = Seed(db);
        using var c = Context(db);
        c.Staff.ExecuteUpdate(s => s.SetProperty(x => x.Role, role));
        c.Devices.ExecuteUpdate(s => s.SetProperty(x => x.IsMainTillPc, main));
        var vm = Till(db, f.Actor, new(Now));
        Assert.Equal(allowed, vm.Open(5000, Notes(5000)));
        Assert.Equal(allowed, c.Outbox.Any());
        Assert.Equal(role != "helper", await vm.RefreshAsync(false));
        if (role == "helper") Assert.Null(vm.State);
    }

    [Fact(DisplayName = "FIN-01/FIN-02/FIN-03/FIN-04/FIN-06: counted opening, reason, separate entries and stale clock")]
    public async Task FIN02_TillOpening()
    {
        using var db = Open("count"); var f = Seed(db);
        var clock = new FixedTimeProvider(Now); var vm = Till(db, f.Actor, clock);
        using var c = Context(db);
        c.TillSessions.Add(new(Guid.NewGuid(), f.Branch, f.Device, Now.AddHours(-2), f.Actor,
            0, null, Now.AddHours(-1), f.Actor, 4900, null, null, null, null, Now, Now, Now));
        c.SaveChanges();
        Assert.True(await vm.RefreshAsync(false));
        Assert.True(vm.IsEmpty); Assert.Equal(4900, vm.State!.Prefill);
        Assert.False(vm.Open(5000, Notes(5000), "  "));
        Assert.False(vm.Open(5000, Notes(4900), "extra"));
        Assert.True(vm.Open(5000, Notes(5000), "extra"));
        Assert.False(vm.Open(5000, Notes(5000)));
        var id = c.TillSessions.Single(x => x.ClosedAt == null).Id;
        Assert.False(vm.TopUp(id, 2000, Notes(1000)));
        Assert.False(vm.Withdraw(id, -1)); Assert.False(vm.Withdraw(id, 1.001m));
        clock.Now = Now.AddSeconds(-1);
        Assert.False(vm.TopUp(id, 2000, Notes(2000)));
        clock.Now = Now.AddHours(24);
        Assert.True(vm.TopUp(id, 2000, Notes(2000)));
        Assert.True(vm.Withdraw(id, 1000));
        Assert.True(await vm.RefreshAsync(false));
        Assert.False(vm.State!.Overdue);
        clock.Now = clock.Now.AddSeconds(1);
        Assert.True(await vm.RefreshAsync(false));
        Assert.True(vm.State!.Overdue); Assert.Equal("ESTIMATE", vm.CashLabel);
        Assert.Equal(6000m, vm.State.Expected);
        using var check = Context(db);
        var opened = check.TillSessions.Single(x => x.Id == id);
        Assert.Equal((5000m, "extra", Now), (opened.OpeningCash, opened.Note, opened.OpenedAt));
        var rows = check.Outbox.OrderBy(x => x.Seq).ToArray();
        Assert.Equal(3, rows.Length);
        Assert.All(rows.Skip(1), x => Assert.Equal(rows[0].Id, x.DependsOn));
        Assert.All(rows, x => Assert.Equal(f.Actor, x.ActorStaffId));
        Assert.All(check.TillEntries, e => Assert.Equal((f.Device, f.Actor), (e.DeviceId, e.CreatedBy)));
    }

    [Fact(DisplayName = "FIN-01/SYN-01: licence and outbox failure leave no session or sensitive error")]
    public void FIN01_TillRollback()
    {
        using var db = Open("rollback"); var f = Seed(db);
        var clock = new FixedTimeProvider(Now);
        Assert.False(Till(db, f.Actor, clock, writable: () => false).Open(0, Notes(0)));
        using var c = Context(db);
        c.Database.ExecuteSqlRaw("create trigger fail before insert on outbox begin select raise(abort,'private'); end;");
        var vm = Till(db, f.Actor, clock);
        Assert.False(vm.Open(0, Notes(0)));
        Assert.Equal("Till operation failed. Check sync and try again.", vm.Error);
        Assert.Empty(c.TillSessions); Assert.Empty(c.Outbox);
    }

    [Fact(DisplayName = "FIN-02/FIN-03/FIN-04/FIN-05/FIN-19: real sale, payout, ledger parity and replay")]
    public async Task FIN05_TillHarness()
    {
        await WithTill(async (db, owner, device, vm, worker, clock) =>
        {
            Assert.True(vm.Open(5000, Notes(5000)));
            using var c = Context(db);
            var id = c.TillSessions.Single().Id;
            Assert.True(vm.TopUp(id, 2000, Notes(2000)));
            var pay = Pay(db, Make(owner), new PaymentLine("cash", owner.ServicePrice - 50), new PaymentLine("easypaisa", 50));
            new CheckoutSaveService(db, clock).Save(pay, owner.Staff);
            Payout(db, owner, device, clock.Now);
            Assert.True(vm.Withdraw(id, 1000));
            Assert.True(await vm.RefreshAsync(false));
            Assert.Equal(50, vm.State!.NonCash["easypaisa"]);
            var estimate = vm.State.Expected;
            Assert.Equal(5650 + owner.ServicePrice, estimate);
            Assert.Equal(8, await worker.PushPendingAsync());
            Assert.True(await vm.RefreshAsync(true), vm.Error);
            Assert.False(vm.State!.Offline);
            Assert.Equal(estimate, vm.State.Expected);
            Assert.Equal(7000, await OwnerScalarAsync<decimal>(
                "select credit from rpt_trial_balance(now(),@b) where code='3000'", ("b", owner.Branch)));
            Assert.Equal(0, await OwnerScalarAsync<decimal>(
                "select sum(debit-credit) from rpt_trial_balance(now(),@b)", ("b", owner.Branch)));
            Assert.True(await ScalarAsync<bool>("""
                select opening_denominations->>'100'='50' and opening_cash=5000 and exists
                (select from till_entries where branch_id=@b and denominations->>'100'='20')
                from till_sessions where id=@id
                """, ("id", id), ("b", owner.Branch)));
            const string journals = "select count(*) from journal_entries where till_session_id=@id";
            var count = await ScalarAsync<long>(journals, ("id", id));
            Assert.Equal(8, c.Database.ExecuteSqlRaw("update outbox set status='pending'"));
            Assert.Equal(8, await worker.PushPendingAsync());
            Assert.Equal(count, await ScalarAsync<long>(journals, ("id", id)));
            Assert.True(await vm.RefreshAsync(true)); Assert.Equal(estimate, vm.State!.Expected);
        });
    }

    [Fact(DisplayName = "FIN-01/D4: the next open waits for the prior close")]
    public void FIN01_TillCloseDependency()
    {
        using var db = Open("prior"); var f = Seed(db);
        using var c = Context(db);
        var id = UuidV7.NewGuid();
        c.TillSessions.Add(new(id, f.Branch, f.Device, Now.AddHours(-2), f.Actor,
            0, null, Now.AddHours(-1), f.Actor, 0, null, null, null, null, Now, Now, Now));
        var parent = OutboxMessage.Create("till_sessions", "update", id,
            OutboxPayload.Serialize(new { ClosedAt = Now.AddHours(-1), ClosingCashCounted = 0m }), f.Actor);
        c.Outbox.Add(parent); c.SaveChanges();
        var vm = Till(db, f.Actor, new(Now));
        Assert.True(vm.Open(0, Notes(0)));
        Assert.Equal(parent.Id, c.Outbox.Single(x => x.Op == "insert").DependsOn);
    }

    [Fact(DisplayName = "FIN-05: slow RPC exposes loading and subsequent refresh rechecks branch access")]
    public async Task FIN05_TillRefresh()
    {
        using var db = Open("loading"); var f = Seed(db);
        var delay = new DelayedSync(false);
        using var http = new HttpClient(delay);
        var vm = Till(db, f.Actor, new(Now), new SalonRestClient(Rest, http));
        Assert.True(vm.Open(0, Notes(0)));
        using var timeout = new CancellationTokenSource();
        var load = vm.RefreshAsync(true, timeout.Token);
        await delay.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(vm.IsLoading); Assert.Null(vm.State);
        timeout.Cancel();
        Assert.False(await load); Assert.False(vm.IsLoading);
        Assert.NotNull(vm.Error); Assert.Null(vm.State);
        Assert.True(await vm.RefreshAsync(false));
        using var c = Context(db);
        c.Staff.ExecuteUpdate(s => s.SetProperty(x => x.Role, "manager"));
        Assert.True(await vm.RefreshAsync(false));
        c.StaffBranches.ExecuteDelete();
        Assert.False(await vm.RefreshAsync(false)); Assert.Null(vm.State);
    }

    private static void Payout(LocalDatabase db, HarnessOwner owner, Guid device, DateTimeOffset at)
    {
        using var tx = LocalWriteSession.Begin(db, owner.Staff);
        var id = UuidV7.NewGuid();
        tx.Add(new Expense(id, owner.Branch, device, "5400", "Tea", 300, "paid", "cash",
            null, null, at, owner.Staff, default), "expenses", "insert", id);
        tx.Commit();
    }

    private async Task WithTill(Func<LocalDatabase, HarnessOwner, Guid, TillViewModel, OutboxPushWorker,
        FixedTimeProvider, Task> test)
    {
        var owner = await HarnessOwnerAsync() with { Branch = Guid.NewGuid() };
        var device = UuidV7.NewGuid(); var prefix = "T" + device.ToString("N")[^5..].ToUpperInvariant();
        var clock = new FixedTimeProvider(Now);
        await ExecuteAsync("""
            insert into branches(id,name) values (@b,@p);
            insert into devices(id,branch_id,name,bill_prefix,is_main_till_pc) values (@d,@b,'Till',@p,true);
            """, ("b", owner.Branch), ("p", prefix), ("d", device));
        try
        {
            using var db = Open("till");
            SeedHarnessLocal(db, owner, device, prefix, Guid.NewGuid(), "03001234567", Guid.NewGuid(), "Package");
            using var c = Context(db);
            c.Devices.ExecuteUpdate(s => s.SetProperty(x => x.IsMainTillPc, true));
            using var http = new HttpClient(); var rest = new SalonRestClient(Rest, http);
            var worker = new OutboxPushWorker(db, new FakeActorSessions().Add(owner.Staff, owner.Token), rest);
            await test(db, owner, device, Till(db, owner.Staff, clock, rest, owner.Token), worker, clock);
        }
        finally
        {
            await ExecuteAsync("""
                delete from journal_entries where branch_id=@b;
                delete from salary_payments where branch_id=@b;
                delete from staff_advances where branch_id=@b;
                delete from receivable_writeoffs where branch_id=@b;
                delete from receivable_payments where branch_id=@b;
                delete from bill_payments where branch_id=@b;
                delete from bill_items where branch_id=@b;
                delete from bills where branch_id=@b;
                delete from payable_payments where branch_id=@b;
                delete from stock_movements where branch_id=@b;
                delete from purchase_items where branch_id=@b;
                delete from purchases where branch_id=@b;
                delete from expenses where branch_id=@b;
                delete from till_entries where branch_id=@b;
                delete from till_sessions where branch_id=@b;
                delete from customers where id=@b;
                delete from packages where id=@b;
                delete from products where id=@b;
                delete from devices where branch_id=@b;
                delete from branches where id=@b;
                delete from audit_log where new_data->>'product_id'=@b::text or record_id=@b::text or new_data->>'branch_id'=@b::text or old_data->>'branch_id'=@b::text;
                """, ("b", owner.Branch));
        }
    }
}
