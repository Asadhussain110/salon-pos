using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Salon.Core;
using Salon.Data;
using Salon.Services.Checkout;

namespace Salon.ViewModels;

public sealed class DrawerService(LocalDatabase database, IDrawer drawer, Func<bool> enabled,
    Func<bool> configured, TimeProvider? clock = null)
{
    public bool Available => enabled() && configured();

    internal bool OpenAfterCash()
    {
        try
        {
            if (Available) drawer.Open();
            return true;
        }
        catch (Exception) { return false; }
    }

    public bool OpenManually(Guid actor)
    {
        if (!Available || actor == Guid.Empty) return false;
        try
        {
            using (var session = LocalWriteSession.Begin(database, actor))
            {
                var device = DeviceIdentityStore.GetRequired(session.Context);
                var role = CheckoutActor.Require(session.Context, actor, device.BranchId);
                if (role is not ("manager" or "owner")) return false;
                session.Context.DrawerOpens.Add(new DrawerOpen(UuidV7.NewGuid(), device.DeviceId, actor,
                    (clock ?? TimeProvider.System).GetUtcNow()));
                session.Commit();
            }
        }
        catch (CheckoutSaveException) { return false; }
        catch (Exception error) when (error is DbUpdateException or SqliteException or DeviceIdentityException or LocalWriteBusyException)
        {
            throw new CheckoutSaveException("Drawer activity could not be recorded on this PC.");
        }
        if (!OpenAfterCash()) throw new CheckoutSaveException("Cash drawer could not be opened.");
        return true;
    }
}
