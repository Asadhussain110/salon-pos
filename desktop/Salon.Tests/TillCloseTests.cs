using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Salon.Data;
using Salon.Sync;
using Salon.ViewModels;

namespace Salon.Tests;

public sealed partial class CheckoutSaveTests
{
    [Fact(DisplayName = "FIN-05/FIN-06/FIN-07: withdrawal before count, server close, variance, approval and replay")]
    public async Task FIN07_TillClose()
    {
        await WithTill(async (db, owner, device, vm, worker, clock) =>
        {
            using var c = Context(db);
            Assert.True(vm.Open(5000, Notes(5000)));
            var id = c.TillSessions.Single().Id;
            Assert.False(vm.Approve(id));
            Assert.False(await vm.PrepareCloseAsync(id, true));
            Assert.Equal(1, await worker.PushPendingAsync());
            clock.Now = Now.AddHours(1);
            Assert.False(await vm.PrepareCloseAsync(id, false));
            Assert.True(await vm.PrepareCloseAsync(id, true));
            Assert.True(vm.Withdraw(id, 1000));
            Assert.False(await vm.CloseAsync(id, 5000, Notes(5000)));
            Assert.False(await vm.PrepareCloseAsync(id, true));
            Assert.Equal(1, await worker.PushPendingAsync());
            Assert.False(await vm.PrepareCloseAsync(id, true)); // exclusive end
            clock.Now = clock.Now.AddMinutes(1);
            Assert.True(await vm.PrepareCloseAsync(id, true));
            Assert.False(await vm.CloseAsync(id, 3900, Notes(4000)));
            Assert.True(await vm.PrepareCloseAsync(id, true));
            Assert.True(await vm.CloseAsync(id, 3900, Notes(3900)), vm.Error);
            Assert.Equal(new TillResult(id, 3900, 4000, -100, true), vm.Result);
            var patch = c.Outbox.AsNoTracking().Single(x => x.Op == "update");
            var wire = OutboxUpdates.Sanitize(patch.Table, patch.Payload);
            Assert.DoesNotContain("local_", wire);
            Assert.Equal(39, JsonDocument.Parse(wire).RootElement.GetProperty("closing_denominations").GetProperty("100").GetInt32());
            Assert.True(await vm.LoadResultAsync(id, false));
            Assert.Equal(-100, vm.Result!.Variance);
            Assert.False(vm.Withdraw(id, 100));
            Assert.False(vm.TopUp(id, 100, Notes(100)));
            Assert.Equal(1, await worker.PushPendingAsync());
            Assert.True(await vm.LoadResultAsync(id, true), vm.Error);
            Assert.Equal(new TillResult(id, 3900, 4000, -100, false), vm.Result);
            Assert.Equal(3900, await OwnerScalarAsync<decimal>(
                "select debit from rpt_trial_balance(now(),@b) where code='1000'", ("b", owner.Branch)));
            Assert.Equal(100, await OwnerScalarAsync<decimal>(
                "select debit from rpt_trial_balance(now(),@b) where code='5800'", ("b", owner.Branch)));
            Assert.True(vm.Approve(id));
            Assert.Equal(1, await worker.PushPendingAsync());
            Assert.True(vm.Approve(id));
            Assert.Equal(2, c.Outbox.Count(x => x.Op == "update"));
            Assert.Equal(2, c.Database.ExecuteSqlRaw("update outbox set status='pending' where op='update'"));
            Assert.Equal(2, await worker.PushPendingAsync());
            Assert.Equal(owner.Staff, await ScalarAsync<Guid>("select approved_by from till_sessions where id=@id", ("id", id)));
            clock.Now = clock.Now.AddMinutes(1);
            Assert.True(vm.Open(3800, Notes(3800), "count difference"));
            Assert.Equal(1, await worker.PushPendingAsync());
            Assert.Equal(200, await OwnerScalarAsync<decimal>(
                "select debit from rpt_trial_balance(now(),@b) where code='5800'", ("b", owner.Branch)));
        });
    }

