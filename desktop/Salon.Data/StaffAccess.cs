using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;

namespace Salon.Data;

public static class StaffAccess
{
    private static readonly Expression<Func<Staff, bool>> Working = s => s.IsActive && s.LeftOn == null;
    public static readonly Func<Staff, bool> IsWorking = Working.Compile();
    public static IQueryable<Staff> WorkingStaff(this SalonDbContext db) => db.Staff.AsNoTracking().Where(Working);

    // can_access_branch plus the desktop's active-branch restriction.
    public static IQueryable<Access> BranchAccess(this SalonDbContext db) =>
        from staff in db.WorkingStaff()
        from branch in db.Branches.AsNoTracking()
        where branch.IsActive && (staff.Role == "owner" ||
            db.StaffBranches.Any(link => link.StaffId == staff.Id && link.BranchId == branch.Id))
        select new Access { Staff = staff, Branch = branch };

    public sealed class Access
    {
        public required Staff Staff { get; init; }
        public required Branch Branch { get; init; }
    }

    public static IQueryable<Staff> StaffFor(this SalonDbContext db, Guid branch) =>
        db.BranchAccess().Where(a => a.Branch.Id == branch).Select(a => a.Staff);
}
