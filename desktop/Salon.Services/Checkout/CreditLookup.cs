using Microsoft.EntityFrameworkCore;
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
        var customer = context.Customers.AsNoTracking()
            .SingleOrDefault(row => row.Id == customerId && row.IsActive);
        if (customer is null) return null;
        var dues = LocalMirrors.CustomerDues(database, onlyWithDues: false)
            .FirstOrDefault(row => row.CustomerId == customerId)?.Dues ?? 0m;
        return new CreditStanding(customer.Id, customer.Phone, customer.CreditAllowed, customer.CreditLimit, dues);
    }
}
