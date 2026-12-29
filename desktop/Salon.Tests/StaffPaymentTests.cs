using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Salon.Data;
using Salon.Sync;
using Salon.ViewModels;

namespace Salon.Tests;

public sealed partial class CheckoutSaveTests
{
    [Fact(DisplayName = "FIN-16 FIN-17: wage access, precision, payee, licence and atomic advance")]
    public async Task FIN16_StaffPaymentAccess()
    {
        using var db = Open("wages"); var f = Seed(db); using var c = Context(db);
        var vm = Expenses(db, f.Actor); var rest = new RecordingRestClient();
        var sessions = new FakeActorSessions().Add(f.Actor);
        var order = vm.Payment(f.Actor, "salary", 500, 0, "bank_transfer");
        Assert.False(vm.Advance(f.Actor, 10, "cash"));
        Assert.False(vm.Advance(Guid.NewGuid(), 1, "other"));
        Assert.False(vm.Advance(f.Actor, 0.001m, "other"));
        Assert.False(vm.Advance(f.Actor, 1, "credit"));
        Assert.False(Expenses(db, f.Actor, false).Advance(f.Actor, 1, "other"));
        c.Database.ExecuteSqlRaw("create trigger fail before insert on outbox begin select raise(abort,'test'); end;");
        Assert.False(vm.Advance(f.Actor, 1, "other")); Assert.Empty(c.StaffAdvances);
        c.Database.ExecuteSqlRaw("drop trigger fail");
        Assert.True(vm.Advance(f.Actor, 100, "other"));
        Assert.Single(c.StaffAdvances); Assert.Single(c.Outbox);
        Assert.False(await order.SubmitAsync(new FakeActorSessions(), rest));
        Assert.False(await Expenses(db, f.Actor, false).Payment(f.Actor, "salary", 1, 0, "other").SubmitAsync(sessions, rest));
        foreach (var bad in new[] { vm.Payment(f.Actor, "commission", 1, 2, "other"),
            vm.Payment(f.Actor, "bonus", 2, -1, "other"), vm.Payment(f.Actor, "salary", 0, 0, "other"),
            vm.Payment(f.Actor, "salary", 1, .001m, "other"), vm.Payment(f.Actor, "leave", 1, 0, "other"),
            vm.Payment(f.Actor, "salary", 1, 0, "credit"), vm.Payment(f.Actor, "salary", 1, 0, "cash"),
            vm.Payment(Guid.NewGuid(), "salary", 1, 0, "other"), vm.Payment(f.Actor, "bonus", 1, 0, "other", Due, Due.AddDays(-1)) })
            Assert.False(await bad.SubmitAsync(sessions, rest));
        foreach (var role in new[] { "manager", "helper" })
        {
            c.Staff.ExecuteUpdate(s => s.SetProperty(x => x.Role, role));
            var before = sessions.Lookups;
            Assert.False(await order.SubmitAsync(sessions, rest));
            Assert.Equal(before, sessions.Lookups);
            if (role == "helper") Assert.False(vm.Advance(f.Actor, 10, "other"));
        }
        Assert.Empty(rest.Batches);
    }

    private sealed class PayTrace(StringWriter writer) : TraceListener
    {
        public override void Write(string? message) => writer.Write(message);
        public override void WriteLine(string? message) => writer.WriteLine(message);
    }

    [Fact(DisplayName = "FIN-17: no pay details in errors, retry identity, listings or local replication")]
    public async Task FIN17_PayPrivacy()
    {
        using var db = Open("private"); var f = Seed(db); using var c = Context(db);
        var vm = Expenses(db, f.Actor); var sessions = new FakeActorSessions().Add(f.Actor);
        var order = vm.Payment(f.Actor, "commission", 1847.23m, 0, "cash");
        Assert.True(Till(db, f.Actor, new FixedTimeProvider(Now)).Open(5000, Notes(5000)));
        const string leak = "commission 1847.23";
        var server = new SalonRestException("salary_payments", System.Net.HttpStatusCode.BadRequest, "P0001", leak);
        var rest = new RecordingRestClient { Failure = _ => server };
        using var log = new StringWriter();
        using var listener = new PayTrace(log);
        Trace.Listeners.Add(listener);
        try
        {
            Assert.False(await order.SubmitAsync(sessions, rest));
            Assert.Equal(5000, LocalMirrors.TillExpected(db, c.TillSessions.Single().Id).ExpectedCash);
            Assert.DoesNotContain("1847", vm.Error);
            rest.Failure = null;
            Assert.True(await order.SubmitAsync(sessions, rest), vm.Error);
        }
        finally { Trace.Listeners.Remove(listener); }
        Assert.DoesNotContain("1847", log.ToString());
        Assert.DoesNotContain("1847", $"{server} {server.SafeMessage} {vm.Error} {order}");
        Assert.DoesNotContain("commission", $"{server} {server.SafeMessage} {vm.Error} {order}");
        Assert.Equal(rest.Batches[0].Payloads.Single(), rest.Batches[1].Payloads.Single());
        Assert.Equal(3152.77m, LocalMirrors.TillExpected(db, c.TillSessions.Single().Id).ExpectedCash);
        Assert.Single(c.Outbox);
        foreach (var table in new[] { "salary_payments", "staff_pay" }) Assert.DoesNotContain(table, OutboxTables.Replicated);
        Assert.True(vm.Advance(f.Actor, 1847.23m, "other"));
        c.Database.ExecuteSqlRaw("update outbox set status='dead',error_message='1847.23' where [table]='staff_advances'");
        Assert.DoesNotContain("1847.23", Assert.Single(DeadLetters.List(db, f.Actor)).ToString());
        Assert.DoesNotContain("1847.23", c.StaffAdvances.Single().ToString());
    }

