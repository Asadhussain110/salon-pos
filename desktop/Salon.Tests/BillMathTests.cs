using Salon.Core;
using Xunit;

namespace Salon.Tests;

// BIL-04: line discount percent (0-100) or rupees, per line. Whole-bill discount:
// percent or rupees, applied AFTER line discounts. Both may coexist. No cap, every role.
// BIL-05: every discount stores type, value and computed rupee amount.
// BIL-18: tax = round((subtotal - discount) * rate / 100, 2), default 0.
// D1: decimal only, MidpointRounding.AwayFromZero to 2dp == SQL round(x,2).
// D5: bill maths formulas exactly as prescribed.
public class BillMathTests
{
    [Fact(DisplayName = "BIL-04: 100% discount on a half-cent-gross line is clamped, not rejected")]
    public void Hundred_percent_half_cent_gross_is_clamped()
    {
        // 2.01 x 0.50 = 1.005 -> gross rounds up to 1.01.
        // 100% of 1.01 = 1.01 would give line_total round(1.005 - 1.01) = -0.01 (SQL rejects).
        // The client clamps to 1.00 so line_total = round(1.005 - 1.00) = 0.01 (SQL accepts).
        var line = BillMath.ComputeLine(2.01m, 0.50m, DiscountType.Percent, 100m);
        Assert.Equal(1.00m, line.DiscountAmount);
        Assert.Equal(0.01m, line.LineTotal);
    }

    [Fact(DisplayName = "BIL-04/D5: sub-cent operands are rejected before checkout (SQL numeric(10,2) parity)")]
    public void Sub_cent_operands_are_rejected()
    {
        // Postgres stores numeric(10,2)/(12,2): 3 x 0.125 would be stored as 0.13 and
        // line_total re-derived as round(3 x 0.13) = 0.39, not the client's 0.38.
        Assert.Throws<BillValidationException>(() => BillMath.ComputeLine(3m, 0.125m, DiscountType.None, 0m));
        Assert.Throws<BillValidationException>(() => BillMath.ComputeLine(2.005m, 0.50m, DiscountType.None, 0m));
    }

    // ---------- BIL-04 line discount ----------

    [Fact(DisplayName = "BIL-04: line discount percent rounds away from zero")]
    public void Line_discount_percent_rounds_away_from_zero()
    {
        // gross 100.05, pct 10 -> 10.005 -> 10.01 (AwayFromZero, not banker's 10.00)
        var line = BillMath.ComputeLine(1m, 100.05m, DiscountType.Percent, 10m);
        Assert.Equal(10.01m, line.DiscountAmount);
        Assert.Equal(90.04m, line.LineTotal);
    }

    [Fact(DisplayName = "BIL-04: line discount amount is plain rupees")]
    public void Line_discount_amount_is_plain_rupees()
    {
        var line = BillMath.ComputeLine(2m, 800m, DiscountType.Amount, 100m);
        Assert.Equal(100m, line.DiscountAmount);
        Assert.Equal(1500m, line.LineTotal);
    }

    [Fact(DisplayName = "BIL-04: line discount percent over 100 is rejected")]
    public void Line_discount_percent_over_100_is_rejected()
    {
        Assert.Throws<BillValidationException>(
            () => BillMath.ComputeLine(1m, 500m, DiscountType.Percent, 100.01m));
    }

    [Fact(DisplayName = "BIL-04: line discount amount above gross is rejected")]
    public void Line_discount_amount_above_gross_is_rejected()
    {
        // discount 1600 on gross 1500 would make line_total negative (SQL line_total >= 0)
        Assert.Throws<BillValidationException>(
            () => BillMath.ComputeLine(2m, 750m, DiscountType.Amount, 1600m));
    }

    [Fact(DisplayName = "BIL-04: line discount none means zero")]
    public void Line_discount_none_means_zero()
    {
        var line = BillMath.ComputeLine(3m, 120.50m, DiscountType.None, 0m);
        Assert.Equal(0m, line.DiscountAmount);
        Assert.Equal(361.50m, line.LineTotal);
    }

    // ---------- D5 line formula (gross, line_total) ----------

