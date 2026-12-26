using System.Globalization;
using Salon.Core;
using System.Windows.Input;

namespace Salon.ViewModels;

public enum TillAction { Open, TopUp, Withdraw, Close, Approve, Complete }

public sealed class TillPieces(decimal value, Action changed)
{
    public decimal Value => value;
    public string Label => $"Rs {MoneyFormatter.Format(Value)}";
    public string Pieces { get => field; set { field = value; changed(); } } = "";
    internal int Count => Pieces.Length == 0 ? 0 :
        int.TryParse(Pieces, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1;
}

public sealed class TillScreenViewModel : WindowViewModel
{
    private readonly TillViewModel _service;
    private readonly Func<bool> _writable;
    private readonly Func<Task> _refreshLicense;
    private readonly CancellationTokenSource _lifetime = new();
    private Guid? _session, _resultId;
    private TillAction? _action;
    private record Submission(TillAction Action, Guid? Id, decimal Amount, int[] Notes, string Reason);
    private Submission? _review;
    private bool _main, _pausedClose;

    public TillScreenViewModel(TillViewModel service, Func<bool> writable, Func<Task> refreshLicense)
    {
        _service = service; _writable = writable; _refreshLicense = refreshLicense;
        Notes = NewNotes();
    }

    public ICommand OpenCommand => AsyncCommand(() => BeginAsync(TillAction.Open));
    public ICommand TopUpCommand => AsyncCommand(() => BeginAsync(TillAction.TopUp));
    public ICommand WithdrawCommand => AsyncCommand(() => BeginAsync(TillAction.Withdraw));
    public ICommand CloseCommand => AsyncCommand(() => BeginAsync(TillAction.Close));
    public ICommand ApproveCommand => AsyncCommand(() => BeginAsync(TillAction.Approve));

    public bool Loaded { get; private set; }
    public bool Online { get; private set; } = true;
    public bool Busy { get; private set; }
    public bool Ready => !Busy && !_lifetime.IsCancellationRequested;
    public bool Editing => _action != null && !Confirming;
    public bool Confirming => _review != null;
    public bool Browsing => !Editing && !Confirming;
    public bool Opening => _action == TillAction.Open;
    public bool Closing => _action == TillAction.Close;
    public bool Counting => _action is TillAction.Open or TillAction.Close or TillAction.TopUp;
    private bool Write => Ready && Loaded && _writable();
    public bool CanOpen => Write && _main && _session == null;
    public bool CanWithdraw => Write && _session != null;
    public bool CanClose => CanWithdraw && _main;
    public bool CanComplete => Write && Online && _main && _pausedClose && Selected != null;
    public bool CanApprove => Write && Selected is { Approved: false } row && _resultId == row.Id;
    public bool WithdrawalsComplete { get => field; set { field = value; Update(nameof(WithdrawalsComplete)); } }
    public string Amount { get; set; } = "";
    public string Reason { get; set; } = "";
    public string Status { get; private set; } = "";
    public string? Error { get; private set; }
    public string? Confirmation { get; private set; }
    public string? Heading { get; private set; }
    public string? ResultText { get; private set; }
    public int AlertCount { get; private set; }
    public string? Alert => AlertCount == 0 ? null : $"Late records in {AlertCount} closed session(s). Review the updated variance in history.";
    public IReadOnlyList<string> PcRows { get; private set; } = [];
    public IReadOnlyList<TillHistory> History { get; private set; } = [];
    public bool NoHistory => History.Count == 0;
    public TillHistory? Selected { get; private set; }
    public TillPieces[] Notes { get; private set; }
    private TillPieces[] NewNotes() => Denominations.Denoms.Select(d => new TillPieces(d, () => Update(nameof(NoteTotal)))).ToArray();
    private static string Rs(decimal amount) => "Rs " + MoneyFormatter.Format(amount);
    public string NoteTotal => Notes.Any(n => n.Count < 0) ? "Enter whole counts." :
        "Counted  " + Rs(Denominations.Total(Notes.Select(n => n.Count).ToArray()));

    internal void CheckWriteAccess()
    {
        if (!_writable() && !Browsing) Cancel();
        foreach (var name in new[] { nameof(CanOpen), nameof(CanWithdraw), nameof(CanClose), nameof(CanComplete), nameof(CanApprove) }) Update(name);
    }

