using Microsoft.EntityFrameworkCore;
using Salon.Data;
using Salon.Sync;
using Salon.ViewModels;

namespace Salon.Tests;

public sealed partial class CheckoutSaveTests
{
    private static async Task<(Guid Staff, string Jwt)> BranchActor(LocalDatabase db, Guid branch, string role)
    {
        var id = await ScalarAsync<Guid>("select id from staff where role=@r and is_active and left_on is null and auth_user_id is not null order by id limit 1", ("r", role));
        await ExecuteAsync("insert into staff_branches(staff_id,branch_id) values (@m,@b)", ("m", id), ("b", branch));
        using var c = Context(db);
        c.Staff.Add(new(id, null, role, role, null, null, new(2026, 1, 1), null, true, Now, Now));
        c.StaffBranches.Add(new(id, branch)); c.SaveChanges();
        return (id, await ScalarAsync<string>("select test_jwt(auth_user_id,'authenticated',null)::text from staff where id=@m", ("m", id)));
    }

    [Theory(DisplayName = "FIN-08/FIN-07: two PCs, audited manager close and durable late owner result")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FIN08_TillLateRecords(bool late)
    {
        await WithTill(async (db, owner, device, vm, worker, clock) =>
        {
            var pc2 = Guid.NewGuid();
            var prefix = "S" + pc2.ToString("N")[..5].ToUpperInvariant();
            await ExecuteAsync("insert into devices(id,branch_id,name,bill_prefix) values (@d,@b,'Private name',@p)",
                ("d", pc2), ("b", owner.Branch), ("p", prefix));
            using var other = Open("pc2");
            SeedHarnessLocal(other, owner, pc2, prefix, Guid.NewGuid(), "03001234567", Guid.NewGuid(), "Package");
            using var http = new HttpClient();
            var rest = new SalonRestClient(Rest, http);
            var (actor, jwt) = await BranchActor(db, owner.Branch, "manager");
            var sessions = new FakeActorSessions().Add(owner.Staff, owner.Token).Add(actor, jwt).UseSyncDown(owner.Staff);
            var manager = Till(db, actor, clock, rest, jwt);
            var second = new OutboxPushWorker(other, sessions, rest);
            var main = new OutboxPushWorker(db, sessions, rest);
            using var c = Context(db);
            Assert.True(manager.Open(5000, Notes(5000)));
            Assert.Equal(1, await main.PushPendingAsync());
            var id = c.TillSessions.AsNoTracking().Single().Id;
            // Exactly at open, or one PostgreSQL microsecond before the exclusive close.
            var actual = late ? Now.AddHours(1).AddTicks(-10) : Now;
            var raw = new FixedTimeProvider(actual.AddHours(late ? 2 : -2));
            var drift = ClockDrift.FromServerTime(actual, raw.Now, raw.Now);
            var sale = new CheckoutSaveService(other, new TransactionClock(raw, () => drift)).Save(Pay(other, Make(owner),
                new PaymentLine("cash", owner.ServicePrice)), owner.Staff);
            Assert.StartsWith(prefix, sale.BillNo);
            if (!late) Assert.Equal(3, await second.PushPendingAsync());
            await rest.ReportDeviceSyncStatusAsync(DeviceSyncStatus.Build(other, pc2, null, "test", null, null),
                new(owner.Staff, owner.Token), default);
            clock.Now = Now.AddHours(1);
            Assert.True(await manager.RefreshAsync(false));
            Assert.Empty(manager.Pcs);
            Assert.Equal("unknown, this PC is offline", manager.SyncWarning);
            Assert.True(await manager.PrepareCloseAsync(id, true), manager.Error);
            Assert.Equal(2, manager.Pcs.Count);
            Assert.Equal(late ? 3 : 0, manager.Pcs.Single(x => x.Prefix == prefix).Pending);
            Assert.Null(manager.Pcs.Single(x => x.Prefix != prefix).Pending);
            if (!late)
            {
                c.Staff.Where(x => x.Id == actor).ExecuteUpdate(s => s.SetProperty(x => x.Role, "helper"));
                Assert.Empty(manager.Pcs);
                Assert.Null(manager.ExpectedBeforeCount);
                Assert.Null(manager.SyncWarning);
                c.Staff.Where(x => x.Id == actor).ExecuteUpdate(s => s.SetProperty(x => x.Role, "manager"));
                Assert.True(await manager.PrepareCloseAsync(id, true));
                await rest.ReportDeviceSyncStatusAsync(DeviceSyncStatus.Build(db, device, null, "test", null, null),
                    new(actor, jwt), default);
                Assert.False(await manager.CloseAsync(id, 5000, Notes(5000)));
                Assert.Contains("sync counts changed", manager.Error);
                Assert.True(await manager.PrepareCloseAsync(id, true));
                Assert.Equal("", manager.SyncWarning);
            }
            Assert.True(await manager.CloseAsync(id, 5000, Notes(5000)), manager.Error);
            Assert.Equal(1, await main.PushPendingAsync());
            if (late)
            {
                var note = await ScalarAsync<string>("select coalesce(new_data->>'note','') from audit_log where action='UPDATE' and record_id=@id::text and actor_staff_id=@a", ("id", id), ("a", actor));
                Assert.Contains(prefix + ": 3", note);
                Assert.DoesNotContain("Private name", note);
                Assert.True(await vm.LoadResultAsync(id, true));
                Assert.Equal(0, vm.Result!.Variance);
                Assert.Equal(3, await second.PushPendingAsync());
            }
            Assert.True(await ScalarAsync<bool>("select bool_and(till_session_id=@s) from journal_entries where bill_id=@b", ("s", id), ("b", sale.BillId)));
            Assert.True(await ScalarAsync<bool>("select bool_and(occurred_at=@at) from journal_entries where bill_id=@b",
                ("at", actual), ("b", sale.BillId)));
            Assert.False(await ScalarAsync<bool>("select session_for(@b,@at) is not null", ("b", owner.Branch), ("at", clock.Now)));
            var boundary = new CheckoutSaveService(other, clock).Save(Pay(other, Make(owner),
                new PaymentLine("cash", owner.ServicePrice)), owner.Staff);
            Assert.Equal(3, await second.PushPendingAsync());
            Assert.True(await ScalarAsync<bool>("select bool_and(till_session_id is null) from journal_entries where bill_id=@b",
                ("b", boundary.BillId)));
            var pull = new PullWorker(db, sessions, rest);
            await pull.PullAsync();
            Assert.Null(pull.FailureKind);
            if (late) Assert.Equal(-owner.ServicePrice, vm.Result!.Variance);
            var closed = c.TillSessions.AsNoTracking().Single(x => x.Id == id);
            Assert.Equal(5000, closed.ClosingCashCounted);
            Assert.Equal(actor, closed.ClosedBy);
            Assert.Null(closed.ApprovedAt);
            Assert.Equal(Now.AddHours(1), closed.ClosedAt);
            Assert.True(await vm.LoadResultAsync(id, true));
            Assert.Equal(5000 + owner.ServicePrice, vm.Result!.Expected);
            Assert.Equal(-owner.ServicePrice, vm.Result.Variance);
            Assert.Equal(late, vm.Result.Late);
            await pull.PullAsync();
            Assert.Null(pull.FailureKind);
            Assert.Equal(closed, c.TillSessions.AsNoTracking().Single(x => x.Id == id));
            Assert.True(await manager.LoadResultAsync(id, true));
            Assert.Empty(manager.OwnerAlerts);
            var history = new TillScreenViewModel(manager, () => true, () => Task.CompletedTask);
            await history.ReloadAsync(false);
            Assert.Equal(late, Assert.Single(history.History).Late);
            Assert.Equal(late ? new[] { id } : [], vm.OwnerAlerts);
            Assert.Equal(2, c.Outbox.Count());
            if (!late) return;
            c.Dispose(); db.Dispose();
            using var reopened = _host.Reopen("till");
            var resumed = Till(reopened, owner.Staff, clock);
            Assert.Equal(id, Assert.Single(resumed.OwnerAlerts));
            Assert.True(await resumed.LoadResultAsync(id, false));
            Assert.Equal(-owner.ServicePrice, resumed.Result!.Variance);
            Assert.False(resumed.Result.IsSnapshot);
            var screen = new TillScreenViewModel(resumed, () => true, () => Task.CompletedTask);
            await screen.ReloadAsync(false);
            Assert.Equal(1, screen.AlertCount);
            Assert.Contains("Late records", Assert.Single(screen.History).Label);
            Assert.Contains("Variance  Rs -" + Salon.Core.MoneyFormatter.Format(owner.ServicePrice), screen.ResultText);
            Payout(other, owner, pc2, Now.AddMinutes(2));
            Assert.Equal(1, await second.PushPendingAsync());
            var again = new PullWorker(reopened, sessions, rest);
            await again.PullAsync(); Assert.Null(again.FailureKind);
            Assert.Equal(id, Assert.Single(resumed.OwnerAlerts));
            Assert.Equal(300 - owner.ServicePrice, resumed.Result!.Variance);
        });
    }

    [Theory(DisplayName = "FIN-07/FIN-08: refuse helper, inactive and departed actors across the till")]
    [InlineData("helper", true, false)]
    [InlineData("manager", false, false)]
    [InlineData("owner", true, true)]
    public async Task FIN07_TillRoles(string role, bool active, bool departed)
    {
        using var db = Open("roles"); var f = Seed(db);
        using var c = Context(db);
        var vm = Till(db, f.Actor, new(Now));
        Assert.True(vm.Open(1000, Notes(1000)));
        var id = c.TillSessions.Single().Id;
        c.Devices.ExecuteUpdate(s => s.SetProperty(x => x.IsMainTillPc, false));
        Assert.True(await vm.RefreshAsync(false));
        Assert.True(vm.TopUp(id, 100, Notes(100)));
        c.Devices.ExecuteUpdate(s => s.SetProperty(x => x.IsMainTillPc, true));
        Assert.True(await vm.RefreshAsync(false));
        c.Staff.ExecuteUpdate(s => s.SetProperty(x => x.Role, role).SetProperty(x => x.IsActive, active)
            .SetProperty(x => x.LeftOn, departed ? new DateOnly(2026, 1, 2) : null));
        Assert.Null(vm.State);
        Assert.False(await vm.RefreshAsync(false));
        Assert.False(vm.Open(1000, Notes(1000)));
        Assert.False(vm.Withdraw(id, 100)); Assert.False(vm.TopUp(id, 100, Notes(100)));
        Assert.False(await vm.PrepareCloseAsync(id, true));
        Assert.False(await vm.CloseAsync(id, 1000, Notes(1000)));
        Assert.False(vm.Approve(id)); Assert.False(await vm.LoadResultAsync(id, false));
        Assert.Null(vm.State); Assert.Null(vm.Result); Assert.Null(vm.ExpectedBeforeCount);
        Assert.Empty(vm.OwnerAlerts); Assert.Empty(vm.Pcs); Assert.Equal(2, c.Outbox.Count());
    }
}