    [Fact(DisplayName = "FIN-07/K4: no second count, reopen or approval of open till")]
    public async Task FIN07_TillLocked()
    {
        await WithTill(async (db, owner, device, vm, worker, clock) =>
        {
            using var c = Context(db);
            Assert.True(vm.Open(5000, Notes(5000)));
            var id = c.TillSessions.AsNoTracking().Single().Id;
            Assert.Equal(1, await worker.PushPendingAsync());
            clock.Now = Now.AddHours(2);
            Assert.True(await vm.PrepareCloseAsync(id, true));
            Assert.True(await vm.CloseAsync(id, 5000, Notes(5000)));
            Assert.False(await vm.PrepareCloseAsync(id, true));
            Assert.False(await vm.CloseAsync(id, 4900, Notes(4900)));
            Assert.Equal(1, await worker.PushPendingAsync());
            Assert.False(await vm.PrepareCloseAsync(id, true));
            Assert.Contains("closed", vm.Error);
            void Queue(object change)
            {
                using var tx = LocalWriteSession.Begin(db, owner.Staff);
                tx.Enqueue("till_sessions", "update", id, change); tx.Commit();
            }
            // A legacy seven-digit time rounds to the stored whole second on PostgreSQL.
            Queue(new { ClosedAt = clock.Now.AddTicks(-1), ClosedBy = owner.Staff, ClosingCashCounted = 5000m,
                ClosingDenominations = new Dictionary<int, int> { [100] = 50 } });
            Assert.Equal(1, await worker.PushPendingAsync());
            Queue(new { ClosedAt = (DateTimeOffset?)null, ClosingCashCounted = (decimal?)null });
            Queue(new { ClosedAt = clock.Now, ClosedBy = owner.Staff, ClosingCashCounted = 4900m });
            Queue(new { ClosedAt = clock.Now, ClosedBy = owner.Staff, ClosingCashCounted = 5000m,
                ClosingDenominations = new Dictionary<int, int> { [5000] = 1 } });
            Assert.Equal(0, await worker.PushPendingAsync());
            var dead = c.Outbox.AsNoTracking().Where(x => x.Status == "dead").ToList();
            Assert.Equal(3, dead.Count);
            Assert.Contains(dead, x => x.ErrorMessage!.Contains("a closed till session cannot be changed"));
            Assert.True(await ScalarAsync<bool>("""
                select closed_at is not null and closing_cash_counted=5000 and closing_denominations->>'100'='50'
                from till_sessions where id=@id
                """, ("id", id)));
        });
    }

    [Fact(DisplayName = "FIN-07: reject a stale count, preserve approval order, clear results on role loss")]
    public async Task FIN07_TillStale()
    {
        await WithTill(async (db, owner, device, vm, worker, clock) =>
        {
            using var c = Context(db);
            Assert.True(vm.Open(5000, Notes(5000)));
            var id = c.TillSessions.AsNoTracking().Single().Id;
            Assert.Equal(1, await worker.PushPendingAsync());
            clock.Now = Now.AddHours(1).AddTicks(9);
            Assert.True(await vm.PrepareCloseAsync(id, true));
            Assert.Equal(5000, vm.ExpectedBeforeCount);
            Payout(db, owner, device, Now.AddMinutes(10));
            Assert.Equal(1, await worker.PushPendingAsync());
            Assert.False(await vm.CloseAsync(id, 5000, Notes(5000)));
            Assert.True(await vm.PrepareCloseAsync(id, true));
            Assert.Equal(4700, vm.ExpectedBeforeCount);
            Assert.True(await vm.CloseAsync(id, 4800, Notes(4800)));
            Assert.Equal(100, vm.Result!.Variance);
            Assert.True(vm.Approve(id));
            var changes = c.Outbox.AsNoTracking().Where(x => x.Op == "update").OrderBy(x => x.Seq).ToArray();
            Assert.Equal(changes[0].Id, changes[1].DependsOn);
            Assert.Equal(2, await worker.PushPendingAsync());
            c.Database.ExecuteSqlRaw("update outbox set status='pending' where op='update'");
            Assert.Equal(2, await worker.PushPendingAsync());
            Assert.True(await vm.LoadResultAsync(id, true));
            Assert.Equal(100, vm.Result!.Variance);
            c.Staff.ExecuteUpdate(s => s.SetProperty(x => x.Role, "helper"));
            Assert.False(await vm.RefreshAsync(false));
            Assert.Null(vm.Result);
        });
    }

