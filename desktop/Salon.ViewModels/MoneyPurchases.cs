using static Salon.ViewModels.ExpenseViewModel;

namespace Salon.ViewModels;

public sealed partial class MoneyScreenViewModel
{
    private void Purchases()
    {
        var suppliers = service.Suppliers.ToDictionary(x => x.Id);
        foreach (var row in service.SupplierBalances) history.Add($"{row.Name} · outstanding {Rs(row.Remaining)}");
        if (Page == "Suppliers")
        {
            var existing = Choose("Choose supplier then load to edit", [new("New supplier", new Supplier("")),
                .. suppliers.Values.Select(x => new MoneyOption($"{x.Name}  {x.Phone}", x))]);
            var name = Input("Name"); var phone = Input("Phone"); var address = Input("Address"); var notes = Input("Notes");
            var status = Options("Status", "Active", "Inactive");
            Supplier target = new("");
            ExtraText = "Load supplier";
            Extra = Command(() => {
                if (!Browsing || !CanWrite) return;
                target = existing.Pick<Supplier>();
                name.Text = target.Name; phone.Text = target.Phone ?? ""; address.Text = target.Address ?? "";
                notes.Text = target.Notes ?? ""; status.Selected = status.Choices![target.IsActive ? 0 : 1];
                Update(nameof(Fields));
            });
            prepare = () => {
                if (existing.Pick<Supplier>() != target) throw new FormatException("Load this supplier before editing.");
                var row = new Supplier(name.Text, phone.Optional, address.Optional, notes.Optional, status.Pick<string>() == "Active", target.Id);
                return Local(() => service.SaveSupplier(row));
            };
            history.AddRange(suppliers.Values.Select(x => $"{x.Name}  {x.Phone}  {x.Address}  {x.Notes}"));
            return;
        }
        history.AddRange(service.StockWarnings);
        List<MoneyOption> outstanding = [];
        var lines = service.Items(null).ToLookup(i => i.PurchaseId);
        foreach (var (order, remaining) in service.Invoices.OrderByDescending(x => x.Order.CreatedAt))
        {
            var supplier = suppliers.GetValueOrDefault(order.SupplierId)?.Name ?? order.SupplierId.ToString();
            var title = $"{supplier} · {order.InvoiceNo ?? order.Id.ToString()} · {Karachi(order.CreatedAt)} · {Rs(order.TotalAmount)} · due {Rs(remaining)}";
            history.Add(title);
            if (remaining > 0) outstanding.Add(new(title, order.Id));
            foreach (var item in lines[order.Id])
                history.Add($"    {item.Description} ({item.Category})  {item.Quantity:0.##} × {Rs(item.UnitCost)} = {Rs(item.LineTotal)}");
        }
        if (Page == "Pay supplier")
        {
            var invoice = Choose("Unpaid purchase", outstanding); var sum = Input("Pay (PKR)"); var via = Method();
            prepare = () => {
                var id = invoice.Pick<Guid>(); var amount = sum.Number(); var method = via.Pick<string>();
                return Local(() => service.PayPurchase(id, amount, method));
            };
        }
        else PurchaseForm(suppliers.Values.Where(x => x.IsActive));
    }

    private void PurchaseForm(IEnumerable<Supplier> suppliers)
    {
        var supplier = Choose("Supplier", suppliers.Select(x => new MoneyOption($"{x.Name}  {x.Phone}", x.Id)));
        var invoice = Input("Invoice number (optional)");
        var products = service.ProductsForPurchase();
        List<Func<Line>> lines = [];
        void AddLine()
        {
            var description = Input($"Item {lines.Count + 1}");
            var category = Options("Type", "stock", "consumable", "equipment");
            var quantity = Input("Quantity", "1"); var cost = Input("Unit cost (PKR)");
            var product = Choose("Link stock to product", [new("Unlinked", Guid.Empty), .. products]);
            lines.Add(() => {
                var id = product.Pick<Guid>();
                return new(description.Text, category.Pick<string>(), quantity.Number(), cost.Number(), id == Guid.Empty ? null : id);
            });
        }
        AddLine();
        var paid = Input("Pay now (PKR, 0 for credit)", "0"); var via = Method();
        ExtraText = "Add another item";
        Extra = Command(() => {
            if (!Browsing || !CanWrite) return;
            fields.RemoveRange(fields.Count - 2, 2); AddLine(); Add(paid); Add(via); Update(nameof(Fields));
        });
        prepare = () => {
            var id = supplier.Pick<Guid>(); var number = invoice.Optional;
            var items = lines.Select(build => build()).ToArray();
            var amount = paid.Number(); var method = amount == 0 ? null : via.Pick<string>();
            var total = items.Sum(line => {
                var value = Extended(line); Summary += $"\n{line.Description} · {Rs(value)}"; return value;
            });
            if (amount > total) throw new FormatException("Payment exceeds the purchase total.");
            Summary += $"\nTotal {Rs(total)} · remaining {Rs(total - amount)}";
            return Local(() => service.Buy(id, items, amount, method, number));
        };
    }
}
