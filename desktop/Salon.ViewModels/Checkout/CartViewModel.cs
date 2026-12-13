using System.Net;
using Salon.Core;
using Salon.Services.Checkout;
namespace Salon.ViewModels;
public sealed record CartLine(Guid LineId, string ItemType, Guid? ServiceId, Guid? ProductId, Guid? PackageId,
    string Description, decimal Quantity, decimal UnitPrice, DiscountType DiscountType, decimal DiscountValue,
    decimal DiscountAmount, decimal LineTotal)
{
    public string DescriptionHtml => WebUtility.HtmlEncode(Description); public string LineTotalDisplay => MoneyFormatter.Format(LineTotal);
}
public sealed record CartSnapshot(IReadOnlyList<CartLine> Lines, decimal Subtotal)
{
    public static readonly CartSnapshot Empty = new([], 0m); public string SubtotalDisplay => MoneyFormatter.Format(Subtotal);
}
public sealed class CartViewModel
{
    public const int MaxDescriptionLength = 120;
    public const decimal MaxQuantity = 9999.99m;
    private readonly object _gate = new();
    private CartSnapshot _snapshot = CartSnapshot.Empty;
    public CartSnapshot Snapshot { get { lock (_gate) return _snapshot; } }
    public void AddService(Guid serviceId, string name, decimal price) => AddCatalogueLine("service", serviceId, null, name, price);
    public void AddProduct(Guid productId, string name, decimal salePrice) => AddCatalogueLine("product", null, productId, name, salePrice);
    public void AddCustom(string? description, decimal price)
    {
        var text = Clean(description);
        if (text.Length == 0) throw new BillValidationException("Custom line description is required");
        if (price <= 0m) throw new BillValidationException("Custom line price must be greater than zero");
        lock (_gate) { var lines = _snapshot.Lines.ToList(); lines.Add(NewLine("custom", null, null, null, text, 1m, price)); _snapshot = Rebuild(lines); }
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
            _snapshot = Rebuild(lines);
        }
    }
    public void Remove(Guid lineId)
    {
        lock (_gate)
        {
            var lines = _snapshot.Lines.Where(line => line.LineId != lineId).ToList();
            if (lines.Count == _snapshot.Lines.Count) throw new BillValidationException("Cart line not found");
            _snapshot = Rebuild(lines);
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
            _snapshot = Rebuild(lines);
        }
    }
    public void Clear() { lock (_gate) _snapshot = CartSnapshot.Empty; }
    private void AddCatalogueLine(string itemType, Guid? serviceId, Guid? productId, string name, decimal price)
    {
        var text = Clean(name);
        if (text.Length == 0) throw new BillValidationException("Line description is required");
        lock (_gate) { var lines = _snapshot.Lines.ToList(); lines.Add(NewLine(itemType, serviceId, productId, null, text, 1m, price)); _snapshot = Rebuild(lines); }
    }
    private static CartLine NewLine(string itemType, Guid? serviceId, Guid? productId, Guid? packageId,
        string description, decimal quantity, decimal unitPrice)
    {
        var result = BillMath.ComputeLine(description, quantity, unitPrice, DiscountType.None, 0m);
        return new CartLine(Guid.NewGuid(), itemType, serviceId, productId, packageId, description,
            quantity, unitPrice, DiscountType.None, 0m, result.DiscountAmount, result.LineTotal);
    }
    private static CartSnapshot Rebuild(IReadOnlyList<CartLine> lines) => lines.Count == 0
        ? CartSnapshot.Empty : new CartSnapshot(lines.ToList(), BillMath.Round2(lines.Sum(line => line.LineTotal)));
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
