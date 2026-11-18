namespace Salon.Core;

/// <summary>One expanded package line (D5, BIL-03).</summary>
public record PackageLine(
    string Description,
    decimal Quantity,
    decimal UnitPrice,
    DiscountType DiscountType,
    decimal DiscountAmount,
    decimal LineTotal);

/// <summary>One package item input; Quantity is the package_items row quantity (BIL-03/D5).</summary>
public record PackageItem(string ServiceName, decimal Quantity, decimal ListPrice);

/// <summary>
/// D5/BIL-03 packages: expand each package_items quantity into separate quantity-1
/// service lines with package_id set; allocate the package price across those lines
/// proportionally to list price (largest-remainder to 2 dp, remainder on the last
/// line), as unit_price with NO discount; description "Haircut (Bridal Basic)".
/// Staff must still be chosen per line. Lines may still receive discounts.
/// Fractional package_items quantities are rejected at the client (schema allows
/// 2dp, but "2.5 haircuts" has no meaning as separate lines - logged in
/// OPEN_QUESTIONS as a D5 interpretation note).
/// </summary>
public static class PackageAllocator
{
    /// <summary>
    /// Allocates packagePrice across expanded lines proportionally to list price.
    /// Interpretation (1.11, logged in OPEN_QUESTIONS): classic largest-remainder
    /// apportionment at 2dp with deterministic tie-break (larger list price first,
    /// then input order), which guarantees the parts sum EXACTLY to packagePrice;
    /// the "remainder on the last line" rule can then never trigger with 2dp inputs.
    /// </summary>
    public static IReadOnlyList<PackageLine> Allocate(
        string packageName, decimal packagePrice, IReadOnlyList<PackageItem> items)
    {
        if (string.IsNullOrWhiteSpace(packageName))
            throw new BillValidationException("Package name is required");
        if (items is null || items.Count == 0)
            throw new BillValidationException("A package needs at least one item");
        if (packagePrice < 0m)
            throw new BillValidationException("Package price cannot be negative");

        foreach (var item in items)
        {
            if (item.ListPrice < 0m)
                throw new BillValidationException("List price cannot be negative");
            if (item.Quantity <= 0m)
                throw new BillValidationException("Package item quantity must be greater than zero");
            if (decimal.Round(item.Quantity, 2) != item.Quantity)
                throw new BillValidationException("Package item quantity has more than 2 decimal places");
            if (item.Quantity != decimal.Truncate(item.Quantity))
                throw new BillValidationException(
                    "Package item quantity must be a whole number of lines (D5 expansion)");
            if (decimal.Round(item.ListPrice, 2) != item.ListPrice)
                throw new BillValidationException("List price has more than 2 decimal places");
            if (item.ListPrice > 9999999999.99m || packagePrice > 9999999999.99m) // numeric(12,2)
                throw new BillValidationException("Package price or list price exceeds the SQL column range");
        }

        var priceCents = (long)(packagePrice * 100m);
        var expanded = new List<(string Name, decimal ListPrice)>();
        foreach (var item in items)
            for (var n = 0; n < (int)item.Quantity; n++)
                expanded.Add((item.ServiceName, item.ListPrice));

        long[] cents;
        if (expanded.All(e => e.ListPrice == 0m))
        {
            // all list prices are zero: split equally (least surprising), then largest-remainder
            cents = EqualSplit(priceCents, expanded.Count);
        }
        else
        {
            // proportional shares in exact cents (decimal is exact for these magnitudes)
            var listTotal = expanded.Sum(e => e.ListPrice);
            var exact = new decimal[expanded.Count];
            var floor = new long[expanded.Count];
            long used = 0;
            for (var i = 0; i < expanded.Count; i++)
            {
                exact[i] = packagePrice * expanded[i].ListPrice / listTotal * 100m;
                floor[i] = (long)exact[i]; // truncation toward zero = floor (all >= 0)
                used += floor[i];
            }
            // distribute the residual, one cent to the largest fractional part first
            var residual = priceCents - used;
            var order = Enumerable.Range(0, expanded.Count)
                .OrderByDescending(i => exact[i] - floor[i]) // fractional part
                .ThenByDescending(i => expanded[i].ListPrice) // deterministic tie-break
                .ThenBy(i => i)
                .ToList();
            var index = 0;
            while (residual > 0)
            {
                floor[order[index % order.Count]] += 1;
                residual -= 1;
                index += 1;
            }
            cents = floor;
        }

        return expanded.Select((item, i) => new PackageLine(
            Description: $"{item.Name} ({packageName})",
            Quantity: 1m,
            UnitPrice: cents[i] / 100m,
            DiscountType: DiscountType.None,
            DiscountAmount: 0m,
            LineTotal: cents[i] / 100m)).ToList();
    }

    private static long[] EqualSplit(long totalCents, int count)
    {
        var baseCents = totalCents / count;
        var residual = totalCents - baseCents * count;
        var result = new long[count];
        for (var i = 0; i < count; i++)
            result[i] = baseCents + (i < residual ? 1 : 0);
        return result;
    }
}
