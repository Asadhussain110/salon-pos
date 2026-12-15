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
    public const string TenderedBelowCash = "Cash tendered must be at least the cash payment amount.";
    public const string NoCashLine = "Cash tendered needs a cash payment line.";
    public const string TaxRateInvalid = "Tax rate in salon settings is invalid or was not applied to the bill.";
    public const string PaymentsCleared = "The bill changed, so payment lines and cash tendered were cleared.";
}
/// <summary>BIL-08/09/10/18, K1/K2, C63-1: payments, cash change, tax blocker and one readiness result; no persistence.</summary>
public sealed class CheckoutPaymentViewModel
{
    public const int MaxReferenceLength = 60;
    private const decimal MaxAmount = 9999999999.99m;
    private readonly CartViewModel _cart;
    private readonly Func<Guid, CreditStanding?> _creditLookup;
    private readonly Func<TaxRateSetting> _taxRate;
    private List<PaymentLine> _payments = [];
    private decimal? _cashTendered;
    private int _cartRevision;
    private bool _paymentsCleared;
    public CheckoutPaymentViewModel(CartViewModel cart, Func<Guid, CreditStanding?> creditLookup,
        Func<TaxRateSetting>? taxRate = null)
    {
        _cart = cart ?? throw new ArgumentNullException(nameof(cart));
        _creditLookup = creditLookup ?? throw new ArgumentNullException(nameof(creditLookup));
        _taxRate = taxRate ?? (() => new TaxRateSetting(0m, true));
        _cartRevision = cart.Revision;
    }
    public IReadOnlyList<PaymentLine> Payments { get { SyncWithCart(); return _payments.ToList(); } }
    public CartSnapshot Snapshot { get { SyncWithCart(); return _cart.Snapshot; } }
    public decimal BillTotal { get { SyncWithCart(); return _cart.Snapshot.Total; } }
    public decimal PaymentTotal { get { SyncWithCart(); return _payments.Sum(line => line.Amount); } }
    public decimal Remaining { get { SyncWithCart(); return _cart.Snapshot.Total - _payments.Sum(line => line.Amount); } }
    public decimal CashAmount { get { SyncWithCart(); return CashTotal; } }
    public decimal? CashTendered { get { SyncWithCart(); return _cashTendered; } }
    public decimal Change { get { SyncWithCart(); return _cashTendered is { } tendered ? tendered - CashTotal : 0m; } }
    public bool PaymentsCleared { get { SyncWithCart(); return _paymentsCleared; } }
    public string? PaymentNotice { get { SyncWithCart(); return _paymentsCleared ? CheckoutBlockers.PaymentsCleared : null; } }
    public string BillTotalDisplay => MoneyFormatter.Format(BillTotal);
    public string ChangeDisplay => MoneyFormatter.Format(Change);
    public decimal? ResultingCreditBalance { get { SyncWithCart(); return Credit().Balance; } }
    public string? ResultingCreditBalanceDisplay => ResultingCreditBalance is { } balance ? MoneyFormatter.Format(balance) : null;
    public void SetPayments(IEnumerable<PaymentLine> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        SyncWithCart();
        _payments = lines.Select(Validate).ToList();
        _cartRevision = _cart.Revision;
        if (_cashTendered is { } tendered && (CashTotal <= 0m || tendered < CashTotal)) _cashTendered = null;
        _paymentsCleared = false;
    }
    /// <summary>BIL-10: tendered is separate; only the cash payment amount is stored on the bill.</summary>
    public void SetCashTendered(decimal tendered)
    {
        SyncWithCart();
        if (tendered < 0m) throw new BillValidationException("Cash tendered cannot be negative");
        if (decimal.Round(tendered, 2) != tendered)
            throw new BillValidationException("Cash tendered must have at most 2 decimal places");
        if (CashTotal <= 0m) throw new BillValidationException(CheckoutBlockers.NoCashLine);
        if (tendered < CashTotal) throw new BillValidationException(CheckoutBlockers.TenderedBelowCash);
        _cashTendered = tendered;
    }
    public CheckoutReadiness ReadyToSave(bool isSharing = false) => ReadyToSave(isSharing, _creditLookup, _taxRate);
    internal CheckoutReadiness ReadyToSave(bool isSharing, Func<Guid, CreditStanding?> creditLookup,
        Func<TaxRateSetting> taxRate)
    {
        SyncWithCart();
        var blockers = new List<string>();
        var snapshot = _cart.Snapshot;
        if (snapshot.Lines.Count == 0) blockers.Add(CheckoutBlockers.EmptyCart);
        if (_cart.LinesMissingHelper.Count > 0) blockers.Add(CheckoutBlockers.MissingHelper);
        var tax = taxRate();
        if (!tax.IsValid || tax.RatePct != snapshot.TaxRatePct) blockers.Add(CheckoutBlockers.TaxRateInvalid);
        var hasCredit = _payments.Any(line => line.Method == "credit");
        if (!CheckoutRules.IsWalkInAllowed(hasCredit, isSharing) && snapshot.CustomerId is null)
            blockers.Add(CheckoutBlockers.CustomerRequired);
        try
        {
            BillMath.ValidatePayments(snapshot.Total,
                _payments.Select(line => new PaymentInput(line.Method, line.Amount)).ToList());
        }
        catch (BillValidationException) { blockers.Add(CheckoutBlockers.PaymentMismatch); }
        CheckCredit(blockers, creditLookup);
        return new CheckoutReadiness(blockers);
    }
    private decimal CashTotal => _payments.Where(line => line.Method == "cash").Sum(line => line.Amount);
    /// <summary>C63-1: any cart total/customer/tax mutation clears payments and tendered before they can be read.</summary>
    private void SyncWithCart()
    {
        var revision = _cart.Revision;
        if (revision == _cartRevision) return;
        _cartRevision = revision;
        if (_payments.Count == 0 && _cashTendered is null) return;
        _payments = [];
        _cashTendered = null;
        _paymentsCleared = true;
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
    private void CheckCredit(List<string> blockers, Func<Guid, CreditStanding?> lookup)
    {
        var credit = CreditTotal;
        if (credit == 0m || _cart.Snapshot.CustomerId is not Guid id) return; // CustomerRequired already listed
        var standing = lookup(id);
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
        if (line.Amount > MaxAmount) throw new BillValidationException("Payment amount exceeds the allowed maximum");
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