    private sealed class LosePayResponse() : DelegatingHandler(new HttpClientHandler())
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            using var result = await base.SendAsync(request, token);
            result.EnsureSuccessStatusCode();
            throw new HttpRequestException("Response lost.");
        }
    }

    [Fact(DisplayName = "FIN-16 FIN-17 ATT-11: recovery and three pay kinds, till, replay and RLS")]
    public Task FIN17_PayHarness() => WithTill(async (db, owner, device, till, _, clock) =>
    {
        using var c = Context(db); var b = owner.Branch;
        var (helper, jwt) = await BranchActor(db, b, "helper");
        var (manager, token) = await BranchActor(db, b, "manager");
        var sessions = new FakeActorSessions().Add(owner.Staff, owner.Token).Add(manager, token);
        var rest = new SalonRestClient(Rest);
        var push = new OutboxPushWorker(db, sessions, rest);
        Assert.True(till.Open(5000, Notes(5000)));
        Assert.True(Expenses(db, manager).Advance(helper, 200, "cash"));
        Assert.Equal(2, await push.PushPendingAsync());
        Assert.True(await till.RefreshAsync(false)); Assert.Equal(4800, till.State!.Expected);
        Assert.True(await till.RefreshAsync(true)); Assert.Equal(4800, till.State.Expected);
        var vm = Expenses(db, owner.Staff);
        var orders = new[] { vm.Payment(helper, "salary", 1200, 200, "cash", Due.AddDays(-30), Due),
            vm.Payment(helper, "commission", 150, 0, "cash"), vm.Payment(helper, "bonus", 30, 0, "bank_transfer") };
        const string trial = " from rpt_trial_balance(now(),@b)";
        Task<decimal> Ledger(string sql) => OwnerScalarAsync<decimal>(sql, ("b", b));
        Assert.Equal(200, await Ledger("select debit" + trial + " where code='1300'"));
        using var lost = new HttpClient(new LosePayResponse());
        Assert.False(await orders[0].SubmitAsync(sessions, new SalonRestClient(Rest, lost)));
        Assert.Equal(1, await ScalarAsync<long>("select count(*) from salary_payments where branch_id=@b", ("b", b)));
        Assert.True(await till.RefreshAsync(false)); Assert.Equal(4800, till.State.Expected);
        var forged = c.StaffAdvances.Single() with { Id = Guid.NewGuid(), CreatedBy = helper };
        Assert.Equal("42501", (await Assert.ThrowsAsync<SalonRestException>(() =>
            rest.PushInsertsAsync("staff_advances", [OutboxPayload.Serialize(forged)], new(helper, jwt), default))).PostgresCode);
        for (var pass = 0; pass < 2; pass++)
        {
            if (pass == 1)
            {
                c.AttendanceLogs.Add(new(Guid.NewGuid(), helper, b, device, "check_in", "pin", null, null, Now, helper, default));
                c.SaveChanges();
                Assert.Equal(2, c.Database.ExecuteSqlRaw("update outbox set status='pending'"));
                Assert.Equal(2, await push.PushPendingAsync());
            }
            foreach (var payment in orders) Assert.True(await payment.SubmitAsync(sessions, rest), vm.Error);
            Assert.True(await till.RefreshAsync(false)); Assert.Equal(3650, till.State.Expected);
            Assert.True(await till.RefreshAsync(true)); Assert.Equal(3650, till.State.Expected);
            Assert.Equal(0, await Ledger("select sum(debit-credit)" + trial));
            Assert.Equal(0, await Ledger("select debit-credit" + trial + " where code='1300'"));
            Assert.Equal(1230, await Ledger("select debit" + trial + " where code='5300'"));
            Assert.Equal(150, await Ledger("select debit" + trial + " where code='5310'"));
            Assert.Equal(3, await ScalarAsync<long>("select count(*) from salary_payments where branch_id=@b", ("b", b)));
            Assert.Equal(2, c.Outbox.Count()); Assert.Empty(DeadLetters.List(db, owner.Staff));
        }
        foreach (var session in new ActorSession[] { new(manager, token), new(helper, jwt) })
        {
            var row = new { Id = Guid.NewGuid(), StaffId = helper, BranchId = b, DeviceId = device,
                GrossAmount = 1m, NetPaid = 1m, CreatedBy = session.ActorStaffId };
            var error = await Assert.ThrowsAsync<SalonRestException>(() =>
                rest.PushInsertsAsync("salary_payments", [OutboxPayload.Serialize(row)], session, default));
            Assert.Equal("42501", error.PostgresCode);
        }
    });
}
