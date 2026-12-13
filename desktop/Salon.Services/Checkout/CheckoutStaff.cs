using System.Net;
using Microsoft.EntityFrameworkCore;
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
        var memberIds = context.StaffBranches.AsNoTracking()
            .Where(row => row.BranchId == branchId).Select(row => row.StaffId).ToList();
        return context.Staff.AsNoTracking().ToList()
            .Where(row => row.IsActive && (row.Role == "owner" || memberIds.Contains(row.Id)))
            .OrderBy(row => row.FullName, StringComparer.Ordinal)
            .Select(row => new CheckoutStaff(row.Id, row.FullName)).ToList();
    }
}
