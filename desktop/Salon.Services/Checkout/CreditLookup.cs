using Microsoft.EntityFrameworkCore;
using Salon.Core;
using Salon.Data;
namespace Salon.Services.Checkout;
public sealed record CreditStanding(
    Guid CustomerId, string Phone, bool CreditAllowed, decimal? CreditLimit, decimal CurrentDues);
/// <summary>BIL-09/K2: current dues from the D4 local mirror plus the customer's credit rules.</summary>
public sealed class LocalCreditLookup(LocalDatabase database)
{
    public CreditStanding? Find(Guid customerId)
    {
        using var context = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
        return Find(context, customerId);
    }
    public static CreditStanding? Find(SalonDbContext context, Guid customerId)
    {
        var customer = context.Customers.AsNoTracking()
            .SingleOrDefault(row => row.Id == customerId && row.IsActive);
        if (customer is null) return null;
        var dues = LocalMirrors.CustomerDues(context, onlyWithDues: false)
            .FirstOrDefault(row => row.CustomerId == customerId)?.Dues ?? 0m;
        return new CreditStanding(customer.Id, customer.Phone, customer.CreditAllowed, customer.CreditLimit, dues);
    }
}
public sealed record TaxRateSetting(decimal RatePct, bool IsValid);
public sealed class LocalTaxSettings(LocalDatabase database)
{
    public TaxRateSetting Read()
    {
        using var context = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
        return Read(context);
    }
    public static TaxRateSetting Read(SalonDbContext context)
    {
        var row = context.SalonSettings.AsNoTracking().SingleOrDefault(settings => settings.Id == 1);
        if (row is null) return new TaxRateSetting(0m, true);
        try { BillMath.ValidateTaxRate(row.TaxRatePct); return new TaxRateSetting(row.TaxRatePct, true); }
        catch (BillValidationException) { return new TaxRateSetting(0m, false); }
    }
}