    [Fact(DisplayName = "FIN-07: manager on secondary PC may approve only, changed approval conflicts")]
    public async Task FIN07_TillOtherPC()
    {
        await WithTill(async (db, owner, device, vm, worker, clock) =>
        {
            using var c = Context(db);
            Assert.True(vm.Open(1000, Notes(1000)));
            var id = c.TillSessions.AsNoTracking().Single().Id;
            Assert.Equal(1, await worker.PushPendingAsync());
            clock.Now = Now.AddHours(1);
            Assert.True(await vm.PrepareCloseAsync(id, true));
            c.Devices.ExecuteUpdate(s => s.SetProperty(x => x.IsMainTillPc, false));
            Assert.False(await vm.CloseAsync(id, 1000, Notes(1000)));
            c.Devices.ExecuteUpdate(s => s.SetProperty(x => x.IsMainTillPc, true));
            Assert.True(await vm.PrepareCloseAsync(id, true));
            Assert.True(await vm.CloseAsync(id, 1000, Notes(1000)));
            Assert.Equal(1, await worker.PushPendingAsync());
            using var other = Open("secondary");
            SeedHarnessLocal(other, owner, Guid.NewGuid(), "D2", Guid.NewGuid(), "03001234567", Guid.NewGuid(), "Package");
            using var local = Context(other);
            local.Devices.Add(c.Devices.AsNoTracking().Single());
            local.TillSessions.Add(c.TillSessions.AsNoTracking().Single());
            local.SaveChanges();
            var manager = await ScalarAsync<Guid>("select id from staff where role='manager' and is_active order by id limit 1");
            await ExecuteAsync("insert into staff_branches(staff_id,branch_id) values (@m,@b)", ("m", manager), ("b", owner.Branch));
            var jwt = await ScalarAsync<string>(
                "select test_jwt(auth_user_id,'authenticated',null)::text from staff where id=@m", ("m", manager));
            local.Staff.Add(new Staff(manager, null, "Manager", "helper", null, null, new(2026, 1, 1), null, true, Now, Now));
            local.StaffBranches.Add(new(manager, owner.Branch)); local.SaveChanges();
            var second = Till(other, manager, clock);
            Assert.False(second.Approve(id)); Assert.False(await second.LoadResultAsync(id, false));
            local.Staff.Where(x => x.Id == manager).ExecuteUpdate(s => s.SetProperty(x => x.Role, "manager"));
            Assert.True(second.Approve(id));
            using var http = new HttpClient();
            var sync = new OutboxPushWorker(other, new FakeActorSessions().Add(manager, jwt),
                new SalonRestClient(Rest, http));
            Assert.Equal(1, await sync.PushPendingAsync());
            clock.Now = clock.Now.AddMinutes(1);
            Assert.True(vm.Approve(id)); // stale PC races the first approval
            Assert.Equal(0, await worker.PushPendingAsync());
            Assert.Equal("dead", c.Outbox.Single(x => x.Status == "dead").Status);
            Assert.True(await ScalarAsync<bool>("select approved_by=@m and approved_at=@at from till_sessions where id=@id",
                ("m", manager), ("at", Now.AddHours(1)), ("id", id)));
        });
    }
}
