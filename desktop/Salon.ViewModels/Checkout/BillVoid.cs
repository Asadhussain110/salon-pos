using Microsoft.EntityFrameworkCore;
using Salon.Data;
using Salon.Services.Auth;

namespace Salon.ViewModels;

public sealed partial class ReceiptActions
{
    public const string VoidConfirmation =
        "Credit is reversed. The server returns stock. Refund cash from the current till session.";

    public async Task VoidAsync(Guid billId, Guid sessionStaffId, string reason,
        Func<(Guid Manager, string Pin)?>? prompt = null)
    {
        if (reason is not { Length: <= 256 } ||
            string.IsNullOrWhiteSpace(reason = string.Concat(reason.Where(ch => !char.IsControl(ch))).Trim()))
            throw new CheckoutSaveException("Enter a void reason of up to 256 characters.");
        try
        {
            var role = database.ReadForWrite(() =>
            {
                using var db = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
                return CheckoutActor.Require(db, sessionStaffId, DeviceIdentityStore.GetRequired(db).BranchId);
            });
            if (role == "helper")
            {
                var service = elevation?.Invoke() ?? throw new PinElevationException();
                var credential = prompt?.Invoke() ?? throw new PinElevationException();
                await service.RunElevatedAsync(sessionStaffId, ElevatedAction.Void, credential.Manager,
                    credential.Pin, manager => Task.FromResult(Commit(manager.StaffId)));
            }
            else Commit(sessionStaffId);
        }
        catch (Exception error) when (error is not (CheckoutSaveException or PinElevationException))
        {
            throw new CheckoutSaveException("Bill could not be voided on this PC.");
        }

        bool Commit(Guid actor)
        {
            using var session = LocalWriteSession.Begin(database, actor);
            var db = session.Context;
            if (canRecord?.Invoke() == false) throw new CheckoutSaveException("Void unavailable in this licence state.");
            var branch = DeviceIdentityStore.GetRequired(db).BranchId;
            if (CheckoutActor.Require(db, actor, branch) is not ("manager" or "owner") ||
                (actor != sessionStaffId && CheckoutActor.Require(db, sessionStaffId, branch) != "helper"))
                throw new PinElevationException();
            var bill = db.Bills.SingleOrDefault(b => b.Id == billId && b.BranchId == branch)
                ?? throw new CheckoutSaveException("The saved bill is unavailable.");
            if (bill.Status == "void")
            {
                if (bill.VoidReason?.Trim() == reason) return false;
                throw new CheckoutSaveException("This bill was voided with a different reason.");
            }
            if (db.ReceivablePayments.Any(p => p.BillId == billId) || db.ReceivableWriteoffs.Any(w => w.BillId == billId))
                throw new CheckoutSaveException("Cannot void a bill with a dues payment or write-off.");
            var at = (clock ?? TimeProvider.System).GetUtcNow();
            var patch = new { Status = "void", VoidReason = reason, VoidedBy = actor, VoidedAt = at };
            db.Entry(bill).CurrentValues.SetValues(patch);
            var parent = db.Outbox.Where(x => x.Table == "bills" && x.RecordId == billId &&
                x.Op == "insert" && x.Status != "done").Select(x => (Guid?)x.Id).SingleOrDefault();
            session.Enqueue("bills", "update", billId, patch, parent);
            db.Database.ExecuteSqlInterpolated($"""
                insert into bill_void_audit (bill_id, initiated_by, actor_staff_id, created_at)
                values ({billId}, {sessionStaffId}, {actor}, {at})
                """);
            session.Commit();
            return true;
        }
    }
}
