using Salon.Core;
using Salon.ViewModels;

namespace Salon.Tests;

public sealed class CheckoutViewTests
{
    [Theory]
    [InlineData(false, false, false, LicenseState.Active, false, ShellScreen.Activation)]
    [InlineData(true, false, false, LicenseState.Active, false, ShellScreen.FinishSetup)]
    [InlineData(true, true, false, LicenseState.Active, false, ShellScreen.Login)]
    [InlineData(true, true, true, LicenseState.Active, false, ShellScreen.Checkout)]
    [InlineData(true, true, true, LicenseState.ReadOnly, false, ShellScreen.ReadOnlyCheckout)]
    [InlineData(true, true, true, LicenseState.Locked, false, ShellScreen.Locked)]
    [InlineData(true, false, false, LicenseState.Locked, false, ShellScreen.Locked)]
    [InlineData(true, true, true, LicenseState.Locked, true, ShellScreen.ClockRollback)]
    public void LIC03_UXX03_Route(bool activated, bool setup, bool signedIn, LicenseState state,
        bool rollback, ShellScreen expected)
    {
        var decision = new LicenseStateResult(state, state, false, rollback,
            state < LicenseState.ReadOnly && !rollback, state < LicenseState.ReadOnly && !rollback, null);
        var shell = ShellRoute.Resolve(activated, setup, signedIn, decision);
        Assert.Equal(expected, shell.Screen);
        Assert.Equal(expected == ShellScreen.Checkout, shell.CanStartBill);
        if (rollback) Assert.Equal("Fix the PC date/time", shell.Message);
    }

    [Fact]
    public void LIC05_OpenBillDefersCheckoutRestrictionWithoutAllowingNewBills()
    {
        var license = new LicenseStateResult(LicenseState.Locked, LicenseState.Grace, true, false, true, false, null);
        var route = ShellRoute.Resolve(true, true, true, license);
        Assert.Equal(ShellScreen.Checkout, route.Screen);
        Assert.False(route.CanStartBill);
    }

    [Fact]
    public void LIC03_MissingDecisionFailsClosed()
    {
        Assert.Equal(ShellScreen.Locked, ShellRoute.Resolve(true, true, true, null).Screen);
    }

    [Theory]
    [InlineData("F2", CheckoutTarget.Search)]
    [InlineData("F3", CheckoutTarget.Customer)]
    [InlineData("F4", CheckoutTarget.Payment)]
    [InlineData("F5", CheckoutTarget.Discount)]
    public void UXX03_ShortcutFocusesDesiredInput(string key, CheckoutTarget target)
    {
        CheckoutTarget? focused = null;
        var shortcuts = new CheckoutShortcuts(value => focused = value, () => { }, () => { }, () => true);
        Assert.True(shortcuts.TryExecute(key));
        Assert.Equal(target, focused);
    }

    [Fact]
    public void UXX03_SaveAndCancelRespectAvailability()
    {
        var writable = false;
        var saves = 0;
        var cancels = 0;
        var shortcuts = new CheckoutShortcuts(_ => { }, () => saves++, () => cancels++, () => writable);
        Assert.False(shortcuts.Save.CanExecute(null));
        shortcuts.Save.Execute(null);
        Assert.True(shortcuts.TryExecute("F9"));
        Assert.Equal(0, saves);
        writable = true;
        Assert.True(shortcuts.TryExecute("F9"));
        Assert.Equal(1, saves);
        Assert.True(shortcuts.TryExecute("Escape"));
        Assert.Equal(1, cancels);
        Assert.False(shortcuts.TryExecute("F1"));
    }

    [Fact(DisplayName = "BIL-20: the selected bill ID reaches reprint, share and void")]
    public async Task BIL20_SelectedBillIdReachesReceiptActions()
    {
        var helper = new Salon.Services.Auth.StaffActor(Guid.NewGuid(), "Helper", "helper");
        var manager = new Salon.Services.Auth.StaffActor(Guid.NewGuid(), "Manager", "manager");
        var at = new DateTimeOffset(2026, 12, 16, 20, 0, 0, TimeSpan.Zero);
        var latest = new RecentBill(Guid.NewGuid(), "D1-2", at, 123456m, "completed");
        var selected = new RecentBill(Guid.NewGuid(), "D1-1", at.AddMinutes(-1), 100m, "completed");
        var calls = new List<(string Action, Guid Bill)>();
        var writable = true;
        var view = new RecentBillsViewModel(helper, () => writable, () => [latest, selected],
            () => [manager], () => true, () => false,
            (id, _) => calls.Add(("print", id)), (id, _) => calls.Add(("share", id)),
            (id, reason, credential) =>
            {
                calls.Add((reason, id));
                Assert.Equal((manager.StaffId, "4351"), credential?.Invoke());
                return Task.CompletedTask;
            });

        view.Load.Execute(null);
        Assert.Equal("17/12/2026 01:00 AM", view.Bills[0].DateDisplay);
        view.Selected = view.Bills[1];
        view.Print.Execute(null);
        view.WhatsApp.Execute(null);
        Assert.False(view.ShowDirectVoid);
        Assert.True(view.ShowManagerVoid);
        view.RequestVoid.Execute(null);
        view.Selected = view.Bills[0];
        view.ConfirmReason = "void";
        view.Approver = manager;
        await view.ConfirmAsync("4351");
        await view.ConfirmAsync("4351");
        Assert.Equal(new[] { ("print", selected.BillId), ("share", selected.BillId), ("void", selected.BillId) }, calls);
        Assert.Null(view.Approver);
        Assert.False(view.IsConfirming);
        writable = false;
        view.Print.Execute(null);
        view.RequestVoid.Execute(null);
        Assert.False(view.IsConfirming);
        Assert.Equal(3, calls.Count);
    }

    [Theory]
    [InlineData("helper", false)]
    [InlineData("manager", true)]
    [InlineData("owner", true)]
    [InlineData("other", false)]
    public void BIL20_D9_DirectVoidRequiresPrivilegedRole(string role, bool expected)
    {
        Assert.Equal(expected, CheckoutPermissions.CanVoidDirectly(role, true, "completed"));
        Assert.False(CheckoutPermissions.CanVoidDirectly(role, false, "completed"));
        Assert.False(CheckoutPermissions.CanVoidDirectly(role, true, "void"));
        Assert.Equal(role == "helper", CheckoutPermissions.CanRequestVoid(role, true, "completed"));
    }
}
