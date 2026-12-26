using Microsoft.EntityFrameworkCore;
using Salon.Core;
using Salon.Data;
using Salon.Sync;
using Salon.ViewModels;

namespace Salon.Tests;

public sealed partial class AppCompositionTests
{
    [Theory(DisplayName = "FIN-07/LIC-03/UXX-03: till route requires current staff, branch, device and licence")]
    [InlineData("owner", LicenseState.Active, true, true)]
    [InlineData("manager", LicenseState.DueSoon, true, true)]
    [InlineData("manager", LicenseState.Grace, true, false)]
    [InlineData("owner", LicenseState.ReadOnly, true, false)]
    [InlineData("owner", LicenseState.Locked, false, false)]
    [InlineData("helper", LicenseState.Active, false, false)]
    public async Task FIN07_TillRoute(string role, LicenseState state, bool visible, bool writable)
    {
        var actor = Guid.NewGuid(); var branch = Guid.NewGuid();
        var licenses = new FakeLicenses();
        using var api = new SetupHandler(actor, Guid.NewGuid(), branch) { SubjectMatches = true };
        using var http = new HttpClient(api);
        await using var app = await ComposeAsync(new FakeHeartbeat(), new FakeTimer(), actor, centralHttp: http, licenses: licenses);
        var hardware = app.CreateCheckoutHardware(_ => false, null, () => false, () => false, (_, _, _, _) => { }, new TestOutput());
        var shell = new ShellViewModel(app, staff => new(app, staff, hardware)) { Email = "fixture@example.test" };
        await shell.SignInForSetupAsync("fixture-password");
        shell.Setup!.DeviceName = "Till"; shell.Setup.IsMainTill = true;
        await shell.CompleteSetupAsync();
        using var db = new SalonDbContext(app.Database.CreateContextOptions<SalonDbContext>());
        db.Staff.ExecuteUpdate(s => s.SetProperty(x => x.Role, role));
        await shell.RefreshAsync();
        shell.SelectedStaff = Assert.Single(shell.Staff);
        await shell.AuthenticateAsync("fixture-password", true);
        var screen = Assert.IsType<CheckoutScreenViewModel>(shell.Till);
        licenses.Current = new(state, state, false, false, writable, writable, null);
        await shell.RefreshAsync();
        Assert.Equal(visible, screen.ShowTill);
        if (!visible) { Assert.Null(screen.CashTill); return; }
        var till = Assert.IsType<TillScreenViewModel>(screen.CashTill);
        await till.ReloadAsync(false);
        Assert.Equal(writable, till.CanOpen);
        await till.BeginAsync(TillAction.Open);
        Assert.Equal(writable, till.Editing);
        db.Staff.ExecuteUpdate(s => s.SetProperty(x => x.Role, "helper"));
        await shell.RefreshAsync();
        Assert.Null(screen.CashTill);
        Assert.False(till.Editing);
        Assert.Empty(till.History);
        db.Staff.ExecuteUpdate(s => s.SetProperty(x => x.Role, "owner"));
        await shell.RefreshAsync();
        Assert.True(screen.ShowTill);
        var ownerView = screen.CashTill!;
        await ownerView.ReloadAsync(false);
        db.Staff.ExecuteUpdate(s => s.SetProperty(x => x.Role, "manager"));
        await shell.RefreshAsync();
        Assert.NotSame(ownerView, screen.CashTill);
        Assert.False(ownerView.Ready);
        var current = screen.CashTill!;
        await current.ReloadAsync(false);
        await current.BeginAsync(TillAction.Open);
        current.Amount = "0"; current.Review();
        Assert.Equal(writable, current.Confirming);
        shell.SignOut.Execute(null);
        await current.ConfirmAsync();
        Assert.False(current.Ready);
        Assert.Empty(db.TillSessions);
        Assert.Null(screen.CashTill);
        Assert.Null(shell.Till);
    }
}

