using Microsoft.EntityFrameworkCore;
using Salon.Core;
using Salon.Data;
using Salon.Services.Auth;
using Salon.ViewModels;

namespace Salon.Tests;

public sealed partial class CheckoutSaveTests
{
    [Theory(DisplayName = "BIL-17/D6/K9: a linked receipt or write-off blocks void")]
    [InlineData(true)] [InlineData(false)]
    public async Task BIL17_K9_Block(bool payment)
    {
        using var db = Open("block"); var f = Seed(db);
        var vm = Vm(Cart(f)); vm.SetPayments([new("credit", 1000m)]);
        var id = new CheckoutSaveService(db).Save(vm, f.Actor).BillId;
        using var c = Context(db);
        if (payment) c.ReceivablePayments.Add(new(Guid.NewGuid(), f.Customer, id, f.Branch, f.Device,
            "cash", 1, null, null, Now, f.Actor, Now));
        else c.ReceivableWriteoffs.Add(new(Guid.NewGuid(), f.Customer, id, f.Branch, f.Device, 1, "bad debt", Now, f.Actor, Now));
        c.SaveChanges();
        var error = await Assert.ThrowsAsync<CheckoutSaveException>(() =>
            new ReceiptActions(db, () => false).VoidAsync(id, f.Actor, "Private Customer"));
        Assert.Equal("Cannot void a bill with a dues payment or write-off.", error.Message);
        Assert.DoesNotContain("Private Customer", error.ToString());
        Assert.Equal("completed", c.Bills.Single().Status);
        Assert.Empty(c.Outbox.Where(x => x.Op == "update"));
    }

    [Fact(DisplayName = "BIL-17/FIN-05/D6: offline PATCH refunds current till only, repeat and conflict")]
    public async Task BIL17_FIN05_Void()
    {
        using var db = Open("refund"); var f = Seed(db);
        var vm = Vm(Cart(f)); vm.SetPayments([new("cash", 400m), new("credit", 600m)]);
        var id = new CheckoutSaveService(db, new FixedTimeProvider(Now)).Save(vm, f.Actor).BillId;
        using var c = Context(db);
        var old = Guid.NewGuid(); var current = Guid.NewGuid(); var boundary = Now.AddHours(1);
        c.TillSessions.Add(new(old, f.Branch, f.Device, Now, f.Actor, 0, null, boundary, f.Actor,
            400, null, null, null, null, Now, Now, Now));
        c.TillSessions.Add(new(current, f.Branch, f.Device, boundary, f.Actor, 500, null, null, null,
            null, null, null, null, null, boundary, Now, Now));
        c.SaveChanges();
        Assert.Equal(600m, LocalMirrors.CustomerDues(db).Single().Dues);
        var actions = new ReceiptActions(db, () => false, new FixedTimeProvider(boundary));
        Task Run(string reason) => actions.VoidAsync(id, f.Actor, reason);
        foreach (var invalid in new[] { "\0\t ", new string('x', 10_000) })
            await Assert.ThrowsAsync<CheckoutSaveException>(() => Run(invalid));
        Assert.Equal("Credit is reversed. The server returns stock. Refund cash from the current till session.",
            ReceiptActions.VoidConfirmation);
        await Run(" mis\ntake "); await Run("mistake");
        await Assert.ThrowsAsync<CheckoutSaveException>(() => Run("different"));
        var patch = c.Outbox.Single(x => x.Op == "update");
        Assert.Equal(c.Outbox.Single(x => x.Table == "bills" && x.Op == "insert").Id, patch.DependsOn);
        Assert.DoesNotContain("Private Customer", patch.Payload);
        Assert.Equal("mistake", c.Bills.Single().VoidReason);
        Assert.Empty(LocalMirrors.CustomerDues(db));
        Assert.Equal(400m, LocalMirrors.TillExpected(db, old).ExpectedCash);
        Assert.Equal(100m, LocalMirrors.TillExpected(db, current).ExpectedCash);
        Assert.Equal(2, c.BillPayments.Count()); Assert.Single(c.BillItems);
    }

    [Theory(DisplayName = "BIL-17/SEC-07/D9: prompt per action, manager attribution and PIN lockout")]
    [InlineData("manager")] [InlineData("owner")]
    public async Task BIL17_SEC07_D9_Once(string role)
    {
        using var db = Open("pin"); var f = Seed(db);
        using var c = Context(db);
        var helper = Guid.NewGuid(); var staff = c.Staff.AsNoTracking().Single();
        c.Staff.Update(staff with { Role = role });
        c.Staff.Add(staff with { Id = helper, Role = "helper", FullName = "Helper" });
        c.StaffBranches.Add(new(helper, f.Branch));
        c.StaffPrivate.Add(new(f.Actor, "4210100000001", BCrypt.Net.BCrypt.HashPassword("4351", 4), 0, null, null, null, Now));
        c.StaffPrivate.Add(new(helper, "4210100000002", BCrypt.Net.BCrypt.HashPassword("7654", 4), 0, null, null, null, Now));
        c.SaveChanges();
        using var http = new HttpClient();
        var pins = new OfflinePinService(db, new FixedTimeProvider(Now));
        var auth = new SalonAuthSessionProvider(http, new DpapiRefreshTokenStore(_host.KeyPath("unused"),
            new SyncTestHost.FakeKeyProtector()), "test-anon-key");
        var actions = new ReceiptActions(db, () => false, elevation: () => new PinElevationService(pins, auth));
        Guid Save() => new CheckoutSaveService(db).Save(Vm(Cart(f)), helper).BillId;
        var first = Save(); var next = Save();
        Task Attempt() => actions.VoidAsync(next, helper, "mistake");
        await Assert.ThrowsAsync<PinElevationException>(Attempt);
        await Assert.ThrowsAsync<PinElevationException>(() => actions.VoidAsync(first, helper, "mistake", () => (helper, "7654")));
        await actions.VoidAsync(first, helper, "mistake", () => (f.Actor, "4351"));
        await Assert.ThrowsAsync<PinElevationException>(Attempt);
        Assert.Equal(f.Actor, c.Bills.Single(b => b.Id == first).VoidedBy);
        var patch = c.Outbox.Single(x => x.Op == "update");
        Assert.Equal(f.Actor, patch.ActorStaffId);
        Assert.DoesNotContain("\"4351\"", patch.Payload);
        Assert.Equal(1, c.Database.SqlQuery<int>($"""
            select count(*) as Value from bill_void_audit
            where bill_id={first} and initiated_by={helper} and actor_staff_id={f.Actor}
            """).Single());
        for (var i = 0; i < 5; i++)
            await Assert.ThrowsAsync<PinElevationException>(() => actions.VoidAsync(next, helper, "mistake", () => (f.Actor, "7654")));
        Assert.Equal(PinUnlockStatus.Locked, pins.Unlock(f.Actor, "4351").Status);
        Assert.Equal("completed", c.Bills.Single(b => b.Id == next).Status);
    }

