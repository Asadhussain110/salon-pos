using System.Net;
using Salon.Core;
using Salon.Services.Checkout;
namespace Salon.ViewModels;
public sealed record PaymentLine(string Method, decimal Amount, string? Reference = null);
public sealed record CheckoutReadiness(IReadOnlyList<string> Blockers)
{
    public bool IsReady => Blockers.Count == 0;
    public IReadOnlyList<string> BlockersHtml => Blockers.Select(message => WebUtility.HtmlEncode(message)!).ToList();
}
public static class CheckoutBlockers
{
    public const string EmptyCart = "Add at least one item before checkout.";
    public const string MissingHelper = "Assign a helper to every service line.";
    public const string CustomerRequired = "Select a customer for credit or sharing.";
    public const string PaymentMismatch = "Payment lines must equal the bill total exactly.";
    public const string CreditCustomer = "Credit needs a customer with a valid phone.";
    public const string CreditNotAllowed = "Credit is not allowed for this customer.";
    public const string CreditLimit = "This credit would exceed the customer's credit limit.";
}
/// <summary>BIL-08/09, K1/K2: payment lines, credit check and one readiness result; no persistence.</summary>
public sealed class CheckoutPaymentViewModel
{
    public const int MaxReferenceLength = 60;
    private readonly CartViewModel _cart;
    private readonly Func<Guid, CreditStanding?> _creditLookup;
    private List<PaymentLine> _payments = [];
    public CheckoutPaymentViewModel(CartViewModel cart, Func<Guid, CreditStanding?> creditLookup)
    {
        _cart = cart ?? throw new ArgumentNullException(nameof(cart));
        _creditLookup = creditLookup ?? throw new ArgumentNullException(nameof(creditLookup));
    }
    public IReadOnlyList<PaymentLine> Payments => _payments.ToList();
    public decimal BillTotal => _cart.Snapshot.Total;
    public decimal PaymentTotal => _payments.Sum(line => line.Amount);
    public decimal Remaining => BillTotal - PaymentTotal;
    public decimal? ResultingCreditBalance => Credit().Balance;
    public string? ResultingCreditBalanceDisplay =>
        ResultingCreditBalance is { } balance ? MoneyFormatter.Format(balance) : null;
    public void SetPayments(IEnumerable<PaymentLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        _payments = lines.Select(Validate).ToList();
    }
    public CheckoutReadiness ReadyToSave(bool isSharing = false)
    {
        var blockers = new List<string>();
        var snapshot = _cart.Snapshot;
        if (snapshot.Lines.Count == 0) blockers.Add(CheckoutBlockers.EmptyCart);
        if (_cart.LinesMissingHelper.Count > 0) blockers.Add(CheckoutBlockers.MissingHelper);
        var hasCredit = _payments.Any(line => line.Method == "credit");
        if (!CheckoutRules.IsWalkInAllowed(hasCredit, isSharing) && snapshot.CustomerId is null)
            blockers.Add(CheckoutBlockers.CustomerRequired);
        try
        {
            BillMath.ValidatePayments(snapshot.Total,
                _payments.Select(line => new PaymentInput(line.Method, line.Amount)).ToList());
        }
        catch (BillValidationException) { blockers.Add(CheckoutBlockers.PaymentMismatch); }
        CheckCredit(blockers);
        return new CheckoutReadiness(blockers);
    }
    private decimal CreditTotal =>
        _payments.Where(line => line.Method == "credit").Sum(line => line.Amount);
    private (decimal? Balance, CreditStanding? Standing) Credit()
    {
        var credit = CreditTotal;
        if (credit == 0m || _cart.Snapshot.CustomerId is not { } customerId) return (null, null);
        var standing = _creditLookup(customerId);
        return (standing is null ? null : standing.CurrentDues + credit, standing);
    }
    private void CheckCredit(List<string> blockers)
    {
        var credit = CreditTotal;
        if (credit == 0m || _cart.Snapshot.CustomerId is null) return; // CustomerRequired already listed
        var standing = Credit().Standing;
        if (standing is null || !ValidPhone(standing.Phone))
            blockers.Add(CheckoutBlockers.CreditCustomer);
        else if (!standing.CreditAllowed)
            blockers.Add(CheckoutBlockers.CreditNotAllowed);
        else if (standing.CreditLimit is { } limit && standing.CurrentDues + credit > limit)
            blockers.Add(CheckoutBlockers.CreditLimit);
    }
    private static bool ValidPhone(string phone)
    {
        try { _ = Normalization.Phone(phone); return true; }
        catch (NormalizationException) { return false; }
    }
    private static PaymentLine Validate(PaymentLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        if (line.Method is not ("cash" or "easypaisa" or "jazzcash" or "bank_transfer" or "other" or "credit"))
            throw new BillValidationException("Unknown payment method");
        if (line.Amount <= 0m) throw new BillValidationException("Payment amount must be greater than zero");
        if (line.Amount > 9999999999.99m) throw new BillValidationException("Payment amount exceeds the allowed maximum");
        if (decimal.Round(line.Amount, 2) != line.Amount)
            throw new BillValidationException("Payment amount must have at most 2 decimal places");
        if (line.Method == "cash" && !string.IsNullOrEmpty(line.Reference))
            throw new BillValidationException("Cash payments cannot carry a reference");
        return line with { Reference = line.Method == "cash" ? null : CleanReference(line.Reference) };
    }
    private static string? CleanReference(string? reference)
    {
        if (reference is null) return null;
        var clean = new string(reference.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (clean.Length > MaxReferenceLength) throw new BillValidationException("Payment reference is too long");
        return clean.Length == 0 ? null : clean;
    }
}