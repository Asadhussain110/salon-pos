using Microsoft.EntityFrameworkCore;
using Salon.Sync;
using Salon.ViewModels;

namespace Salon.Tests;

public sealed partial class CheckoutSaveTests
{
    private sealed class DropAt(ISalonRestClient inner, string step) : SyncFaultInjectionTests.RestClientDecorator(inner)
    {
        public override Task PushInsertsAsync(string table, IReadOnlyList<string> payloads, ActorSession session, CancellationToken token) =>
            table == step ? throw new HttpRequestException("Injected loss") : base.PushInsertsAsync(table, payloads, session, token);
        public override async Task PushUpdateAsync(string table, Guid id, string payload, ActorSession session, CancellationToken token)
        {
            if (step == "close") throw new HttpRequestException("Injected loss");
            await base.PushUpdateAsync(table, id, payload, session, token);
            if (step == "ack") throw new HttpRequestException("Lost reply");
        }
    }

    [Theory(DisplayName = "FIN-07/FIN-08/D4: offline count waits for every money dependency and replays after loss")]
    [InlineData("till_sessions")]
    [InlineData("bills")]
    [InlineData("bill_items")]
    [InlineData("bill_payments")]
    [InlineData("till_entries")]
    [InlineData("close")]
    [InlineData("ack")]
    public async Task FIN07_TillOffline(string step)
    {
        await WithTill(async (db, owner, device, vm, worker, clock) =>
        {
            using var c = Context(db);
            Assert.True(vm.Open(5000, Notes(5000)));
            var id = c.TillSessions.Single().Id;
            new CheckoutSaveService(db, clock).Save(Pay(db, Make(owner), new PaymentLine("cash", owner.ServicePrice)), owner.Staff);
            Assert.True(vm.Withdraw(id, 1000));
            Assert.False(await vm.PrepareCloseAsync(id, true, online: false));
            clock.Now = Now.AddMinutes(5);
            Assert.True(await vm.PrepareCloseAsync(id, true, online: false), vm.Error);
            Assert.Equal("ESTIMATE", vm.CashLabel);
            Assert.Equal("unknown, this PC is offline", vm.SyncWarning);
            Assert.True(await vm.CloseAsync(id, 4000, Notes(4000)), vm.Error);
            Assert.True(vm.Result!.IsSnapshot);
            Assert.False(vm.Withdraw(id, 100));
            var fault = new DropAt(new SalonRestClient(Rest), step);
            await new OutboxPushWorker(db, new FakeActorSessions().Add(owner.Staff, owner.Token), fault).PushPendingAsync();
            Assert.Contains(c.Outbox.AsNoTracking(), x => x.ErrorClass == "network");
            Assert.Equal(step == "ack", await ScalarAsync<bool>(
                "select exists(select from till_sessions where id=@id and closed_at is not null)", ("id", id)));
            c.Database.ExecuteSqlRaw("update outbox set next_attempt_at=null");
            Assert.True(await worker.PushPendingAsync() > 0);
            Assert.All(c.Outbox.AsNoTracking(), x => Assert.Equal("done", x.Status));
            Assert.True(await vm.LoadResultAsync(id, true));
            Assert.Equal(new TillResult(id, 4000, 4000 + owner.ServicePrice, -owner.ServicePrice, false), vm.Result);
        });
    }
}
