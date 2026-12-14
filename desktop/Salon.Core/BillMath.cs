namespace Salon.Core;

public enum DiscountType
{
    None = 0,
    Percent = 1,
    Amount = 2,
}

/// <summary>Client-side bill validation failure (BIL-04/08/18, D5, D7 rules).</summary>
public class BillValidationException : Exception
{
    public BillValidationException(string message) : base(message) { }
}

/// <summary>One computed bill line (BIL-04/05, D5). Mirrors bill_items columns.</summary>
public record LineResult(
    string Description,
    decimal Gross,
    DiscountType DiscountType,
    decimal DiscountValue,
    decimal DiscountAmount,
    decimal LineTotal);

/// <summary>Computed bill totals (BIL-05/18, D5). Mirror bills columns.</summary>
public record BillTotals(
    decimal Subtotal,
    DiscountType DiscountType,
    decimal DiscountValue,
    decimal DiscountAmount,
    decimal TaxAmount,
    decimal Total);

/// <summary>
/// D1 money rules: decimal only, round to 2dp with MidpointRounding.AwayFromZero,
/// matching SQL round(x, 2) on numeric. All bill maths (D5) lives here.
/// </summary>
public static class BillMath
{
    /// <summary>D1: the one rounding rule. Matches SQL round(numeric, 2) exactly.</summary>
    public static decimal Round2(decimal x) => decimal.Round(x, 2, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Matches the SQL column scales: quantity numeric(10,2), unit_price numeric(12,2),
    /// discount_value numeric(12,2). Postgres silently rounds more-precise operands on
    /// insert and then re-derives line_total from the ROUNDED operands, so a client
    /// computing on unrounded operands would disagree and be rejected (23514) after
    /// checkout. Inputs with more than 2 decimal places are therefore rejected HERE.
    /// </summary>
    private static void ValidateScale(decimal value, string name, decimal max)
    {
        if (value > max)
            throw new BillValidationException($"{name} exceeds the SQL column range ({max})");
        if (decimal.Round(value, 2) != value)
            throw new BillValidationException($"{name} has more than 2 decimal places");
    }

    /// <summary>
    /// D5 line maths: gross = round(qty x unit_price, 2);
    /// percent discount amount = round(gross x pct/100, 2), amount &lt;= gross;
    /// line_total = round(qty x unit_price - discount_amount, 2). (BIL-04, D5)
    /// Edge (logged in OPEN_QUESTIONS): when gross has a half-cent that rounds UP
    /// (e.g. 2.01 x 0.50 = 1.005) a full 100% discount would make line_total -0.01,
    /// which SQL rejects (line_total &gt;= 0). The client clamps discount_amount down
    /// by one cent so the row stays valid; SQL stores discount_amount as given, so
    /// the clamped row is accepted by the CHECK 663 formula.
    /// </summary>
    public static LineResult ComputeLine(string description, decimal quantity, decimal unitPrice,
        DiscountType discountType, decimal discountValue)
    {
        if (string.IsNullOrWhiteSpace(description))
            throw new BillValidationException("Line description is required");
        ValidateScale(quantity, "Quantity", 99999999.99m);       // numeric(10,2)
        ValidateScale(unitPrice, "Unit price", 9999999999.99m);  // numeric(12,2)
        ValidateScale(discountValue, "Discount value", 9999999999.99m); // numeric(12,2)
        if (quantity <= 0m)
            throw new BillValidationException("Quantity must be greater than zero");
        if (unitPrice < 0m)
            throw new BillValidationException("Unit price cannot be negative");
        if (discountValue < 0m)
            throw new BillValidationException("Discount value cannot be negative");

        var gross = Round2(quantity * unitPrice);
        decimal discountAmount = discountType switch
        {
            DiscountType.None => ValidateNone(discountValue),
            DiscountType.Percent => ValidatePercent(gross, discountValue),
            DiscountType.Amount => ValidateAmount(gross, discountValue),
            _ => throw new BillValidationException("Unknown discount type"),
        };
        var lineTotal = Round2(quantity * unitPrice - discountAmount);
        while (lineTotal < 0m && discountAmount > 0m)
        {
            discountAmount -= 0.01m; // clamp (see doc comment): keep the row SQL-valid
            lineTotal = Round2(quantity * unitPrice - discountAmount);
        }
        if (lineTotal < 0m)
            throw new BillValidationException("Line total cannot be negative");
        return new LineResult(description, gross, discountType, discountValue, discountAmount, lineTotal);
    }

    /// <summary>Convenience overload used by property tests and simple callers.</summary>
    public static LineResult ComputeLine(decimal quantity, decimal unitPrice,
        DiscountType discountType, decimal discountValue) =>
        ComputeLine("line", quantity, unitPrice, discountType, discountValue);

    /// <summary>
    /// D5 bill maths: subtotal = sum of line_totals;
    /// bill percent discount = round(subtotal x pct/100, 2), amount &lt;= subtotal;
    /// tax = round((subtotal - discount) x rate/100, 2);
    /// total = round(subtotal - discount + tax, 2). (BIL-04, BIL-18, D5)
    /// </summary>
    public static BillTotals ComputeTotals(IReadOnlyList<LineResult> lines,
        DiscountType discountType, decimal discountValue, decimal taxRatePct)
    {
        if (lines is null || lines.Count == 0)
            throw new BillValidationException("A bill needs at least one line");
        ValidateTaxRate(taxRatePct);
        if (discountValue < 0m)
            throw new BillValidationException("Discount value cannot be negative");
        ValidateScale(discountValue, "Discount value", 9999999999.99m); // numeric(12,2)

        var subtotal = Round2(lines.Sum(l => l.LineTotal));
        var discountAmount = discountType switch
        {
            DiscountType.None => ValidateNone(discountValue),
            DiscountType.Percent => ValidatePercent(subtotal, discountValue),
            DiscountType.Amount => ValidateAmount(subtotal, discountValue),
            _ => throw new BillValidationException("Unknown discount type"),
        };
        var taxAmount = Round2((subtotal - discountAmount) * taxRatePct / 100m);
        var total = Round2(subtotal - discountAmount + taxAmount);
        while (total < 0m && discountAmount > 0m)
        {
            discountAmount -= 0.01m; // same clamp as ComputeLine (see its doc comment)
            taxAmount = Round2((subtotal - discountAmount) * taxRatePct / 100m);
            total = Round2(subtotal - discountAmount + taxAmount);
        }
        if (total < 0m)
            throw new BillValidationException("Bill total cannot be negative");
        return new BillTotals(subtotal, discountType, discountValue, discountAmount, taxAmount, total);
    }

    /// <summary>
    /// BIL-08/K1: the SERVER does not enforce sum(payments) = total (SQL_CHANGE_REQUESTS K1),
    /// so the client must. A zero-total bill has no payment rows. Amounts must be positive
    /// and methods must be one of the six allowed.
    /// </summary>
    public static void ValidatePayments(decimal total, IReadOnlyList<PaymentInput> payments)
    {
        if (payments is null)
            throw new BillValidationException("Payments list is required (may be empty)");
        if (total < 0m)
            throw new BillValidationException("Total cannot be negative");
        if (total == 0m && payments.Count > 0)
            throw new BillValidationException("A zero-total bill has no payment rows");
        if (total > 0m && payments.Count == 0)
            throw new BillValidationException("A bill with a total needs at least one payment");

        decimal sum = 0m;
        foreach (var p in payments)
        {
            if (!Methods.Contains(p.Method))
                throw new BillValidationException($"Unknown payment method: {p.Method}");
            if (p.Amount <= 0m)
                throw new BillValidationException("Payment amount must be greater than zero");
            sum += p.Amount;
        }
        if (Round2(sum) != total)
            throw new BillValidationException(
                $"Payment lines must sum to the bill total exactly (sum {Round2(sum)} != total {total})");
    }

    private static readonly string[] Methods =
    {
        "cash", "easypaisa", "jazzcash", "bank_transfer", "other", "credit",
    };

    /// <summary>BIL-18: tax rate bounds and SQL numeric(5,2) scale; callers fail closed on this.</summary>
    public static void ValidateTaxRate(decimal taxRatePct)
    {
        if (taxRatePct < 0m || taxRatePct > 100m)
            throw new BillValidationException("Tax rate must be between 0 and 100 percent");
        ValidateScale(taxRatePct, "Tax rate", 999.99m); // numeric(5,2)
    }

    private static decimal ValidateNone(decimal discountValue)
    {
        if (discountValue != 0m)
            throw new BillValidationException("Discount type none requires value 0");
        return 0m;
    }

    private static decimal ValidatePercent(decimal basis, decimal percent)
    {
        if (percent > 100m)
            throw new BillValidationException("Percent discount cannot exceed 100");
        var amount = Round2(basis * percent / 100m);
        if (amount > basis)
            throw new BillValidationException("Discount amount cannot exceed the discounted basis");
        return amount;
    }

    private static decimal ValidateAmount(decimal basis, decimal amount)
    {
        if (amount > basis)
            throw new BillValidationException("Discount amount cannot exceed the discounted basis");
        return amount;
    }
}

/// <summary>Client-side payment line (BIL-08). Method is one of the six SQL-allowed values.</summary>
public record PaymentInput(string Method, decimal Amount);
