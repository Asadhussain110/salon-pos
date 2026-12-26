using Microsoft.EntityFrameworkCore;
using Salon.Data;
using Salon.Sync;
using Salon.ViewModels;

namespace Salon.Tests;

public sealed partial class CheckoutSaveTests
{
    [Fact]
    public async Task FIN07_TillDemotion()
    {
        var actor = Guid.NewGuid();
        try
        {
            await WithTill(async (db, owner, device, vm, worker, clock) =>
            {
                await ExecuteAsync("""
                    insert into auth.users(id) values (@a);
                    insert into staff(id,auth_user_id,role,full_name) values (@a,@a,'manager','Temporary');
                    insert into staff_branches(staff_id,branch_id) values (@a,@b)
                    """, ("a", actor), ("b", owner.Branch));
                var jwt = await ScalarAsync<string>("select test_jwt(@a,'authenticated',null)::text", ("a", actor));
                using var c = Context(db);
                c.Staff.Add(new(actor, null, "Temporary", "manager", null, null, new(2026, 1, 1), null, true, Now, Now));
                c.StaffBranches.Add(new(actor, owner.Branch)); c.SaveChanges();
                var manager = Till(db, actor, clock);
                Assert.True(manager.Open(5000, Notes(5000)));
                var sessions = new FakeActorSessions().Add(actor, jwt);
                var push = new OutboxPushWorker(db, sessions, new SalonRestClient(Rest));
                Assert.Equal(1, await push.PushPendingAsync());
                var id = c.TillSessions.AsNoTracking().Single().Id;
                clock.Now = Now.AddHours(1);
                Assert.True(await manager.PrepareCloseAsync(id, true, online: false));
                Assert.True(await manager.CloseAsync(id, 4900, Notes(4900)));
                await ExecuteAsync("update staff set role='helper' where id=@a", ("a", actor));
                Assert.Equal(0, await push.PushPendingAsync());
                Assert.Equal("auth", c.Outbox.AsNoTracking().Single(x => x.Op == "update").ErrorClass);
                Assert.True(push.IsActorPaused(actor)); Assert.Equal(1, sessions.RefreshCount);
                Assert.True(await vm.LoadResultAsync(id, false));
                Assert.Contains("access", vm.Error);
                Assert.False(vm.Approve(id));
                var (valid, token) = await BranchActor(db, owner.Branch, "manager");
                sessions.Add(valid, token);
                var replacement = Till(db, valid, clock, new SalonRestClient(Rest), token);
                var screen = new TillScreenViewModel(replacement, () => true, () => Task.CompletedTask);
                await screen.ReloadAsync(true);
                Assert.True(screen.CanComplete); Assert.False(screen.CanApprove);
                await screen.BeginAsync(TillAction.Complete);
                Assert.True(screen.Confirming); await screen.ConfirmAsync();
                Assert.Equal(1, await push.PushPendingAsync());
                Assert.True(await ScalarAsync<bool>("select closed_by=@a and closing_cash_counted=4900 from till_sessions where id=@s",
                    ("a", valid), ("s", id)));
                Assert.True(await vm.LoadResultAsync(id, true));
                Assert.Equal(-100, vm.Result!.Variance);
            });
        }
        finally
        {
            await ExecuteAsync("delete from staff where id=@a; delete from auth.users where id=@a; delete from audit_log where record_id=@a::text", ("a", actor));
        }
    }

    [Fact]
    public async Task FIN19_TillVoid()
    {
        using var db = Open("void"); var f = Seed(db); var clock = new FixedTimeProvider(Now);
        var vm = Till(db, f.Actor, clock);
        Assert.True(vm.Open(5000, Notes(5000)));
        var sale = Vm(Cart(f)); sale.SetPayments([new("cash", 950), new("easypaisa", 50)]);
        var id = new CheckoutSaveService(db, clock).Save(sale, f.Actor).BillId;
        Assert.True(await vm.RefreshAsync(false)); Assert.Equal(50, vm.State!.NonCash["easypaisa"]);
        await new ReceiptActions(db, () => false, clock).VoidAsync(id, f.Actor, "wrong");
        Assert.True(await vm.RefreshAsync(false)); Assert.Empty(vm.State!.NonCash);
        Assert.Equal(5000, vm.State.Expected);
    }

    [Fact]
    public async Task FIN05_TillRemoteResult()
    {
        await WithTill(async (db, owner, device, vm, worker, clock) =>
        {
            Assert.True(vm.Open(5000, Notes(5000)));
            Assert.Equal(1, await worker.PushPendingAsync());
            using var c = Context(db); var id = c.TillSessions.Single().Id;
            clock.Now = Now.AddHours(1);
            Assert.True(await vm.PrepareCloseAsync(id, true));
            Assert.True(await vm.CloseAsync(id, 4900, Notes(4900)));
            Assert.Equal(1, await worker.PushPendingAsync());
            using var other = Open("history");
            SeedHarnessLocal(other, owner, Guid.NewGuid(), "D2", Guid.NewGuid(), "03001234567", Guid.NewGuid(), "Package");
            var sessions = new FakeActorSessions().Add(owner.Staff, owner.Token).UseSyncDown(owner.Staff);
            var pull = new PullWorker(other, sessions, new SalonRestClient(Rest));
            await pull.PullAsync(); Assert.Null(pull.FailureKind);
            Payout(other, owner, device, Now);
            Assert.NotEqual(5000, LocalMirrors.TillExpected(other, id).ExpectedCash);
            var second = Till(other, owner.Staff, clock);
            Assert.True(await second.LoadResultAsync(id, false), second.Error);
            Assert.Equal(new TillResult(id, 4900, 5000, -100, false, false), second.Result);
            Assert.Empty(second.OwnerAlerts);
            Payout(db, owner, device, Now);
            Assert.Equal(1, await worker.PushPendingAsync());
            await pull.PullAsync(); Assert.Null(pull.FailureKind);
            Assert.Equal(new TillResult(id, 4900, 4700, 200, false, true), second.Result);
            Assert.Equal(id, Assert.Single(second.OwnerAlerts));
        });
    }

