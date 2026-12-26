using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Salon.Data;
using Salon.Sync;
using Salon.ViewModels;

namespace Salon.Tests;

public sealed partial class CheckoutSaveTests
{
    [Theory, InlineData("manager"), InlineData("owner")]
    public async Task FIN03_TillSecondaryEntries(string role)
    {
        using var db = Open("secondary"); var f = Seed(db); using var c = Context(db);
        var vm = Till(db, f.Actor, new(Now));
        Assert.True(vm.Open(5000, Notes(5000)));
        var id = c.TillSessions.Single().Id;
        c.Devices.ExecuteUpdate(s => s.SetProperty(x => x.IsMainTillPc, false));
        c.Staff.ExecuteUpdate(s => s.SetProperty(x => x.Role, role));
        Assert.True(await vm.RefreshAsync(false));
        Assert.True(vm.Withdraw(id, 100));
        Assert.True(vm.TopUp(id, 100, Notes(100)), vm.Error);
        Assert.Equal(2, c.TillEntries.Count());
        Assert.All(c.TillEntries, e => Assert.Equal((f.Device, f.Actor), (e.DeviceId, e.CreatedBy)));
        Assert.Equal("{\"100\":1}", c.TillEntries.Single(e => e.Kind == "owner_cash_in").Denominations);
        var screen = new TillScreenViewModel(vm, () => true, () => Task.CompletedTask);
        await screen.ReloadAsync(false);
        Assert.False(screen.CanClose);
        await screen.BeginAsync(TillAction.TopUp);
        Assert.True(screen.Counting);
    }

    [Theory, InlineData(true, false), InlineData(false, false), InlineData(false, true)]
    public async Task FIN01_TillOpenRace(bool firstWins, bool legacy)
    {
        await WithTill(async (db, owner, device, vm, worker, clock) =>
        {
            var pc = Guid.NewGuid(); var prefix = "R" + pc.ToString("N")[..5].ToUpperInvariant();
            await ExecuteAsync("insert into devices(id,branch_id,name,bill_prefix) values (@d,@b,'Second',@p)",
                ("d", pc), ("b", owner.Branch), ("p", prefix));
            using var other = Open("race");
            SeedHarnessLocal(other, owner, pc, prefix, Guid.NewGuid(), "03001234567", Guid.NewGuid(), "Package");
            using (var c = Context(other)) c.Devices.ExecuteUpdate(s => s.SetProperty(x => x.IsMainTillPc, true));
            using var http = new HttpClient(); var rest = new SalonRestClient(Rest, http);
            var sessions = new FakeActorSessions().Add(owner.Staff, owner.Token).UseSyncDown(owner.Staff);
            OutboxPushWorker Push(LocalDatabase store) => new(store, sessions, rest);
            var second = Till(other, owner.Staff, clock);
            Assert.True(vm.Open(5000, Notes(5000)));
            clock.Now = Now.AddMinutes(1);
            Assert.True(second.Open(6000, Notes(6000)));
            if (!firstWins) clock.Now = Now; // losing PC entered cash before the winning opening
            var (win, lose, loser) = firstWins ? (db, other, second) : (other, db, vm);
            using var winner = Context(win);
            var id = winner.TillSessions.Single().Id;
            using var original = Context(lose);
            var lost = original.TillSessions.Single();
            Assert.True(loser.TopUp(lost.Id, 200, Notes(200)));
            Assert.True(loser.Withdraw(lost.Id, 100));
            Assert.Equal(1, await Push(win).PushPendingAsync());
            if (firstWins)
            {
                original.Database.ExecuteSqlRaw("""
                    create temp trigger crash after update on outbox when new.error_class='superseded'
                    begin select raise(abort,'recovery interrupted'); end;
                    """);
                await Assert.ThrowsAsync<SqliteException>(() => Push(lose).PushPendingAsync());
                Assert.Equal(lost, original.TillSessions.AsNoTracking().Single());
                Assert.Equal(2, original.Outbox.Count(x => x.DependsOn != null));
            }
            if (legacy)
                original.Database.ExecuteSqlRaw("""
                    update outbox set status='dead', error_class='validation',
                      error_message='conflicting key value violates exclusion constraint "till_sessions_branch_id_tstzrange_excl"'
                    where "table"='till_sessions'
                    """);
            original.Dispose(); lose.Dispose();
            var name = firstWins ? "race" : "till";
            if (firstWins)
                await SyncFaultInjectionTests.KillChild("till-adopt", _host.DatabasePath(name), _host.KeyPath(name),
                    (owner.Staff, owner.Token));
            using var reopened = _host.Reopen(name);
            using var rollback = Context(reopened);
            Assert.Equal(lost, rollback.TillSessions.AsNoTracking().Single());
            Assert.Equal(2, rollback.Outbox.Count(x => x.DependsOn != null));
            var retry = Push(reopened);
            retry.ResetInflightAfterInterruption();
            await retry.PushPendingAsync();
            var resumed = Till(reopened, owner.Staff, clock, rest, owner.Token);
            Assert.True(await resumed.RefreshAsync(false), resumed.Error);
            Assert.Equal(id, resumed.State!.SessionId);
            using var check = Context(reopened);
            Assert.Equal(lost, check.TillSessions.AsNoTracking().Single(x => x.Id == lost.Id));
            Assert.All(check.Outbox, x => Assert.Equal("done", x.Status));
            clock.Now = Now.AddMinutes(2);
            Assert.Equal((firstWins ? 5000 : 6000) + 100, resumed.State.Expected);
            var screen = new TillScreenViewModel(resumed, () => true, () => Task.CompletedTask);
            await screen.ReloadAsync(false);
            Assert.Contains("opening count was not used", screen.Status);
            Assert.True(resumed.TopUp(id, 100, Notes(100)));
            Assert.Equal(1, await retry.PushPendingAsync());
            Assert.Equal(0, await retry.PushPendingAsync());
            Assert.True(await resumed.RefreshAsync(true));
            Assert.Equal((firstWins ? 5000 : 6000) + 200, resumed.State!.Expected);
            Assert.True(await ScalarAsync<bool>("""
                select count(*)=2 and bool_and(device_id=@d and created_by=@a)
                from till_entries where branch_id=@b and (amount=200 and denominations->>'100'='2' or kind='owner_withdrawal')
                """, ("b", owner.Branch), ("d", lost.DeviceId), ("a", owner.Staff)));
            Assert.Equal(3, await ScalarAsync<long>("select count(*) from till_entries where branch_id=@b", ("b", owner.Branch)));
            Assert.Equal(4, await ScalarAsync<long>("select count(*) from journal_entries where till_session_id=@s", ("s", id)));
            Assert.Equal(0, await OwnerScalarAsync<decimal>("select sum(debit-credit) from rpt_trial_balance(now(),@b)", ("b", owner.Branch)));
        });
    }
}
