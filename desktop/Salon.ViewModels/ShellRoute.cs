using Salon.Core;
using System.Windows.Input;

namespace Salon.ViewModels;

public enum ShellScreen { Activation, FinishSetup, Login, Checkout, ReadOnlyCheckout, Locked, ClockRollback }

internal readonly record struct BillAccess(bool Saved, bool Writable)
{
    public static BillAccess For(LicenseStateResult? state)
    {
        if (state is null || state.IsClockRollback || state.ComputedState == LicenseState.Locked ||
            state.EffectiveState == LicenseState.Locked) return default;
        return new(true, state.IsCheckoutAllowed && state.IsNewBusinessWriteAllowed &&
            state.ComputedState < LicenseState.Grace && state.EffectiveState < LicenseState.Grace);
    }
}

public sealed record ShellRoute(ShellScreen Screen, string? Message = null, bool FinishOnly = false)
{
    public bool CanStartBill => Screen == ShellScreen.Checkout && !FinishOnly;

    public static ShellRoute Resolve(bool activated, bool setup, bool signedIn, LicenseStateResult? license)
    {
        if (!activated) return new(ShellScreen.Activation);
        if (license?.IsClockRollback == true) return new(ShellScreen.ClockRollback, "Fix the PC date/time");
        if (license is null || license.EffectiveState == LicenseState.Locked)
            return new(ShellScreen.Locked, "Licence locked. Refresh the licence to continue.");
        var writable = BillAccess.For(license).Writable;
        if (!setup) return writable
            ? new(ShellScreen.FinishSetup, "This PC needs branch and till setup.") : new(ShellScreen.Locked, "A writable licence is required to finish setup.");
        if (!signedIn) return new(ShellScreen.Login);
        if (writable) return new(ShellScreen.Checkout);
        if (license.IsCheckoutAllowed && license.EffectiveState < license.ComputedState)
            return new(ShellScreen.Checkout, "Finish the open bill before starting another.", FinishOnly: true);
        return new(ShellScreen.ReadOnlyCheckout, "Read-only licence. New bills are unavailable.");
    }
}

public enum CheckoutTarget { Search, Customer, Payment, Discount }

public sealed class CheckoutShortcuts
{
    private readonly IReadOnlyDictionary<string, ICommand> _keys;
    public ICommand Save { get; }

    public CheckoutShortcuts(Action<CheckoutTarget> focus, Action save, Action cancel, Func<bool> canSave)
    {
        Save = new CheckoutCommand(save, canSave);
        _keys = new Dictionary<string, ICommand>(StringComparer.OrdinalIgnoreCase)
        {
            ["F2"] = new CheckoutCommand(() => focus(CheckoutTarget.Search)),
            ["F3"] = new CheckoutCommand(() => focus(CheckoutTarget.Customer)),
            ["F4"] = new CheckoutCommand(() => focus(CheckoutTarget.Payment)),
            ["F5"] = new CheckoutCommand(() => focus(CheckoutTarget.Discount)),
            ["F9"] = Save,
            ["Escape"] = new CheckoutCommand(cancel),
        };
    }

    public bool TryExecute(string key)
    {
        if (!_keys.TryGetValue(key, out var command)) return false;
        command.Execute(null);
        return true;
    }
}

internal sealed class CheckoutCommand(Action execute, Func<bool>? enabled = null) : ICommand
{
    public event EventHandler? CanExecuteChanged;
    public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    public bool CanExecute(object? parameter) => enabled?.Invoke() ?? true;
    public void Execute(object? parameter)
    {
        if (CanExecute(parameter)) execute();
    }
}

public static class CheckoutPermissions
{
    public static bool CanVoidDirectly(string role, bool writable, string? status) =>
        writable && status == "completed" && role is "manager" or "owner";

    public static bool CanRequestVoid(string role, bool writable, string? status) =>
        writable && status == "completed" && role == "helper";
}