    [Fact(DisplayName = "D5: gross is round of qty times price")]
    public void Gross_is_round_qty_times_price()
    {
        var line = BillMath.ComputeLine(1.5m, 199.99m, DiscountType.None, 0m);
        Assert.Equal(299.99m, line.Gross); // 299.985 -> 299.99 (AwayFromZero)
    }

    // ---------- BIL-04 whole-bill discount after line discounts ----------

    [Fact(DisplayName = "BIL-04: whole-bill percent discount uses subtotal after line discounts")]
    public void Whole_bill_percent_discount_uses_subtotal_after_line_discounts()
    {
        var l1 = BillMath.ComputeLine(1m, 1000m, DiscountType.None, 0m);
        var l2 = BillMath.ComputeLine(1m, 2000m, DiscountType.Amount, 100m); // line_total 1900
        var totals = BillMath.ComputeTotals(new[] { l1, l2 }, DiscountType.Percent, 10m, 0m);
        Assert.Equal(2900m, totals.Subtotal);          // after line discounts
        Assert.Equal(290m, totals.DiscountAmount);     // 10% of 2900, not of 3000
        Assert.Equal(0m, totals.TaxAmount);
        Assert.Equal(2610m, totals.Total);
    }

    [Fact(DisplayName = "BIL-04: whole-bill amount discount and line discounts coexist")]
    public void Whole_bill_amount_discount_and_line_discounts_coexist()
    {
        var l1 = BillMath.ComputeLine(1m, 1000m, DiscountType.None, 0m);
        var totals = BillMath.ComputeTotals(new[] { l1 }, DiscountType.Amount, 100m, 0m);
        Assert.Equal(1000m, totals.Subtotal);
        Assert.Equal(100m, totals.DiscountAmount);
        Assert.Equal(900m, totals.Total);
    }

    [Fact(DisplayName = "BIL-04: whole-bill discount cannot exceed subtotal")]
    public void Whole_bill_discount_cannot_exceed_subtotal()
    {
        var l1 = BillMath.ComputeLine(1m, 1000m, DiscountType.None, 0m);
        Assert.Throws<BillValidationException>(
            () => BillMath.ComputeTotals(new[] { l1 }, DiscountType.Amount, 1001m, 0m));
    }

    // ---------- BIL-05 stored type/value/amount ----------

    [Fact(DisplayName = "BIL-05: discount record carries type, value and computed amount")]
    public void Discount_record_carries_type_value_and_computed_amount()
    {
        var line = BillMath.ComputeLine(1m, 333.33m, DiscountType.Percent, 15m);
        Assert.Equal(DiscountType.Percent, line.DiscountType);
        Assert.Equal(15m, line.DiscountValue);
        Assert.Equal(50.00m, line.DiscountAmount); // 49.9995 -> 50.00
    }

    // ---------- BIL-18 tax ----------

    [Fact(DisplayName = "BIL-18: tax rounds half away from zero")]
    public void Tax_rounds_half_away_from_zero()
    {
        // (101 - 0) * 2.5% = 2.525 -> 2.53 (AwayFromZero; banker's would give 2.52)
        var l = BillMath.ComputeLine(1m, 101m, DiscountType.None, 0m);
        var totals = BillMath.ComputeTotals(new[] { l }, DiscountType.None, 0m, 2.5m);
        Assert.Equal(2.53m, totals.TaxAmount);
        Assert.Equal(103.53m, totals.Total);
    }

    [Fact(DisplayName = "BIL-18: tax is on subtotal minus bill discount")]
    public void Tax_is_on_subtotal_minus_bill_discount()
    {
        var l = BillMath.ComputeLine(1m, 1000m, DiscountType.None, 0m);
        var totals = BillMath.ComputeTotals(new[] { l }, DiscountType.Percent, 10m, 5m);
        Assert.Equal(900m, totals.Subtotal - totals.DiscountAmount);
        Assert.Equal(45m, totals.TaxAmount);
        Assert.Equal(945m, totals.Total);
    }

