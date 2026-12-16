using Microsoft.EntityFrameworkCore;
using Salon.Data;

namespace Salon.ViewModels;

public sealed record RecentBill(Guid BillId, string BillNo, DateTimeOffset CreatedAt, decimal Total, string Status);

public sealed partial class ReceiptActions
{
    public IReadOnlyList<RecentBill> Recent(Guid sessionStaffId)
    {
        if (canRecord?.Invoke() == false) throw new CheckoutSaveException("Recent bills are unavailable in this licence state.");
        try
        {
            return database.ReadForWrite(() =>
            {
                using var db = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
                var branch = DeviceIdentityStore.GetRequired(db).BranchId;
                CheckoutActor.Require(db, sessionStaffId, branch);
                var now = (clock ?? TimeProvider.System).GetUtcNow();
                return db.Database.SqlQuery<RecentBill>($"""
                    select id as BillId, bill_no as BillNo, created_at as CreatedAt, total, status
                    from bills where branch_id = {branch}
                      and julianday(created_at) between julianday({now.AddHours(-24)}) and julianday({now})
                    order by julianday(created_at) desc, id desc limit 100
                    """).ToList();
            });
        }
        catch (DeviceIdentityException)
        {
            throw new CheckoutSaveException("Check this PC's device setup before loading recent bills.");
        }
        catch (Exception error) when (error is LocalWriteBusyException or Microsoft.Data.Sqlite.SqliteException)
        {
            throw new CheckoutSaveException("Recent bills are unavailable on this PC.");
        }
    }
}
