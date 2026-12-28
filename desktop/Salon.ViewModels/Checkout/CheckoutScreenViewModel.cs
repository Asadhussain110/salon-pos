using System.Globalization;
using System.Windows.Input;
using Salon.Core;
using Salon.Services.Auth;
using Salon.Services.Checkout;

namespace Salon.ViewModels;

public sealed record CheckoutHardware(CheckoutSaveService Save, ReceiptActions Receipts, CheckoutBarcode Barcode,
    Func<bool> Thermal, Func<bool> WindowsPrinter, DrawerService? Drawer, Action<Guid, Guid, bool> Print,
    Action<Guid, Guid, BillShareChannel> Share, Action<string> OpenLink);

public sealed partial class CheckoutScreenViewModel : WindowViewModel
{
    private readonly AppComposition _app;
    private readonly StaffActor _actor;
    private readonly CheckoutHardware _hardware;
    private readonly CartViewModel _cart = new();
    private readonly CatalogueViewModel _catalogue;
    private readonly CheckoutPaymentViewModel _payment;
    private CustomerLookupViewModel _customer;
    private CheckoutSaveResult? _saved;
    private bool _saving;
    public CheckoutScreenViewModel(AppComposition app, StaffActor actor, CheckoutHardware hardware)
    {
        _app = app; _actor = actor; _hardware = hardware;
        _catalogue = new(new LocalCheckoutCatalogue(app.Database));
        _payment = new(_cart, new LocalCreditLookup(app.Database).Find, new LocalTaxSettings(app.Database).Read);
        _customer = NewCustomer();
        Recent = new(actor, () => Writable, () => hardware.Receipts.Recent(actor.StaffId),
            () => app.ReadStaff().Where(staff => staff.Role is "owner" or "manager").ToArray(),
            hardware.WindowsPrinter, hardware.Thermal, (id, thermal) => hardware.Print(id, actor.StaffId, thermal),
            (id, channel) => hardware.Share(id, actor.StaffId, channel),
            async (id, reason, prompt) =>
            {
                await hardware.Receipts.VoidAsync(id, actor.StaffId, reason, prompt);
                if (_saved?.BillId == id) { _voided = id; Update(nameof(ShowShare)); }
            },
            () => hardware.Drawer?.Available == true, OpenElevatedDrawerAsync, () => _app.BillAccess.Saved);
        Shortcuts = new(value => FocusRequested?.Invoke(value), async () => await SaveAsync(),
            () => CancelRequested?.Invoke(), () => CanEdit);
    }

    public event Action<CheckoutTarget>? FocusRequested;
    public event Action? CancelRequested;
    public CheckoutShortcuts Shortcuts { get; }
    public RecentBillsViewModel Recent { get; }

