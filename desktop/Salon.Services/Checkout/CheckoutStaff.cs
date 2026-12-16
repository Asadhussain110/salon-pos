using System.Net;
using Salon.Data;
namespace Salon.Services.Checkout;

public sealed record CheckoutStaff(Guid Id, string FullName)
{
    public string FullNameHtml => WebUtility.HtmlEncode(FullName);
}

/// <summary>BIL-06: active staff who may work in the branch (owner all, others via staff_branches).</summary>
public sealed class LocalCheckoutStaff(LocalDatabase database)
{
    public IReadOnlyList<CheckoutStaff> ActiveForBranch(Guid branchId)
    {
        using var context = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
        return context.StaffFor(branchId).AsEnumerable()
            .OrderBy(row => row.FullName, StringComparer.Ordinal)
            .Select(row => new CheckoutStaff(row.Id, row.FullName)).ToList();
    }
}
