using Microsoft.EntityFrameworkCore;
using Salon.Data;

namespace Salon.Services.Auth;

/// <summary>
/// R5-6 production binding: the JWT subject is the Supabase auth user id, while the
/// caller supplies a staff id. Only an active, non-departed staff row linked to that
/// auth user may own the session.
/// </summary>
public sealed class LocalStaffAuthBinding(LocalDatabase database) : IStaffAuthBinding
{
    public Guid? AuthUserIdFor(Guid staffId)
    {
        using var context = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
        var staff = context.Staff.AsNoTracking().SingleOrDefault(row => row.Id == staffId);
        return staff is { IsActive: true, LeftOn: null } ? staff.AuthUserId : null;
    }
}