    private async Task OpenElevatedDrawerAsync(Guid manager, string pin)
    {
        var elevation = _app.Elevation ?? throw new PinElevationException();
        await elevation.RunElevatedAsync(_actor.StaffId, ElevatedAction.ManualDrawerOpen, manager, pin, approved =>
        {
            if (!Writable || _hardware.Drawer?.OpenManually(approved.StaffId) != true)
                throw new CheckoutSaveException("Drawer could not be opened.");
            return Task.FromResult(true);
        });
    }
    private ShellRoute Route => ShellRoute.Resolve(true, true, true, _app.Licenses.Current);
    public bool CanStartNext => IsSaved && Writable;
    public bool Writable => Route.CanStartBill;
    private bool CanFinish => Route.Screen == ShellScreen.Checkout;
    public bool HasOpenBill { get; private set; }
    public bool CanEdit => (HasOpenBill ? CanFinish : Writable) && _saved is null && !_saving;
    public bool IsSaved => _saved is not null;
    public bool ShowBarcode => CanEdit && _hardware.Barcode.Enabled;
    public string? Message { get; private set; }
    public string? SavedMessage => _saved is { } bill ? $"Saved {bill.BillNo} · {MoneyFormatter.Format(bill.Total)}" : null;
    public string CatalogueStatus => _catalogue.Status switch
    {
        ViewStatus.Loading => "Loading catalogue…",
        ViewStatus.Empty => "No active items match.",
        _ => _catalogue.ErrorMessage ?? "",
    };
    public string Search { get => _catalogue.Search; set { _catalogue.SetSearch(value); Update(nameof(Categories)); Update(nameof(Items)); Update(nameof(CatalogueStatus)); } }
    public IReadOnlyList<CatalogueCategory> Categories => _catalogue.Categories;
    public CatalogueCategory? Category { get; set; }
    public IEnumerable<SaleItem> Items => _catalogue.Categories.Where(c => Category is null || c.Id == Category.Id)
        .SelectMany(c => c.Services.Select(s => new SaleItem(s.Name, s.Price, () => _cart.AddService(s.Id, s.Name, s.Price))))
        .Concat(_catalogue.Products.Select(p => new SaleItem(p.Name, p.SalePrice, () => _cart.AddProduct(p.Id, p.Name, p.SalePrice))))
        .Concat(_catalogue.Packages.Select(p => new SaleItem(p.Name, p.Price, () => _cart.AddPackage(p))));
    public SaleItem? SelectedItem { get; set; }
    public CartLine? Line { get; set; }
    public IReadOnlyList<CartLine> Lines => _cart.Snapshot.Lines;
    public IReadOnlyList<CheckoutStaff> Helpers { get; private set; } = [];
    public CheckoutStaff? Helper { get; set; }
    public static IReadOnlyList<DiscountType> Discounts { get; } = Enum.GetValues<DiscountType>();
    public DiscountType Discount { get; set; }
    public string DiscountValue { get; set; } = "";
    public string Quantity { get; set; } = "1";
    public string CustomerSearch { get; set; } = "";
    public string CustomerName { get; set; } = "";
    public string CustomerPhone { get; set; } = "";
    public CustomerSummary? CustomerChoice { get; set; }
    public string CurrentCustomer => _customer.Selected?.FullName ?? "Walk-in";
    public IReadOnlyList<CustomerSummary> Customers => _customer.Results;
    public static IReadOnlyList<string> Methods { get; } = ["cash", "easypaisa", "jazzcash", "bank_transfer", "other", "credit"];
    public string PaymentMethod { get; set; } = "cash";
    public string PaymentAmount { get; set; } = "";
    public string PaymentReference { get; set; } = "";
    public string Tendered { get; set; } = "";
    public string Total => _payment.BillTotalDisplay;
    public string Change => _payment.ChangeDisplay;
    public string? PaymentNotice => _payment.PaymentNotice;
    public string? CreditBalance => _payment.ResultingCreditBalanceDisplay;
    public IEnumerable<string> Payments => _payment.Payments.Select(p => $"{p.Method} · {MoneyFormatter.Format(p.Amount)}");

    public ICommand PickCategory => Command(() => Update(nameof(Items)));
    public ICommand Reload => AsyncCommand(LoadAsync);
    public ICommand Add => Edit(() => (SelectedItem ?? throw new BillValidationException("Select an item.")).Add());
    public ICommand Remove => AsyncCommand(async () =>
    {
        if (!CanEdit) return;
        Perform(() => _cart.Remove(LineId()));
        if (Lines.Count == 0) await EndBillAsync();
    });
    public ICommand SetQuantity => Edit(() => _cart.ChangeQuantity(LineId(), Number(Quantity)));
    public ICommand Assign => Edit(() => _cart.AssignHelper(LineId(),
        Helper?.Id ?? throw new BillValidationException("Select a helper.")));
    public ICommand LineDiscount => Edit(() => _cart.SetLineDiscount(LineId(), Discount, DiscountAmount(), _actor.Role));
    public ICommand BillDiscount => Edit(() => _cart.SetBillDiscount(Discount, DiscountAmount(), _actor.Role));
    public ICommand FindCustomer => Edit(() => { _customer.Search(CustomerSearch); Message = Customers.Count == 0 ? "No customers found." : null; });
    public ICommand PickCustomer => Edit(() => _customer.Select(CustomerChoice?.Id ?? throw new BillValidationException("Select a customer.")));
    public ICommand CreateCustomer => Edit(() =>
    {
        if (!Writable) throw new CheckoutSaveException("Creating customers requires a writable licence.");
        _customer.CreateOrGet(CustomerName, CustomerPhone);
    });
    public ICommand WalkIn => Edit(ResetCustomer);
    public ICommand AddPayment => Edit(() => _payment.SetPayments(_payment.Payments.Append(
        new PaymentLine(PaymentMethod, Number(PaymentAmount), PaymentReference))));
    public ICommand ClearPayments => Edit(() => _payment.SetPayments([]));
    public ICommand SetTendered => Edit(() => _payment.SetCashTendered(Number(Tendered)));
    public ICommand NewBill => Command(() => Perform(() => { if (Writable && IsSaved) { _saved = null; _cart.Clear(); ResetCustomer(); } }));

