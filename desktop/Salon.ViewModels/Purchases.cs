using Microsoft.EntityFrameworkCore;
using Salon.Core;
using Salon.Data;

namespace Salon.ViewModels;

public sealed partial class ExpenseViewModel
{
    public sealed record Supplier(string Name, string? Phone = null, string? Address = null,
        string? Notes = null, bool IsActive = true, Guid Id = default);
    public sealed record Line(string Description, string Category, decimal Quantity, decimal UnitCost, Guid? ProductId = null);
    public sealed record Invoice(Purchase Order, decimal Remaining);
    public sealed record SupplierBalance(Guid SupplierId, string Name, decimal Remaining);

    private static void Manager(string role)
    {
        if (role is not ("manager" or "owner")) throw new Refusal("Manager or owner required.");
    }

    private static IQueryable<Supplier> DirectoryRows(SalonDbContext db) =>
        db.Database.SqlQueryRaw<Supplier>("select id, name, phone, address, notes, is_active as IsActive from local_suppliers");

    public IReadOnlyList<Supplier> Suppliers => Read<Supplier>((db, _, role) =>
        role == "helper" ? [] : DirectoryRows(db).OrderBy(x => x.Name).ToArray());

    public bool SaveSupplier(Supplier supplier) => Write((tx, _, role, _) =>
    {
        Manager(role);
        if (!Valid(supplier.Name) || new[] { supplier.Phone, supplier.Address, supplier.Notes }
            .Any(value => value != null && !Valid(value)))
            throw new Refusal("Check supplier name and contact details.");
        string? phone;
        try { phone = supplier.Phone == null ? null : Normalization.Phone(supplier.Phone).Digits; }
        catch (NormalizationException e) { throw new Refusal(e.Message); }
        var create = supplier.Id == Guid.Empty;
        var id = create ? UuidV7.NewGuid() : supplier.Id;
        var prior = tx.Context.Outbox.Where(x => x.Table == "suppliers" && x.RecordId == id && x.Status != "done")
            .OrderByDescending(x => x.Seq).FirstOrDefault();
        if (prior?.Status == "dead") throw new Refusal("Resolve supplier sync first.");
        tx.SaveSupplier(id, supplier.Name.Trim(), phone, supplier.Address, supplier.Notes,
            supplier.IsActive, create, prior?.Id);
    });

    private static IQueryable<Invoice> Orders(SalonDbContext db, Guid branch, Guid? id = null) =>
        db.Purchases.AsNoTracking().Where(x => x.BranchId == branch && (id == null || x.Id == id))
            .Select(x => new Invoice(x, x.TotalAmount -
                db.PayablePayments.Where(p => p.PurchaseId == x.Id).Sum(p => p.Amount)));

    public IReadOnlyList<Invoice> Invoices => Read<Invoice>((db, branch, role) =>
        role == "helper" ? [] : Orders(db, branch).ToArray());

    public IReadOnlyList<PurchaseItem> Items(Guid? purchaseId) => Read<PurchaseItem>((db, branch, role) =>
        role == "helper" ? [] : db.PurchaseItems.AsNoTracking()
            .Where(x => x.BranchId == branch && (purchaseId == null || x.PurchaseId == purchaseId)).ToArray());

    public IReadOnlyList<SupplierBalance> SupplierBalances => Read<SupplierBalance>((db, branch, role) =>
    {
        if (role == "helper") return [];
        var names = DirectoryRows(db).ToDictionary(s => s.Id, s => s.Name);
        return Orders(db, branch).AsEnumerable().GroupBy(x => x.Order.SupplierId)
            .Select(g => new SupplierBalance(g.Key, names.GetValueOrDefault(g.Key, g.Key.ToString()),
                g.Sum(x => x.Remaining))).OrderBy(x => x.Name).ToArray();
    });

    // K7: only pulled movements count. The purchase trigger owns the receipt.
    public IReadOnlyList<string> StockWarnings => Read<string>((db, branch, role) =>
    {
        if (role == "helper") return [];
        var levels = db.StockMovements.Where(m => m.BranchId == branch)
            .GroupBy(m => m.ProductId)
            .Select(g => new { ProductId = g.Key, OnHand = g.Sum(m => m.QuantityChange) });
        return (from level in levels
                join product in db.Products on level.ProductId equals product.Id
                where product.TrackStock && level.OnHand < 0
                orderby product.Name
                select new { product.Name, level.OnHand })
            .AsEnumerable().Select(x => $"{x.Name}: negative stock ({x.OnHand:0.##})").ToArray();
    });

