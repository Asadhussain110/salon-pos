using Salon.Core;
using Salon.Sync;

namespace Salon.ViewModels;

public sealed record TillHistory(Guid Id, DateTimeOffset ClosedAt, decimal Counted, bool Approved, bool Late)
{
    public string Label => $"{WindowViewModel.Karachi(ClosedAt)}   Rs {MoneyFormatter.Format(Counted)}" +
        (Approved ? "   Approved" : "   Awaiting approval") + (Late ? "   Late records" : "");
}

public sealed partial class TillViewModel
{
    internal bool SupersededOpening(Guid? winner) => Read((db, pc) =>
        db.Outbox.Any(o => o.Table == "till_sessions" && o.Op == "insert" && o.ErrorClass == "superseded" &&
            o.ErrorMessage == winner.ToString() && db.TillSessions.Any(s => s.Id == o.RecordId && s.BranchId == pc.BranchId)));

    internal (bool Main, bool Pending, int Dead, TillHistory[] History) Overview()
    {
        return Read((db, pc) =>
        {
            var alerts = LateSessions(db, pc.BranchId).ToHashSet();
            var dead = db.Outbox.Count(x => x.Status == "dead" && OutboxUpdates.MoneyTables.Contains(x.Table));
            var main = db.Devices.Any(x => x.Id == pc.DeviceId && x.IsMainTillPc);
            var pending = db.Outbox.Any(x => x.Status != "done" && OutboxUpdates.MoneyTables.Contains(x.Table));
            var rows = Accepted(db).Where(x => x.BranchId == pc.BranchId && x.ClosedAt != null)
                .Select(x => new { x.Id, x.ClosedAt, x.ClosingCashCounted, x.ApprovedAt }).AsEnumerable()
                .OrderByDescending(x => x.ClosedAt)
                .Select(x => new TillHistory(x.Id, x.ClosedAt!.Value, x.ClosingCashCounted!.Value,
                    x.ApprovedAt != null, alerts.Contains(x.Id))).ToArray();
            return (main, pending, dead, rows);
        });
    }
}
