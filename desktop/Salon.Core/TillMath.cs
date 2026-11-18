namespace Salon.Core;

/// <summary>The cash-flow sums that feed FIN-05 (all classified as CASH only).</summary>
public record TillFlows(
    decimal CashBillPayments,
    decimal CashDuesReceived,
    decimal OwnerTopUps,
    decimal CashPayoutsExpenses,
    decimal OwnerWithdrawals,
    decimal CashAdvancesSalary,
    decimal CashSupplierPayments,
    decimal CashVoidRefunds);

/// <summary>
/// D7/FIN-05 till maths, pure. The data source (which rows count as cash) is the
/// caller's job (slice 2/7); this module owns only the arithmetic.
/// Expected cash = opening + cash bill payments + cash dues received + owner top-ups
/// - cash payouts/expenses - owner withdrawals - cash advances/salary
/// - cash supplier/bill payments - cash voids/refunds.
/// Variance = counted - expected, stored and NEVER hidden (FIN-05).
/// </summary>
public static class TillMath
{
    public static decimal ExpectedCash(decimal openingCash, TillFlows flows)
    {
        if (openingCash < 0m)
            throw new BillValidationException("Opening cash cannot be negative");
        if (flows is null)
            throw new BillValidationException("Till flows are required");
        if (flows.CashBillPayments < 0m || flows.CashDuesReceived < 0m || flows.OwnerTopUps < 0m ||
            flows.CashPayoutsExpenses < 0m || flows.OwnerWithdrawals < 0m ||
            flows.CashAdvancesSalary < 0m || flows.CashSupplierPayments < 0m ||
            flows.CashVoidRefunds < 0m)
            throw new BillValidationException("Till flows cannot be negative");

        return openingCash
               + flows.CashBillPayments
               + flows.CashDuesReceived
               + flows.OwnerTopUps
               - flows.CashPayoutsExpenses
               - flows.OwnerWithdrawals
               - flows.CashAdvancesSalary
               - flows.CashSupplierPayments
               - flows.CashVoidRefunds;
    }

    /// <summary>FIN-05: counted - expected; negative means short. Never hidden in the UI.</summary>
    public static decimal Variance(decimal counted, decimal expected) => counted - expected;
}
