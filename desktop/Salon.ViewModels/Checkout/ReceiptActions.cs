using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Salon.Data;
using Salon.Core;
using Salon.Services.Checkout;

namespace Salon.ViewModels;

public sealed partial class ReceiptActions(LocalDatabase database, Func<bool> thermalEnabled,
    TimeProvider? clock = null, Func<bool>? canRecord = null, Func<Salon.Services.Auth.PinElevationService?>? elevation = null)
{
    public void Print(Guid billId, Guid actor, IReceiptPrinter printer, bool thermal)
    {
        if (thermal && !thermalEnabled()) throw new CheckoutSaveException("Thermal printing is disabled.");
        var lines = Record(billId, actor, "print", (db, bill, items, settings, salon) =>
            ReceiptRenderer.Render(bill, items,
                db.BillPayments.AsNoTracking().Where(row => row.BillId == bill.Id).OrderBy(row => row.Id).ToList(),
                settings, salon));
        try { printer.Print(lines); }
        catch (Exception) { throw new CheckoutSaveException("Receipt could not be printed."); }
    }

    private T Record<T>(Guid billId, Guid actor, string channel,
        Func<SalonDbContext, Bill, IReadOnlyList<BillItem>, SalonSettings?, string, T> prepare)
    {
        if (canRecord?.Invoke() == false) throw new CheckoutSaveException("Bill activity is unavailable in this licence state.");
        try
        {
            using var session = LocalWriteSession.Begin(database, actor);
            var db = session.Context;
            var device = DeviceIdentityStore.GetRequired(db);
            CheckoutActor.Require(db, actor, device.BranchId);
            var bill = db.Bills.AsNoTracking().SingleOrDefault(row => row.Id == billId && row.BranchId == device.BranchId)
                ?? throw new CheckoutSaveException("The saved bill is unavailable.");
            var items = db.BillItems.AsNoTracking().Where(row => row.BillId == billId).OrderBy(row => row.Id).ToList();
            var result = prepare(db, bill, items, db.SalonSettings.AsNoTracking().SingleOrDefault(),
                db.AppState.AsNoTracking().Select(row => row.SalonName).SingleOrDefault() ?? "Salon");
            var parent = db.Outbox.Where(row => row.Table == "bills" && row.RecordId == billId &&
                row.Op == "insert" && row.Status != "done").Select(row => (Guid?)row.Id).SingleOrDefault();
            var share = new BillShare(UuidV7.NewGuid(), billId, device.BranchId, device.DeviceId, channel, null,
                (clock ?? TimeProvider.System).GetUtcNow(), actor, default);
            session.Add(share, "bill_shares", "insert", share.Id, parent);
            session.Commit();
            return result;
        }
        catch (Exception error) when (error is DbUpdateException or SqliteException or DeviceIdentityException
            or LocalWriteBusyException or ArgumentException)
        {
            throw new CheckoutSaveException("Bill activity could not be recorded on this PC.");
        }
    }
}

internal static class CheckoutActor
{
    public static string Require(SalonDbContext db, Guid actor, Guid branch) =>
        db.Staff.Where(row => row.Id == actor && row.IsActive && row.LeftOn == null &&
                db.StaffBranches.Any(assignment => assignment.StaffId == row.Id && assignment.BranchId == branch))
            .Select(row => row.Role).SingleOrDefault()
        ?? throw new CheckoutSaveException("Active staff assigned to this branch are required.");
}
