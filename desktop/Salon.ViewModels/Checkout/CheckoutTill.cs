using Salon.Sync;

namespace Salon.ViewModels;

public sealed partial class CheckoutScreenViewModel
{
    private bool _signedOut;
    private (string Role, bool Main)? _access;
    private SyncActivitySnapshot? _seen;
    public TillScreenViewModel? CashTill { get; private set; }
    public bool ShowTill => CashTill != null;
    public string TillHeader => CashTill?.AlertCount is > 0 and var count ? $"Till ({count} late)" : "Till";

    internal void EndSession()
    {
        _signedOut = true;
        CheckTillAccess();
    }

    private void CheckTillAccess()
    {
        var access = _signedOut ? null : _app.TillAccess(_actor.StaffId);
        if (_access == access) return;
        CashTill?.EndSession();
        CashTill = null;
        _access = access;
        if (access != null)
        {
            TillScreenViewModel? current = null;
            current = _app.CreateTill(_actor.StaffId, () => !_signedOut && !HasOpenBill && ReferenceEquals(CashTill, current));
            CashTill = current;
            CashTill.RefreshAlerts();
        }
        _seen = null;
        Update(nameof(CashTill)); Update(nameof(ShowTill)); Update(nameof(TillHeader));
    }

    // Sample completed work on the shell dispatcher, outside the sync worker's SQLite gate.
    internal async Task RefreshTillAsync()
    {
        CheckTillAccess();
        var activity = _app.TillActivity;
        if (CashTill is not { Busy: false } screen || _seen == activity) return;
        screen.RefreshAlerts();
        Update(nameof(TillHeader));
        if (screen.Editing || screen.Confirming) return;
        _seen = activity;
        if (screen.Loaded) await screen.ReloadAsync(screen.Online);
    }
}
