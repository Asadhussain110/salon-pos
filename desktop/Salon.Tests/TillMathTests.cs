using Salon.Core;
using Xunit;

namespace Salon.Tests;

// FIN-05: expected cash = opening + cash bill payments + cash dues received +
// owner top-ups - cash payouts/expenses - owner withdrawals - cash advances/salary
// - cash supplier/bill payments - cash voids/refunds. Variance (counted - expected)
// is stored and NEVER hidden.
// D7: opening = counted drawer; a top-up is NEVER folded into opening_cash.
public class TillMathTests
{
    private static TillFlows GoldenFlows() => new(
        CashBillPayments: 3050m,   // bill 1 cash 1000 + bill 2 cash 1600 + bill 3 cash 450 (F-D fix)
        CashDuesReceived: 0m,
        OwnerTopUps: 2000m,
        CashPayoutsExpenses: 300m, // helper tea/snacks
        OwnerWithdrawals: 1000m,
        CashAdvancesSalary: 0m,
        CashSupplierPayments: 0m,
        CashVoidRefunds: 450m);    // bill 3 void returns cash

    [Fact(DisplayName = "FIN-05: golden E1 expected cash is exactly 8,300 (F-D correction)")]
    public void Golden_E1_expected_cash_is_8300()
    {
        Assert.Equal(8300m, TillMath.ExpectedCash(5000m, GoldenFlows()));
    }

    [Fact(DisplayName = "FIN-05: golden E1 variance is counted minus expected = -500 and is never hidden")]
    public void Golden_E1_variance_is_minus_500()
    {
        var expected = TillMath.ExpectedCash(5000m, GoldenFlows());
        Assert.Equal(-500m, TillMath.Variance(7800m, expected));
    }

    [Fact(DisplayName = "D7: a top-up is counted separately, never folded into opening cash")]
    public void Topup_is_separate_from_opening_cash()
    {
        var withoutTopUp = new TillFlows(0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m);
        var withTopUp = new TillFlows(0m, 0m, 2000m, 0m, 0m, 0m, 0m, 0m);
        Assert.Equal(5000m, TillMath.ExpectedCash(5000m, withoutTopUp));
        Assert.Equal(7000m, TillMath.ExpectedCash(5000m, withTopUp));
        // moving the 2000 into opening_cash must NOT change the expected total,
        // proving top-ups are additive rows, not part of the opening figure
        Assert.Equal(7000m, TillMath.ExpectedCash(7000m, withoutTopUp));
    }

    [Fact(DisplayName = "FIN-05: every flow term has the right sign")]
    public void Flow_signs_are_correct()
    {
        var f = new TillFlows(100m, 200m, 300m, 400m, 500m, 600m, 700m, 800m);
        // 100 + 200 + 300 - 400 - 500 - 600 - 700 - 800 = -2400; flipping the
        // sign of any single term would move the result by twice that term.
        Assert.Equal(-2400m, TillMath.ExpectedCash(0m, f));
    }

    [Fact(DisplayName = "FIN-05: negative flows or negative opening are rejected")]
    public void Negative_inputs_are_rejected()
    {
        Assert.Throws<BillValidationException>(() => TillMath.ExpectedCash(-1m, GoldenFlows()));
        var f = new TillFlows(-100m, 0m, 0m, 0m, 0m, 0m, 0m, 0m);
        Assert.Throws<BillValidationException>(() => TillMath.ExpectedCash(0m, f));
    }
}