    [Fact]
    public async Task FIN05_TillVoidNextSession()
    {
        await WithTill(async (db, owner, device, vm, worker, clock) =>
        {
            Assert.True(vm.Open(5000, Notes(5000)));
            var bill = new CheckoutSaveService(db, clock).Save(Pay(db, Make(owner),
                new PaymentLine("cash", owner.ServicePrice)), owner.Staff);
            Assert.Equal(4, await worker.PushPendingAsync());
            using var c = Context(db); var first = c.TillSessions.Single().Id;
            clock.Now = Now.AddMinutes(10);
            Assert.True(await vm.PrepareCloseAsync(first, true));
            Assert.True(await vm.CloseAsync(first, 5000, Notes(5000)));
            Assert.Equal(1, await worker.PushPendingAsync());
            clock.Now = Now.AddMinutes(11);
            Assert.True(vm.Open(5000, Notes(5000)));
            await new ReceiptActions(db, () => false, clock).VoidAsync(bill.BillId, owner.Staff, "wrong");
            Assert.Equal(2, await worker.PushPendingAsync());
            Assert.True(await vm.RefreshAsync(true));
            Assert.Equal(5000 - owner.ServicePrice, vm.State!.Expected);
            Assert.Equal(vm.State.Expected, LocalMirrors.TillExpected(db, vm.State.SessionId!.Value).ExpectedCash);
            Assert.Equal(5000 + owner.ServicePrice, LocalMirrors.TillExpected(db, first).ExpectedCash);
        });
    }

    private sealed class TillDenial(int status, bool locked) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            var value = path.EndsWith("can_write") ? (locked ? "false" : "true") : path.EndsWith("till_expected") ? "0" : null;
            return Task.FromResult(new HttpResponseMessage((System.Net.HttpStatusCode)(value == null ? status : 200))
                { Content = new StringContent(value ?? """{"message":"private"}""") });
        }
    }

    [Theory, InlineData(401, false, "Sign in"), InlineData(403, false, "Sign in"),
     InlineData(403, true, "License"), InlineData(500, false, "connection")]
    public async Task SYN07_TillReadFailure(int code, bool locked, string message)
    {
        using var db = Open("failure"); var f = Seed(db); var clock = new FixedTimeProvider(Now);
        using var http = new HttpClient(new TillDenial(code, locked));
        var vm = Till(db, f.Actor, clock, new SalonRestClient(Rest, http));
        using var c = Context(db);
        Assert.True(vm.Open(0, Notes(0))); var id = c.TillSessions.AsNoTracking().Single().Id;
        c.Outbox.ExecuteUpdate(x => x.SetProperty(o => o.Status, "done"));
        clock.Now = Now.AddHours(1);
        Assert.False(await vm.PrepareCloseAsync(id, true));
        var first = vm.Error;
        Assert.True(await vm.PrepareCloseAsync(id, true, online: false));
        Assert.True(await vm.CloseAsync(id, 0, Notes(0)));
        c.Outbox.ExecuteUpdate(x => x.SetProperty(o => o.Status, "done"));
        Assert.False(await vm.LoadResultAsync(id, true));
        Assert.Equal(first, vm.Error); Assert.DoesNotContain("private", first); Assert.Contains(message, first);
    }

    [Fact]
    public async Task FIN06_TillCoins()
    {
        using var db = Open("coins"); var f = Seed(db); var clock = new FixedTimeProvider(Now);
        var vm = Till(db, f.Actor, clock);
        int[] coins = [0, 0, 0, 0, 0, 0, 0, 1, 2, 3];
        Assert.False(vm.Open(12, [1])); Assert.Contains("denomination", vm.Error);
        Assert.False(vm.Open(12.01m, coins)); Assert.True(vm.Open(12, coins));
        using var c = Context(db); var id = c.TillSessions.Single().Id;
        Assert.False(vm.TopUp(id, 0.01m, coins)); Assert.True(vm.TopUp(id, 12, coins));
        clock.Now = Now.AddMinutes(1);
        Assert.True(await vm.PrepareCloseAsync(id, true, online: false));
        Assert.False(await vm.CloseAsync(id, 12.01m, coins));
        Assert.True(await vm.PrepareCloseAsync(id, true, online: false));
        Assert.True(await vm.CloseAsync(id, 12, coins));
        Assert.Equal(-12, vm.Result!.Variance);
    }
}