    [Theory(DisplayName = "BIL-20: newest 100, own branch only, inclusive 24 hours and no future bills")]
    [InlineData("helper")] [InlineData("manager")] [InlineData("owner")]
    public async Task BIL20_Recent(string role)
    {
        using var db = Open("recent"); var f = Seed(db);
        using var c = Context(db);
        c.Staff.Update(c.Staff.AsNoTracking().Single() with { Role = role });
        var other = Guid.NewGuid();
        c.Branches.Add(new(other, "Other", null, null, true, Now, Now)); c.SaveChanges();
        var actions = new ReceiptActions(db, () => false, new FixedTimeProvider(Now));
        Assert.Empty(actions.Recent(f.Actor));
        var id = new CheckoutSaveService(db, new FixedTimeProvider(Now)).Save(Vm(Cart(f)), f.Actor).BillId;
        var template = c.Bills.Single();
        Guid Add(DateTimeOffset at, Guid branch)
        {
            var key = Guid.NewGuid();
            c.Bills.Add(template with { Id = key, BillNo = key.ToString(), BranchId = branch, CreatedAt = at });
            return key;
        }
        var edge = Add(Now.AddDays(-1), f.Branch);
        Add(Now.AddDays(-1).AddSeconds(-1), f.Branch); Add(Now.AddSeconds(1), f.Branch);
        var hidden = Add(Now, other); c.SaveChanges();
        Assert.Equal(new[] { id, edge }, actions.Recent(f.Actor).Select(b => b.BillId));
        if (role != "helper")
            await Assert.ThrowsAsync<CheckoutSaveException>(() => actions.VoidAsync(hidden, f.Actor, "wrong branch"));
        for (int i = 1; i <= 101; i++) Add(Now.AddMinutes(-i), f.Branch);
        c.SaveChanges();
        var list = actions.Recent(f.Actor);
        Assert.Equal(100, list.Count); Assert.Equal(Now.AddMinutes(-99), list[^1].CreatedAt);
        Assert.Throws<CheckoutSaveException>(() => actions.Recent(Guid.NewGuid()));
    }

    [Fact(DisplayName = "BIL-17/D6: a delayed payment must post before its reversal")]
    public async Task BIL17_WaitForPayment()
    {
        using var db = Open("delayed"); var f = Seed(db);
        var id = new CheckoutSaveService(db).Save(Vm(Cart(f)), f.Actor).BillId;
        await new ReceiptActions(db, () => false).VoidAsync(id, f.Actor, "mistake");
        using var c = Context(db);
        c.Database.ExecuteSqlRaw("""update outbox set next_attempt_at='9999-12-31' where "table"='bill_payments'""");
        var rest = new RecordingRestClient();
        var worker = new Salon.Sync.OutboxPushWorker(db, new FakeActorSessions().Add(f.Actor), rest);
        Assert.Equal(2, await worker.PushPendingAsync());
        Assert.Empty(rest.Updates);
        c.Database.ExecuteSqlRaw("update outbox set next_attempt_at=null");
        Assert.Equal(2, await worker.PushPendingAsync());
        Assert.Single(rest.Updates);
    }

    [Fact(DisplayName = "BIL-17/SEC-07: failure to queue rolls back the void and audit")]
    public async Task BIL17_SEC07_Atomic()
    {
        using var db = Open("atomic"); var f = Seed(db);
        var id = new CheckoutSaveService(db).Save(Vm(Cart(f)), f.Actor).BillId;
        using var c = Context(db);
        c.Database.ExecuteSqlRaw("create trigger refuse before insert on outbox begin select raise(abort,'Private Customer'); end;");
        var error = await Assert.ThrowsAsync<CheckoutSaveException>(() =>
            new ReceiptActions(db, () => false).VoidAsync(id, f.Actor, "mistake"));
        Assert.DoesNotContain("Private Customer", error.ToString());
        Assert.Equal("completed", c.Bills.Single().Status);
        Assert.Equal(0, c.Database.SqlQueryRaw<int>("select count(*) as Value from bill_void_audit").Single());
    }
}
