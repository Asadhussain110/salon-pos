using Microsoft.EntityFrameworkCore;
using Salon.Data;

namespace Salon.ViewModels;

public sealed record RecentBill(Guid BillId, string BillNo, DateTimeOffset CreatedAt, decimal Total, string Status);

public sealed partial class ReceiptActions
{
    public IReadOnlyList<RecentBill> Recent(Guid sessionStaffId)
    {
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
        catch (Exception)
        {
            throw new CheckoutSaveException("Recent bills are unavailable on this PC.");
        }
    }
}
