using System.Net;
using Salon.Core;
using Salon.Services.Checkout;
namespace Salon.ViewModels;
public sealed record CartLine(Guid LineId, string ItemType, Guid? ServiceId, Guid? ProductId, Guid? PackageId,
    string Description, decimal Quantity, decimal UnitPrice, DiscountType DiscountType, decimal DiscountValue,
    decimal DiscountAmount, decimal LineTotal, Guid? StaffId = null)
{
    public string? ProductBarcode { get; init; }
    public string DescriptionHtml => WebUtility.HtmlEncode(Description); public string LineTotalDisplay => MoneyFormatter.Format(LineTotal);
}
public sealed record CartSnapshot(IReadOnlyList<CartLine> Lines, decimal Subtotal,
    DiscountType BillDiscountType, decimal BillDiscountValue, decimal BillDiscountAmount, decimal Total,
    Guid? CustomerId = null, decimal TaxRatePct = 0m, decimal TaxAmount = 0m, Guid CheckoutId = default)
{
    public CartSnapshot(IReadOnlyList<CartLine> lines, decimal subtotal)
        : this(lines, subtotal, DiscountType.None, 0m, 0m, subtotal) { }
    public static readonly CartSnapshot Empty = new([], 0m);
    public string SubtotalDisplay => MoneyFormatter.Format(Subtotal);
    public string TotalDisplay => MoneyFormatter.Format(Total);
    public string TaxAmountDisplay => MoneyFormatter.Format(TaxAmount);
    /// <summary>D5: a zero-total bill has no payment rows.</summary>
    public bool RequiresPayment => Total > 0m;
}
public sealed class CartViewModel
{
    public const int MaxDescriptionLength = 120;
    public const decimal MaxQuantity = 9999.99m;
    private readonly object _gate = new();
    private CartSnapshot _snapshot = CartSnapshot.Empty;
    private Guid? _customerId;
    private DiscountType _billDiscountType = DiscountType.None;
    private decimal _billDiscountValue;
    private decimal _taxRatePct;
    private int _revision;
    private IReadOnlyList<CheckoutStaff> _staff = [];
    public CartSnapshot Snapshot { get { lock (_gate) return _snapshot; } }
    /// <summary>C63-1: increments on every sale edit including staff changes; payment state binds to it.</summary>
    public int Revision { get { lock (_gate) return _revision; } }
    public Guid? CustomerId { get { lock (_gate) return _snapshot.CustomerId; } }
    public IReadOnlyList<CartLine> LinesMissingHelper
    {
        get { lock (_gate) return _snapshot.Lines.Where(NeedsHelper).ToList(); }
    }
    public bool IsCheckoutReady
    {
        get { lock (_gate) return _snapshot.Lines.Count > 0 && _snapshot.Lines.All(line => !NeedsHelper(line)); }
    }
    public void AddService(Guid serviceId, string name, decimal price) => AddCatalogueLine("service", serviceId, null, name, price);
    public void AddProduct(Guid productId, string name, decimal salePrice, string? barcode = null) =>
        AddCatalogueLine("product", null, productId, name, salePrice, barcode);

