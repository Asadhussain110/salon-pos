using Salon.Core;
using Xunit;

namespace Salon.Tests;

// FIN-06: denomination form (PKR 5000, 1000, 500, 100, 50, 20, 10 notes; 5, 2, 1 coins)
// for opening, closing and top-ups; the total must equal the amount.
// D7: opening cash = counted drawer; top-up is its own till_entries row.
public class DenominationTests
{
    [Fact(DisplayName = "FIN-06: total equals sum of count times denomination")]
    public void Total_equals_sum_of_counts_times_denominations()
    {
        // 1000x3, 500x2, 100x10 (GOLDEN E1 opening)
        var counts = new[] { 0, 3, 2, 10, 0, 0, 0, 0, 0, 0 };
        Assert.Equal(5000m, Denominations.Total(counts));
    }

    [Fact(DisplayName = "FIN-06: golden opening 5,000 in 1000x3, 500x2, 100x10 matches opening cash")]
    public void Golden_opening_5000_matches()
    {
        var counts = Denominations.FromCounts(new[]
        {
            (5000m, 0), (1000m, 3), (500m, 2), (100m, 10),
            (50m, 0), (20m, 0), (10m, 0), (5m, 0), (2m, 0), (1m, 0),
        });
        Assert.Equal(5000m, Denominations.Total(counts));
        Assert.True(Denominations.Matches(5000m, counts));
    }

    [Fact(DisplayName = "FIN-06: golden top-up 2,000 in 10x50, 20x50, 50x10 is not revenue")]
    public void Golden_topup_2000_matches()
    {
        var counts = Denominations.FromCounts(new[]
        {
            (5000m, 0), (1000m, 0), (500m, 0), (100m, 0),
            (50m, 10), (20m, 50), (10m, 50), (5m, 0), (2m, 0), (1m, 0),
        });
        Assert.Equal(2000m, Denominations.Total(counts));
        Assert.True(Denominations.Matches(2000m, counts));
    }

    [Fact(DisplayName = "FIN-06: golden closing 7,800 in 1000x7, 500x1, 100x2, 50x2 matches counted")]
    public void Golden_closing_7800_matches()
    {
        var counts = Denominations.FromCounts(new[]
        {
            (5000m, 0), (1000m, 7), (500m, 1), (100m, 2),
            (50m, 2), (20m, 0), (10m, 0), (5m, 0), (2m, 0), (1m, 0),
        });
        Assert.Equal(7800m, Denominations.Total(counts));
        Assert.True(Denominations.Matches(7800m, counts));
    }

    [Fact(DisplayName = "FIN-06: mismatch between denomination total and amount is rejected")]
    public void Mismatch_amount_is_rejected()
    {
        var counts = Denominations.FromCounts(new[]
        {
            (5000m, 0), (1000m, 3), (500m, 2), (100m, 10),
            (50m, 0), (20m, 0), (10m, 0), (5m, 0), (2m, 0), (1m, 0),
        });
        Assert.False(Denominations.Matches(5000.01m, counts));
        Assert.Throws<BillValidationException>(() => Denominations.RequireMatch(5000.01m, counts));
    }

    [Fact(DisplayName = "FIN-06: wrong denomination list length or unknown denomination is rejected")]
    public void Wrong_denomination_list_is_rejected()
    {
        Assert.Throws<BillValidationException>(() => Denominations.Total(new[] { 1, 2, 3 }));
        Assert.Throws<BillValidationException>(() =>
            Denominations.FromCounts(new[] { (999m, 1), (100m, 1) }));
    }

    [Fact(DisplayName = "FIN-06: duplicate denomination pairs are rejected")]
    public void Duplicate_pairs_are_rejected()
    {
        Assert.Throws<BillValidationException>(() =>
            Denominations.FromCounts(new[] { (100m, 1), (100m, 2) }));
    }

    [Fact(DisplayName = "FIN-06: negative counts are rejected")]
    public void Negative_counts_are_rejected()
    {
        Assert.Throws<BillValidationException>(() => Denominations.Total(new[]
        {
            0, -1, 0, 0, 0, 0, 0, 0, 0, 0,
        }));
    }
}
