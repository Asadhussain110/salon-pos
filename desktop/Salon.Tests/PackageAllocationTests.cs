using Salon.Core;
using Xunit;

namespace Salon.Tests;

// D5 (packages): expand each package_items quantity into separate quantity-1 service
// lines with package_id set; allocate the package price across those lines proportionally
// to list price (largest-remainder to 2 dp, remainder on the last line), as unit_price
// with NO discount; description "Haircut (Bridal Basic)". Lines may still receive discounts.
public class PackageAllocationTests
{
    [Fact(DisplayName = "BIL-03/D5: package expands to quantity-1 lines with package name in description")]
    public void Package_expands_to_quantity_1_lines_with_package_id()
    {
        var lines = PackageAllocator.Allocate("Bridal Basic", 6000m, new[]
        {
            new PackageItem("Haircut", 1, 1500m),
            new PackageItem("Facial", 1, 2000m),
            new PackageItem("Manicure", 1, 3000m),
        });
        Assert.Equal(3, lines.Count);
        Assert.All(lines, l => Assert.Equal(1m, l.Quantity));
        Assert.Equal("Haircut (Bridal Basic)", lines[0].Description);
        Assert.Equal("Facial (Bridal Basic)", lines[1].Description);
        Assert.Equal("Manicure (Bridal Basic)", lines[2].Description);
    }

    [Fact(DisplayName = "BIL-03/D5: allocation sums EXACTLY to the package price (largest remainder)")]
    public void Allocation_sums_exactly_to_package_price()
    {
        var lines = PackageAllocator.Allocate("Bridal Basic", 6000m, new[]
        {
            new PackageItem("Haircut", 1, 1500m),
            new PackageItem("Facial", 1, 2000m),
            new PackageItem("Manicure", 1, 3000m),
        });
        // exact shares: 1384.6153... / 1846.1538... / 2769.2307...
        // floors: 1384.61 / 1846.15 / 2769.23 = 5999.99; residual 0.01 -> largest
        // fractional part is line 1 -> 1384.62
        Assert.Equal(1384.62m, lines[0].UnitPrice);
        Assert.Equal(1846.15m, lines[1].UnitPrice);
        Assert.Equal(2769.23m, lines[2].UnitPrice);
        Assert.Equal(6000m, lines.Sum(l => l.UnitPrice));
    }

    [Fact(DisplayName = "BIL-03/D5: equal list prices split evenly, residual distributed by tie-break")]
    public void Equal_prices_split_evenly()
    {
        var lines = PackageAllocator.Allocate("Trio", 500m, new[]
        {
            new PackageItem("A", 1, 100m),
            new PackageItem("B", 1, 100m),
            new PackageItem("C", 1, 100m),
        });
        // exact 166.666... each; floors 166.66 x3 = 499.98; residual 0.02 -> two lines
        // +0.01; tie-break = larger list price (all equal) then order -> lines 1 and 2
        Assert.Equal(166.67m, lines[0].UnitPrice);
        Assert.Equal(166.67m, lines[1].UnitPrice);
        Assert.Equal(166.66m, lines[2].UnitPrice);
        Assert.Equal(500m, lines.Sum(l => l.UnitPrice));
    }

    [Fact(DisplayName = "BIL-03/D5: zero-price package yields zero-price lines")]
    public void Zero_price_package_yields_zero_price_lines()
    {
        var lines = PackageAllocator.Allocate("Free", 0m, new[]
        {
            new PackageItem("A", 1, 100m),
            new PackageItem("B", 1, 50m),
        });
        Assert.Equal(0m, lines[0].UnitPrice);
        Assert.Equal(0m, lines[1].UnitPrice);
    }

    [Fact(DisplayName = "BIL-03/D5: allocated lines are unit_price with NO discount (discounts may be added later per line)")]
    public void Allocated_lines_carry_no_discount()
    {
        var lines = PackageAllocator.Allocate("P", 1000m, new[]
        {
            new PackageItem("A", 1, 400m),
            new PackageItem("B", 1, 600m),
        });
        Assert.All(lines, l => Assert.Equal(0m, l.DiscountAmount));
        Assert.All(lines, l => Assert.Equal(DiscountType.None, l.DiscountType));
    }

    [Fact(DisplayName = "BIL-03/D5: an item with quantity 2 expands into TWO proportional lines")]
    public void Quantity_two_item_expands_into_two_lines()
    {
        var lines = PackageAllocator.Allocate("Combo", 5000m, new[]
        {
            new PackageItem("Haircut", 2, 1500m),
            new PackageItem("Facial", 1, 1000m),
        });
        // expanded lines: 1500, 1500, 1000 (list total 4000)
        // exact shares: 1875.00 / 1875.00 / 1250.00 - no residual
        Assert.Equal(3, lines.Count);
        Assert.All(lines, l => Assert.Equal(1m, l.Quantity));
        Assert.Equal(1875m, lines[0].UnitPrice);
        Assert.Equal(1875m, lines[1].UnitPrice);
        Assert.Equal(1250m, lines[2].UnitPrice);
        Assert.Equal(5000m, lines.Sum(l => l.UnitPrice));
    }

    [Fact(DisplayName = "BIL-03/D5: fractional or zero package item quantity is rejected")]
    public void Fractional_quantity_is_rejected()
    {
        Assert.Throws<BillValidationException>(() => PackageAllocator.Allocate("P", 100m, new[]
        {
            new PackageItem("Haircut", 2.5m, 1500m),
        }));
        Assert.Throws<BillValidationException>(() => PackageAllocator.Allocate("P", 100m, new[]
        {
            new PackageItem("Haircut", 0m, 1500m),
        }));
    }

    [Fact(DisplayName = "BIL-03/D5: empty package or negative price is rejected")]
    public void Invalid_package_is_rejected()
    {
        Assert.Throws<BillValidationException>(
            () => PackageAllocator.Allocate("P", 100m, Array.Empty<PackageItem>()));
        Assert.Throws<BillValidationException>(
            () => PackageAllocator.Allocate("P", -1m, new[] { new PackageItem("A", 1, 100m) }));
        Assert.Throws<BillValidationException>(
            () => PackageAllocator.Allocate("P", 100m, new[] { new PackageItem("A", 1, -5m) }));
    }
}
