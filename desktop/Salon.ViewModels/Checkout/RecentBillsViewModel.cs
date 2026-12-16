using System.Windows.Input;
using Salon.Core;
using Salon.Services.Auth;

namespace Salon.ViewModels;

public sealed class RecentBillsViewModel(StaffActor actor, Func<bool> writable, Func<IReadOnlyList<RecentBill>> load,
    Func<IReadOnlyList<StaffActor>> approvers, Func<bool> windowsPrinter, Func<bool> thermalPrinter,
    Action<Guid, bool> print, Action<Guid, BillShareChannel> share,
    Func<Guid, string, Func<(Guid Manager, string Pin)?>?, Task> voidBill,
    Func<bool>? drawerAvailable = null, Func<Guid, string, Task>? openDrawer = null,
    Func<bool>? savedAllowed = null) : WindowViewModel
{
    private BillRow? _selected;
    private Func<string, Task>? _confirm;
    private bool _busy;
    public IReadOnlyList<BillRow> Bills { get; private set; } = [];
    public BillRow? Selected { get => _selected; set { _selected = value; Refresh(); } }
    public string Message { get; private set; } = "Load recent bills to start.";
    public string? Confirmation { get; private set; }
    public string ConfirmReason { get; set; } = "";
    public StaffActor? Approver { get; set; }
    public IReadOnlyList<StaffActor> Approvers { get; private set; } = [];
    public bool NeedsManager => IsConfirming && actor.Role == "helper";
    public bool NeedsReason { get; private set; }
    public bool IsConfirming => _confirm is not null;
    private bool CanAct => writable() && !_busy && !IsConfirming;
    private bool CanRead => savedAllowed?.Invoke() ?? writable();
    private bool CanReprint => CanRead && !_busy && !IsConfirming;
    public bool ShowPrint => CanReprint && Selected is not null && windowsPrinter();
    public bool ShowThermal => CanReprint && Selected is not null && thermalPrinter();
    public bool ShowShare => CanReprint && Selected?.Status == "completed";
    public bool ShowDirectVoid => CheckoutPermissions.CanVoidDirectly(actor.Role, CanAct, Selected?.Status);
    public bool ShowManagerVoid => CheckoutPermissions.CanRequestVoid(actor.Role, CanAct, Selected?.Status);
    public bool ShowDrawerApproval => CanAct && actor.Role == "helper" && drawerAvailable?.Invoke() == true;

    public ICommand Load => Command(() => Run(Read));
    public ICommand Print => Command(() => Run(() => { if (ShowPrint && Selected is { } bill) print(bill.BillId, false); }));
    public ICommand PrintThermal => Command(() => Run(() => { if (ShowThermal && Selected is { } bill) print(bill.BillId, true); }));
    public ICommand WhatsApp => Share(BillShareChannel.WhatsApp);
    public ICommand Email => Share(BillShareChannel.Email);
    public ICommand Cancel => Command(CancelConfirmation);
    public ICommand RequestVoid => Command(() => Run(() =>
    {
        if ((!ShowDirectVoid && !ShowManagerVoid) || Selected is not { } bill) return;
        BeginConfirmation($"Void {bill.BillNo}? {ReceiptActions.VoidConfirmation}", true, pin =>
            voidBill(bill.BillId, ConfirmReason, actor.Role == "helper" ? () => Credential(pin) : null));
    }));
    public ICommand RequestDrawer => Command(() => Run(() =>
    {
        if (!ShowDrawerApproval || openDrawer is null) return;
        BeginConfirmation("Open the cash drawer?", false, pin =>
            Credential(pin) is { } credential ? openDrawer(credential.Manager, credential.Pin)
                : throw new PinElevationException());
    }));

    public async Task ConfirmAsync(string pin)
    {
        if (_busy || _confirm is not { } action || !writable()) return;
        _busy = true;
        try { await action(pin); Message = NeedsReason ? "Bill voided." : "Drawer opened."; if (NeedsReason) Read(); }
        catch (Exception error) { Fail(error); }
        finally { _busy = false; CancelConfirmation(); }
    }

    public void Refresh()
    {
        if (!CanRead && Bills.Count != 0) { Bills = []; _selected = null; Update(); }
        foreach (var property in new[] { nameof(ShowPrint), nameof(ShowThermal), nameof(ShowShare),
            nameof(ShowDirectVoid), nameof(ShowManagerVoid), nameof(ShowDrawerApproval) }) Update(property);
        if (IsConfirming && !writable() && !_busy) CancelConfirmation();
    }

    private void Read()
    {
        if (!CanRead) { Bills = []; _selected = null; return; }
        var id = Selected?.BillId;
        Bills = load().Select(row => new BillRow(row)).ToArray();
        _selected = Bills.FirstOrDefault(bill => bill.BillId == id);
        if (Bills.Count == 0) Message = "No bills in the last 24 hours.";
    }

    private void BeginConfirmation(string text, bool needsReason, Func<string, Task> action)
    {
        Approvers = actor.Role == "helper" ? approvers() : [];
        Confirmation = text;
        NeedsReason = needsReason;
        _confirm = action;
    }

    private void CancelConfirmation()
    {
        if (_busy) return;
        _confirm = null;
        ConfirmReason = "";
        Approver = null;
        Update();
    }

    private (Guid Manager, string Pin)? Credential(string pin) =>
        Approver is { } staff && Approvers.Contains(staff) ? (staff.StaffId, pin) : null;

    private ICommand Share(BillShareChannel channel) => Command(() => Run(() =>
    {
        if (ShowShare && Selected is { } bill) share(bill.BillId, channel);
    }));

    private void Run(Action action)
    {
        if (_busy) return;
        Message = "";
        try { action(); }
        catch (Exception error) { Fail(error); }
        Update();
    }

    private void Fail(Exception error) => Message = error is CheckoutSaveException or PinElevationException
        ? error.Message : "Recent bill activity is unavailable. Try again.";

    public sealed record BillRow(RecentBill Bill)
    {
        public Guid BillId => Bill.BillId;
        public string BillNo => Bill.BillNo;
        public string Status => Bill.Status;
        public string DateDisplay => Karachi(Bill.CreatedAt);
        public string TotalDisplay => MoneyFormatter.Format(Bill.Total);
    }
}