    internal void RebindProductIds(Func<CartLine, Guid?> resolve)
    {
        lock (_gate)
        {
            var lines = _snapshot.Lines.Select(line => line.ProductBarcode is null
                ? line : line with { ProductId = resolve(line) }).ToList();
            // A sync remap changes the foreign key without changing the sale or its payments.
            if (!lines.SequenceEqual(_snapshot.Lines))
                _snapshot = _snapshot with { Lines = lines.AsReadOnly() };
        }
    }
    public void AddCustom(string? description, decimal price)
    {
        var text = Clean(description);
        if (text.Length == 0) throw new BillValidationException("Custom line description is required");
        if (price <= 0m) throw new BillValidationException("Custom line price must be greater than zero");
        lock (_gate) { var lines = _snapshot.Lines.ToList(); lines.Add(NewLine("custom", null, null, null, text, 1m, price)); _snapshot = Mutate(lines); }
    }
    public void AddPackage(CataloguePackage package)
    {
        ArgumentNullException.ThrowIfNull(package);
        var allocated = PackageAllocator.Allocate(package.Name, package.Price,
            package.Items.Select(item => new PackageItem(item.ServiceName, item.Quantity, item.ListPrice)).ToList());
        var serviceIds = package.Items.SelectMany(item => Enumerable.Repeat(item.ServiceId, (int)item.Quantity)).ToList();
        lock (_gate)
        {
            var lines = _snapshot.Lines.ToList();
            for (var i = 0; i < allocated.Count; i++)
                lines.Add(NewLine("service", serviceIds[i], null, package.Id,
                    allocated[i].Description, allocated[i].Quantity, allocated[i].UnitPrice));
            _snapshot = Mutate(lines);
        }
    }
    public void Remove(Guid lineId)
    {
        lock (_gate)
        {
            var lines = _snapshot.Lines.Where(line => line.LineId != lineId).ToList();
            if (lines.Count == _snapshot.Lines.Count) throw new BillValidationException("Cart line not found");
            _snapshot = Mutate(lines);
        }
    }
    public void ChangeQuantity(Guid lineId, decimal quantity)
    {
        ValidateQuantity(quantity);
        lock (_gate)
        {
            var lines = _snapshot.Lines.ToList();
            var index = lines.FindIndex(line => line.LineId == lineId);
            if (index < 0) throw new BillValidationException("Cart line not found");
            var line = lines[index];
            var result = BillMath.ComputeLine(line.Description, quantity, line.UnitPrice, line.DiscountType, line.DiscountValue);
            lines[index] = line with { Quantity = quantity, DiscountAmount = result.DiscountAmount, LineTotal = result.LineTotal };
            _snapshot = Mutate(lines);
        }
    }
    public void Clear()
    {
        lock (_gate)
        {
            _customerId = null;
            _billDiscountType = DiscountType.None;
            _billDiscountValue = 0m;
            _taxRatePct = 0m;
            _snapshot = CartSnapshot.Empty with { CheckoutId = Guid.CreateVersion7() };
            _revision++;
        }
    }
    public void SetCustomer(Guid? customerId)
    {
        lock (_gate)
        {
            if (_customerId == customerId) return;
            _customerId = customerId;
            _snapshot = _snapshot with { CustomerId = customerId, CheckoutId = Guid.CreateVersion7() };
            _revision++;
        }
    }
    public void SetLineDiscount(Guid lineId, DiscountType type, decimal value, string actorRole)
    {
        ValidateRole(actorRole);
        lock (_gate)
        {
            var lines = _snapshot.Lines.ToList();
            var index = lines.FindIndex(line => line.LineId == lineId);
            if (index < 0) throw new BillValidationException("Cart line not found");
            var line = lines[index];
            var result = BillMath.ComputeLine(line.Description, line.Quantity, line.UnitPrice, type, value);
            lines[index] = line with { DiscountType = type, DiscountValue = value, DiscountAmount = result.DiscountAmount, LineTotal = result.LineTotal };
            _snapshot = Mutate(lines);
        }
    }
    public void SetBillDiscount(DiscountType type, decimal value, string actorRole)
    {
        ValidateRole(actorRole);
        lock (_gate)
        {
            if (_snapshot.Lines.Count == 0) throw new BillValidationException("A bill needs at least one line");
            _ = BillMath.ComputeTotals(ToLineResults(_snapshot.Lines), type, value, 0m);
            _billDiscountType = type;
            _billDiscountValue = value;
            _snapshot = Mutate(_snapshot.Lines.ToList());
        }
    }
    public void SetTaxRate(decimal taxRatePct)
    {
        BillMath.ValidateTaxRate(taxRatePct);
        lock (_gate)
        {
            if (_taxRatePct == taxRatePct) return;
            _taxRatePct = taxRatePct;
            _snapshot = Mutate(_snapshot.Lines.ToList());
        }
    }
    public void SetStaffDirectory(IReadOnlyList<CheckoutStaff> staff)
    {
        ArgumentNullException.ThrowIfNull(staff);
        lock (_gate)
        {
            var next = staff.GroupBy(person => person.Id).Select(group => group.First()).ToList();
            if (next.ToHashSet().SetEquals(_staff)) return;
            _staff = next;
            var valid = _staff.Select(person => person.Id).ToHashSet();
            var lines = _snapshot.Lines
                .Select(line => line.StaffId is Guid id && !valid.Contains(id) ? line with { StaffId = null } : line)
                .ToList();
            _snapshot = Mutate(lines);
        }
    }
    public void AssignHelper(Guid lineId, Guid staffId)
    {
        lock (_gate)
        {
            if (!_staff.Any(person => person.Id == staffId))
                throw new BillValidationException("Helper must be active staff of this branch");
            var lines = _snapshot.Lines.ToList();
            var index = lines.FindIndex(line => line.LineId == lineId);
            if (index < 0) throw new BillValidationException("Cart line not found");
            if (lines[index].StaffId == staffId) return;
            lines[index] = lines[index] with { StaffId = staffId };
            _snapshot = Mutate(lines);
        }
    }
    private static bool NeedsHelper(CartLine line) => CheckoutRules.RequiresHelper(line.ItemType) && line.StaffId is null;
    private void AddCatalogueLine(string itemType, Guid? serviceId, Guid? productId, string name, decimal price, string? barcode = null)
    {
        var text = Clean(name);
        if (text.Length == 0) throw new BillValidationException("Line description is required");
        lock (_gate)
        {
            var lines = _snapshot.Lines.ToList();
            lines.Add(NewLine(itemType, serviceId, productId, null, text, 1m, price) with { ProductBarcode = barcode });
            _snapshot = Mutate(lines);
        }
    }
    private static CartLine NewLine(string itemType, Guid? serviceId, Guid? productId, Guid? packageId,
        string description, decimal quantity, decimal unitPrice)
    {
        var result = BillMath.ComputeLine(description, quantity, unitPrice, DiscountType.None, 0m);
        return new CartLine(Guid.NewGuid(), itemType, serviceId, productId, packageId, description,
            quantity, unitPrice, DiscountType.None, 0m, result.DiscountAmount, result.LineTotal);
    }
    private CartSnapshot Mutate(IReadOnlyList<CartLine> lines)
    {
        var next = Rebuild(lines);
        _revision++;
        return next with { CheckoutId = Guid.CreateVersion7() };
    }
    private CartSnapshot Rebuild(IReadOnlyList<CartLine> lines)
    {
        if (lines.Count == 0)
        {
            _billDiscountType = DiscountType.None;
            _billDiscountValue = 0m;
            return CartSnapshot.Empty with { CustomerId = _customerId, TaxRatePct = _taxRatePct, CheckoutId = _snapshot.CheckoutId };
        }
        var totals = BillMath.ComputeTotals(ToLineResults(lines), _billDiscountType, _billDiscountValue, _taxRatePct);
        return new CartSnapshot(lines.ToList().AsReadOnly(), totals.Subtotal, totals.DiscountType,
            totals.DiscountValue, totals.DiscountAmount, totals.Total, _customerId, _taxRatePct, totals.TaxAmount, _snapshot.CheckoutId);
    }
    private static IReadOnlyList<LineResult> ToLineResults(IReadOnlyList<CartLine> lines) =>
        lines.Select(line => new LineResult(line.Description, 0m, line.DiscountType,
            line.DiscountValue, line.DiscountAmount, line.LineTotal)).ToList();
    private static void ValidateRole(string? role)
    {
        if (role is not ("owner" or "manager" or "helper"))
            throw new BillValidationException("Unknown staff role");
    }
    private static void ValidateQuantity(decimal quantity)
    {
        if (quantity <= 0m) throw new BillValidationException("Quantity must be greater than zero");
        if (quantity > MaxQuantity) throw new BillValidationException("Quantity exceeds the allowed maximum");
        if (decimal.Round(quantity, 2) != quantity) throw new BillValidationException("Quantity has more than 2 decimal places");
    }
    private static string Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var text = new string(value.Where(character => !char.IsControl(character)).ToArray()).Trim();
        return text.Length > MaxDescriptionLength ? text[..MaxDescriptionLength] : text;
    }
}