    internal IReadOnlyList<MoneyOption> ProductsForPurchase() => Read<MoneyOption>((db, _, role) =>
        role == "helper" ? [] : db.Products.Where(x => x.IsActive).OrderBy(x => x.Name)
            .AsEnumerable().Select(x => new MoneyOption($"{x.Name} · {x.Barcode}", x.Id)).ToArray());

    internal static decimal Extended(Line line)
    {
        if (line.Category is not ("stock" or "consumable" or "equipment") ||
            line.ProductId != null && line.Category != "stock")
            throw new Refusal("Choose stock, consumable or equipment. Only stock links to a product.");
        CheckAmount(line.Quantity);
        if (line.UnitCost != 0) CheckAmount(line.UnitCost);
        var total = BillMath.Round2(line.Quantity * line.UnitCost);
        if (total != 0) CheckAmount(total);
        return total;
    }

    public bool Buy(Guid supplierId, IReadOnlyList<Line> lines, decimal paid = 0, string? method = null,
        string? invoiceNo = null) => Write((tx, pc, role, at) =>
    {
        Manager(role);
        var db = tx.Context;
        if (lines.Count == 0 || invoiceNo != null && !Valid(invoiceNo) ||
            !DirectoryRows(db).Any(x => x.Id == supplierId && x.IsActive))
            throw new Refusal("Choose an active supplier and enter purchase items.");
        var id = UuidV7.NewGuid();
        var items = new List<PurchaseItem>();
        foreach (var line in lines)
        {
            var description = line.Description;
            if (line.ProductId is Guid product)
            {
                var row = db.Products.SingleOrDefault(x => x.Id == product && x.IsActive)
                    ?? throw new Refusal("Choose an active product.");
                if (string.IsNullOrWhiteSpace(description)) description = row.Name;
            }
            if (!Valid(description)) throw new Refusal("Enter an item description.");
            items.Add(new(UuidV7.NewGuid(), id, pc.BranchId, pc.DeviceId, line.ProductId, description.Trim(),
                line.Category, line.Quantity, line.UnitCost, Extended(line), at, actor, default));
        }
        var total = items.Sum(x => x.LineTotal);
        if (total != 0) CheckAmount(total);
        var order = new Purchase(id, pc.BranchId, pc.DeviceId, supplierId, invoiceNo, total, null, at, actor, default);
        var header = tx.Add(order, "purchases", "insert", id, Parent(db, "suppliers", supplierId));
        foreach (var item in items)
            tx.Add(item, "purchase_items", "insert", item.Id, header.Id);
        if (paid != 0 || method != null)
            ApplyPayment(tx, order, pc, paid, method, total, at, header.Id);
    });

    public bool PayPurchase(Guid purchaseId, decimal amount, string method) => Write((tx, pc, role, at) =>
    {
        Manager(role);
        // BEGIN IMMEDIATE serializes the balance check with other local payments.
        var db = tx.Context;
        var bill = Orders(db, pc.BranchId, purchaseId).SingleOrDefault()
            ?? throw new Refusal("Select a purchase in this branch.");
        ApplyPayment(tx, bill.Order, pc, amount, method, bill.Remaining, at, Parent(db, "purchases", purchaseId));
    });

    private void ApplyPayment(LocalWriteSession tx, Purchase order, DeviceIdentity pc, decimal amount,
        string? method, decimal remaining, DateTimeOffset at, Guid? dependency)
    {
        CheckAmount(amount);
        if (method == null || !Method(method) || amount > remaining)
            throw new Refusal("Check payment method and outstanding balance.");
        if (method == "cash") Drawer(tx.Context, pc.BranchId, at);
        var id = UuidV7.NewGuid();
        tx.Add(new PayablePayment(id, null, order.Id, pc.BranchId, pc.DeviceId, amount, method,
            null, null, at, actor, default), "payable_payments", "insert", id, dependency);
    }
}