    internal void RefreshAlerts()
    {
        AlertCount = _service.OwnerAlerts.Count;
        Update(nameof(Alert));
    }

    internal void EndSession()
    {
        _lifetime.Cancel();
        Loaded = false; History = []; Selected = null; Status = ""; ResultText = Error = null;
        AlertCount = 0; Cancel();
    }

    public void Cancel()
    {
        _action = null; _review = null; Heading = Confirmation = null; Amount = Reason = "";
        Notes = NewNotes(); PcRows = []; WithdrawalsComplete = false;
        Update();
    }

    private async Task Run(Func<Task> work)
    {
        if (!Ready) return;
        Busy = true; Error = null; Update();
        try { await work(); }
        catch (Exception) { Error = "Till unavailable. Refresh or use offline estimates."; }
        finally
        {
            Busy = false;
            if (_lifetime.IsCancellationRequested) EndSession();
            else Update();
        }
    }

    public Task ReloadAsync(bool online) => Browsing ? Run(() => Load(online, Selected?.Id)) : Task.CompletedTask;

    private async Task Load(bool online, Guid? selected)
    {
        Loaded = false; Online = online; _resultId = null; ResultText = null; Status = "";
        var (main, pending, dead, history) = _service.Overview();
        _main = main; History = history;
        Selected = history.FirstOrDefault(s => s.Id == selected) ?? history.FirstOrDefault();
        RefreshAlerts();
        var live = online && !pending;
        if (!await _service.RefreshAsync(live, _lifetime.Token) || _service.State is not { } state)
        {
            Status = "Unable to refresh. Retry online or choose offline estimates.";
            Error = _service.Error; return;
        }
        if (_session != state.SessionId) WithdrawalsComplete = false;
        Loaded = true; _session = state.SessionId;
        var mode = !online ? "Offline · ESTIMATE" : pending ? "Sync pending · ESTIMATE" : "Online";
        Status = mode + (_main ? " · Main till PC" : " · Secondary PC — open and close on the main till PC. Record top-ups and withdrawals here.") + "\n" +
            (state.Expected is decimal expected ? "Expected cash  " + Rs(expected) :
                "No open session" + (state.Prefill is decimal last ? " · Last count  " + Rs(last) : "")) +
            (state.OpenedAt is { } opened ? $"\nOpen since {Karachi(opened)}\nOpening cash  {Rs(state.Opening)}\nTop-ups  {Rs(state.TopUps)}\nWithdrawals  {Rs(state.Withdrawals)}" : "") +
            (_service.SupersededOpening(_session ?? history.FirstOrDefault()?.Id)
                ? "\nAnother PC opened first. This PC's opening count was not used. Check the drawer and any unsent close." : "") +
            (dead > 0 ? $"\nFailed money records on this PC: {dead}. Resolve sync errors before closing." : "") +
            (state.Overdue ? "\nOpen for over 24 hours. Review this session." : "") +
            string.Concat(state.NonCash.Select(x => $"\n{x.Key}  {Rs(x.Value)}  (outside drawer)"));
        if (Selected != null) await ReadResult(Selected);
    }

    public Task SelectAsync(TillHistory row) => Browsing && History.Contains(row)
        ? Run(() => ReadResult(row)) : Task.CompletedTask;

    private async Task ReadResult(TillHistory row)
    {
        Selected = row; _pausedClose = false; _resultId = null; ResultText = null;
        if (!await _service.LoadResultAsync(row.Id, Online, _lifetime.Token) || _service.Result is not { } result)
        { ResultText = _service.Error ?? "Result unavailable."; return; }
        ResultText = (result.IsSnapshot ? "ESTIMATE · " : "Server result · ") +
            (result.Late ? "Late records · " : "") + (row.Approved ? "Approved" : "Awaiting approval") +
            $"\nExpected  {Rs(result.Expected)}     Counted  {Rs(result.Counted)}\nVariance  {Rs(result.Variance)}";
        _pausedClose = _service.PausedClose;
        if (_service.Error == null) _resultId = row.Id;
        else Error = _service.Error;
    }