public sealed partial class CheckoutSaveTests
{
    [Fact(DisplayName = "FIN-01/FIN-02/FIN-03/FIN-04/FIN-05/FIN-06/FIN-07/UXX-01/UXX-02: drawer workflow, count and review")]
    public async Task FIN06_TillScreen()
    {
        using var db = Open("screen"); var f = Seed(db); using var c = Context(db);
        var clock = new FixedTimeProvider(Now);
        var view = new TillScreenViewModel(Till(db, f.Actor, clock), () => true, () => Task.CompletedTask);
        await view.ReloadAsync(false);
        Assert.True(view.CanOpen);
        Assert.Contains("ESTIMATE", view.Status);
        view.OpenCommand.Execute(null);
        Assert.Equal(Denominations.Denoms, view.Notes.Select(x => x.Value));
        view.Amount = "5000"; view.Notes[0].Pieces = "-1";
        view.Review(); Assert.False(view.Confirming);
        view.Notes[0].Pieces = "2"; view.Review(); Assert.False(view.Confirming);
        view.Notes[0].Pieces = "1"; view.Review(); Assert.True(view.Confirming);
        Assert.Empty(c.TillSessions);
        view.Cancel(); await view.ConfirmAsync(); Assert.Empty(c.TillSessions);
        async Task Save(TillAction action, string amount, string count)
        {
            var command = action switch
            {
                TillAction.Open => view.OpenCommand, TillAction.TopUp => view.TopUpCommand,
                TillAction.Withdraw => view.WithdrawCommand, _ => view.CloseCommand
            };
            command.Execute(null);
            view.Amount = amount; view.Notes[1].Pieces = count;
            view.Review(); Assert.True(view.Confirming, view.Error);
            await view.ConfirmAsync(); Assert.Null(view.Error);
        }
        await Save(TillAction.Open, "5000", "5");
        await Save(TillAction.TopUp, "2000", "2");
        await Save(TillAction.Withdraw, "1000", "");
        Assert.Contains("6,000", view.Status);
        Assert.Contains("Opening cash  Rs 5,000", view.Status);
        Assert.Contains("Top-ups  Rs 2,000", view.Status);
        Assert.Contains("Withdrawals  Rs 1,000", view.Status);
        Assert.Contains("Open since 14/12/2026 03:00 PM", view.Status);
        clock.Now = Now.AddHours(25);
        await view.ReloadAsync(false);
        Assert.Contains("24 hours", view.Status);
        await view.BeginAsync(TillAction.Close);
        Assert.False(view.Editing);
        Assert.Null(view.Error);
        view.WithdrawalsComplete = true;
        await Save(TillAction.Close, "5000", "5");
        Assert.Contains("-1,000", view.ResultText);
        Assert.Contains("ESTIMATE", view.ResultText);
        Assert.Contains("15/12/2026 04:00 PM", Assert.Single(view.History).Label);
        view.ApproveCommand.Execute(null);
        await view.ConfirmAsync();
        Assert.NotNull(c.TillSessions.AsNoTracking().Single().ApprovedAt);
        view.OpenCommand.Execute(null);
        Assert.Equal("5000", view.Amount);
        view.Amount = "4000"; view.Notes[1].Pieces = "4";
        view.Review(); await view.ConfirmAsync();
        Assert.Contains("reason", view.Error);
        Assert.Single(c.TillSessions);
    }

    [Fact(DisplayName = "FIN-08/FIN-07: server status, withdrawal gate and review on another PC")]
    public async Task FIN08_TillScreenOnline()
    {
        await WithTill(async (db, owner, device, vm, worker, clock) =>
        {
            Assert.True(vm.Open(5000, Notes(5000))); Assert.Equal(1, await worker.PushPendingAsync());
            clock.Now = Now.AddHours(1);
            var view = new TillScreenViewModel(vm, () => true, () => Task.CompletedTask);
            await view.ReloadAsync(true);
            Assert.True(view.CanClose);
            view.WithdrawalsComplete = true;
            await view.BeginAsync(TillAction.Close);
            Assert.Contains("unknown", Assert.Single(view.PcRows));
            view.Amount = "5000"; view.Notes[0].Pieces = "1"; view.Review();
            Assert.Contains("unknown", view.Confirmation);
            Assert.Contains("Variance  Rs 0", view.Confirmation);
            await view.ConfirmAsync();
            Assert.Equal(1, await worker.PushPendingAsync());
            using var c = Context(db);
            c.Devices.ExecuteUpdate(d => d.SetProperty(x => x.IsMainTillPc, false));
            await view.ReloadAsync(true);
            Assert.False(view.CanOpen);
            Assert.DoesNotContain("ESTIMATE", view.ResultText);
            Assert.Contains("5,000", view.ResultText);
            Assert.True(view.CanApprove);
            view.ApproveCommand.Execute(null); await view.ConfirmAsync();
            Assert.Equal(1, await worker.PushPendingAsync());
            Assert.False(view.CanApprove);
        });
    }
}