    public CreateProductViewModel? Barcode(string value)
    {
        CreateProductViewModel? create = null;
        if (ShowBarcode)
            Perform(() => (create, Message) = _hardware.Barcode.Scan(_cart, _actor.StaffId,
                value, () => Writable && CanEdit, _app.Clock));
        return create;
    }

    public bool SaveProduct(CreateProductViewModel form)
    {
        var saved = false;
        Perform(() => saved = form.TrySave());
        return saved;
    }

    public async Task LoadAsync()
    {
        var branch = _app.Device?.BranchId ?? throw new CheckoutSaveException("Finish setup before checkout.");
        Helpers = new LocalCheckoutStaff(_app.Database).ActiveForBranch(branch);
        _cart.SetStaffDirectory(Helpers);
        var tax = new LocalTaxSettings(_app.Database).Read();
        if (tax.IsValid) _cart.SetTaxRate(tax.RatePct);
        await _catalogue.LoadAsync();
        CheckTillAccess();
        Update();
    }

    private async Task SaveAsync()
    {
        if (!CanEdit) return;
        _saving = true;
        Refresh();
        try
        {
            await _app.Licenses.RefreshAsync(default);
            Perform(() =>
            {
                if (!CanFinish || (!HasOpenBill && !Writable))
                    throw new CheckoutSaveException("Saving bills is unavailable in this licence state.");
                _customer.RefreshSelection();
                _hardware.Barcode.RefreshProductIds(_cart);
                _saved = _hardware.Save.Save(_payment, _actor.StaffId);
                Message = _saved.DrawerFailed ? "Bill saved. The drawer did not open." : null;
            });
            if (_saved is not null) await EndBillAsync();
        }
        catch (Exception error) { ShowError(error); }
        finally { _saving = false; Update(); Refresh(); }
    }

    public void Refresh()
    {
        foreach (var property in new[] { nameof(CanEdit), nameof(CanStartNext), nameof(ShowBarcode), nameof(ShowThermal), nameof(ShowPrint),
            nameof(ShowShare), nameof(ShowDrawer) }) Update(property);
        ((CheckoutCommand)Shortcuts.Save).Refresh();
        Recent.Refresh();
        CashTill?.CheckWriteAccess();
        Money?.RefreshAccess();
    }

    private ICommand Edit(Action action) => Command(() => { if (CanEdit) Perform(action); });
    private void Perform(Action action)
    {
        Message = null;
        try
        {
            action();
            if (!HasOpenBill && _saved is null && _cart.Snapshot.Lines.Count > 0)
            {
                _app.Licenses.BillOpened();
                HasOpenBill = true;
            }
        }
        catch (Exception error) { ShowError(error); }
        Update(); Refresh();
    }
    public async Task DiscardAsync()
    {
        if (!HasOpenBill || _saving) return;
        _cart.Clear();
        ResetCustomer();
        await EndBillAsync();
    }
    private async Task EndBillAsync()
    {
        if (!HasOpenBill) return;
        var saving = _saving;
        _saving = true;
        HasOpenBill = false;
        Refresh();
        try { await _app.Licenses.BillFinishedAndQueuedAsync(default); }
        catch (Exception error) { ShowError(error); }
        finally { _saving = saving; Update(); Refresh(); }
    }
    private void ShowError(Exception error) => Message = error switch
    {
        CheckoutSaveException { Blockers.Count: > 0 } failure => string.Join(" ", failure.Blockers),
        CheckoutSaveException or BillValidationException or CustomerWriteException or PinElevationException => error.Message,
        _ => "Operation unavailable. Try again.",
    };
    private Guid LineId() => Line?.LineId ?? throw new BillValidationException("Select a cart line.");
    private static decimal Number(string value) => decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var number)
        ? number : throw new BillValidationException("Enter a valid number.");
    private decimal DiscountAmount() => Discount == DiscountType.None ? 0 : Number(DiscountValue);
    private CustomerLookupViewModel NewCustomer() => new(new LocalCustomerDirectory(_app.Database, _app.Clock), _cart, _actor.StaffId, _app.Device?.DeviceId);
    private void ResetCustomer() { _customer = NewCustomer(); _cart.SetCustomer(null); }

    public sealed record SaleItem(string Name, decimal Price, Action Add)
    {
        public string Display => $"{Name} · {MoneyFormatter.Format(Price)}";
    }
}