    public Task BeginAsync(TillAction action)
    {
        if (!Browsing || !(action switch
        {
            TillAction.Open => CanOpen, TillAction.Close => CanClose && WithdrawalsComplete,
            TillAction.TopUp or TillAction.Withdraw => CanWithdraw, TillAction.Complete => CanComplete, TillAction.Approve => CanApprove, _ => false
        })) return Task.CompletedTask;
        return Run(async () =>
        {
            if (action == TillAction.Close)
            {
                if (!await _service.PrepareCloseAsync(_session!.Value, WithdrawalsComplete, _lifetime.Token, Online))
                { Error = _service.Error; return; }
                PcRows = Online ? _service.Pcs.Select(p => $"{p.Prefix} · " +
                    (p.Pending is int n ? $"{n} records not synced at last report" : "unknown")).ToArray() : ["unknown, this PC is offline"];
            }
            if (!_writable()) return;
            _action = action;
            Heading = action switch
            {
                TillAction.Complete => "Complete paused close",
                TillAction.Open => "Open till", TillAction.TopUp => "Add owner cash",
                TillAction.Withdraw => "Owner withdrawal", TillAction.Approve => "Approve count",
                _ => $"Close till · {(Online ? "Expected" : "ESTIMATE")}  {Rs(_service.ExpectedBeforeCount!.Value)}"
            };
            if (Opening) Amount = _service.State?.Prefill?.ToString("0.##", CultureInfo.InvariantCulture) ?? "";
            if (action == TillAction.Complete)
            {
                _review = new(action, Selected!.Id, 0, [], "");
                Confirmation = $"Complete this close under your sign-in?\n{Selected.Label}\n{ResultText}";
            }
            if (action == TillAction.Approve)
            {
                _review = new(action, _resultId, 0, [], "");
                Confirmation = $"Approve this locked count?\n{Selected!.Label}\n{ResultText}";
            }
        });
    }

    public void Review()
    {
        if (!Editing || !Write) return;
        Error = null;
        var expected = Closing ? _service.ExpectedBeforeCount : null;
        var notes = Notes.Select(n => n.Count).ToArray();
        if (!decimal.TryParse(Amount, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
            || amount >= 10000000000m || BillMath.Round2(amount) != amount ||
            (amount == 0 && _action is TillAction.Withdraw or TillAction.TopUp))
            Error = "Enter a valid rupee amount without commas.";
        else if (Counting && (notes.Any(n => n < 0) || !Denominations.Matches(amount, notes)))
            Error = "The denomination total must match the amount.";
        else if (Closing && expected == null)
        { Cancel(); Error = "Access or count changed. Refresh the till."; }
        else
        {
            _review = new(_action!.Value, _session, amount, notes, Reason);
            Confirmation = $"{Heading}\nConfirm {Rs(amount)}?" + (Closing ?
                $"\nVariance  {Rs(TillMath.Variance(amount, expected!.Value))}\nThis locks the count." +
                (string.IsNullOrEmpty(_service.SyncWarning) ? "" :
                "\nA sync warning will be recorded. " + _service.SyncWarning) : "");
        }
        Update();
    }

    public Task ConfirmAsync()
    {
        if (!Write || _review is not { } item) return Task.CompletedTask;
        return Run(async () =>
        {
            await _refreshLicense();
            if (_review != item || !_writable() || _lifetime.IsCancellationRequested)
            { Cancel(); Error = "Access changed. Refresh the till."; return; }
            var saved = item.Action switch
            {
                TillAction.Open => _service.Open(item.Amount, item.Notes, item.Reason),
                TillAction.TopUp => _service.TopUp(item.Id!.Value, item.Amount, item.Notes),
                TillAction.Withdraw => _service.Withdraw(item.Id!.Value, item.Amount),
                TillAction.Close => await _service.CloseAsync(item.Id!.Value, item.Amount, item.Notes, _lifetime.Token),
                TillAction.Complete => await _service.CompleteAsync(item.Id!.Value, _lifetime.Token),
                TillAction.Approve => _service.Approve(item.Id!.Value),
                _ => false
            };
            if (!saved)
            {
                Error = _service.Error;
                _review = null;
                if (item.Action is TillAction.Close or TillAction.Approve or TillAction.Complete) Cancel();
                return;
            }
            Cancel();
            await Load(Online, item.Action == TillAction.Open ? null : item.Id);
        });
    }
}