    [Fact(DisplayName = "BIL-18: tax rate over 100 is rejected")]
    public void Tax_rate_over_100_is_rejected()
    {
        var l = BillMath.ComputeLine(1m, 100m, DiscountType.None, 0m);
        Assert.Throws<BillValidationException>(
            () => BillMath.ComputeTotals(new[] { l }, DiscountType.None, 0m, 100.01m));
    }

    // ---------- BIL-08 payments ----------

    [Fact(DisplayName = "BIL-08: payment lines may mix methods and must sum exactly")]
    public void Payment_lines_may_mix_methods_and_must_sum_exactly()
    {
        BillMath.ValidatePayments(2800m, new[]
        {
            new PaymentInput("cash", 1000m),
            new PaymentInput("easypaisa", 1000m),
            new PaymentInput("credit", 800m),
        });
    }

    [Fact(DisplayName = "BIL-08: payment mismatch by one paisa is rejected")]
    public void Payment_mismatch_by_one_paisa_is_rejected()
    {
        Assert.Throws<BillValidationException>(() => BillMath.ValidatePayments(2800m, new[]
        {
            new PaymentInput("cash", 1000m),
            new PaymentInput("easypaisa", 1000m),
            new PaymentInput("credit", 799.99m),
        }));
    }

    [Fact(DisplayName = "BIL-08: zero-total bill requires no payment rows")]
    public void Zero_total_bill_requires_no_payment_rows()
    {
        BillMath.ValidatePayments(0m, Array.Empty<PaymentInput>());
        Assert.Throws<BillValidationException>(
            () => BillMath.ValidatePayments(0m, new[] { new PaymentInput("cash", 0.01m) }));
    }

    [Fact(DisplayName = "BIL-08: non-positive payment amount is rejected")]
    public void Non_positive_payment_amount_is_rejected()
    {
        Assert.Throws<BillValidationException>(
            () => BillMath.ValidatePayments(100m, new[] { new PaymentInput("cash", 0m) }));
    }

    [Fact(DisplayName = "BIL-08: unknown method is rejected")]
    public void Unknown_method_is_rejected()
    {
        Assert.Throws<BillValidationException>(
            () => BillMath.ValidatePayments(100m, new[] { new PaymentInput("paypal", 100m) }));
    }

    // ---------- D5 golden: GOLDEN.md E1 bill 1 ----------

    [Fact(DisplayName = "D5 golden E1 bill 1: 3000 gross, 100 line discount, 100 bill discount, 2800 total")]
    public void Golden_E1_bill1_matches()
    {
        var s1 = BillMath.ComputeLine(1m, 1000m, DiscountType.None, 0m);
        var s2 = BillMath.ComputeLine(1m, 2000m, DiscountType.Amount, 100m);
        var totals = BillMath.ComputeTotals(new[] { s1, s2 }, DiscountType.Amount, 100m, 0m);
        Assert.Equal(2900m, totals.Subtotal);
        Assert.Equal(100m, totals.DiscountAmount);
        Assert.Equal(2800m, totals.Total);
        BillMath.ValidatePayments(2800m, new[]
        {
            new PaymentInput("cash", 1000m),
            new PaymentInput("easypaisa", 1000m),
            new PaymentInput("credit", 800m),
        });
    }

    // ---------- D5 golden: GOLDEN.md E1 bills 2 and 3 ----------

    [Fact(DisplayName = "D5 golden E1 bill 2: retail 2x800 no discounts")]
    public void Golden_E1_bill2_matches()
    {
        var p = BillMath.ComputeLine(2m, 800m, DiscountType.None, 0m);
        var totals = BillMath.ComputeTotals(new[] { p }, DiscountType.None, 0m, 0m);
        Assert.Equal(1600m, totals.Total);
    }

    [Fact(DisplayName = "D5 golden E1 bill 3: custom 500 with 10% bill discount")]
    public void Golden_E1_bill3_matches()
    {
        var c = BillMath.ComputeLine(1m, 500m, DiscountType.None, 0m);
        var totals = BillMath.ComputeTotals(new[] { c }, DiscountType.Percent, 10m, 0m);
        Assert.Equal(450m, totals.Total);
    }
}

