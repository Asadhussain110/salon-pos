using System.Globalization;
using System.Text.Json;
using Salon.Core;
using Salon.Data;

namespace Salon.ViewModels;

public sealed record TillResult(Guid SessionId, decimal Counted, decimal Expected, decimal Variance, bool IsSnapshot);

public sealed partial class TillViewModel
{
    private sealed record CountStart(Guid Id, long Sequence, decimal Expected);
    private CountStart? prepared;
    public TillResult? Result { get; private set; }
    public decimal? ExpectedBeforeCount => prepared?.Expected;

    private static TillSession Find(SalonDbContext db, DeviceIdentity pc, Guid id) =>
        db.TillSessions.SingleOrDefault(x => x.BranchId == pc.BranchId && x.Id == id)
        ?? throw new Refusal("Refresh this branch's till sessions.");

    private long CheckDrawer(SalonDbContext db, DeviceIdentity pc, Guid id)
    {
        Require(db, true);
        var row = Find(db, pc, id);
        if (row.ClosedAt != null) throw new Refusal("This session is closed. Record corrections separately.");
        var now = clock.GetUtcNow();
        now = now.AddTicks(-(now.Ticks % 10));
        if (now <= row.OpenedAt || db.TillEntries.Where(x => x.BranchId == pc.BranchId)
            .Select(x => x.CreatedAt).AsEnumerable().Any(at => at >= now))
            throw new Refusal("Close after the last cash movement. Check the PC clock.");
        string[] money = ["till_sessions", "till_entries", "bills", "bill_payments", "bill_items", "expenses",
            "payable_payments", "receivable_payments", "staff_advances"];
        if (db.Outbox.Any(x => x.Status != "done" && money.Contains(x.Table)))
            throw new Refusal("Sync this PC's money records before closing.");
        return db.Outbox.Max(x => (long?)x.Seq) ?? 0;
    }

    private async Task<bool> RunAsync(Func<Task<bool>> run)
    {
        if (IsLoading) return false;
        IsLoading = true;
        Error = null;
        Result = null;
        try { return await run(); }
        catch (Refusal error) { return Fail(error.Message); }
        catch (Exception) { return Fail(Failure); }
        finally { IsLoading = false; }
    }

    public Task<bool> PrepareCloseAsync(Guid id, bool withdrawalsComplete, CancellationToken token = default) =>
        RunAsync(async () =>
        {
            prepared = null;
            if (!withdrawalsComplete) throw new Refusal("Record withdrawals before counting the drawer.");
            var seq = Read((db, pc) => CheckDrawer(db, pc, id));
            var expected = await server.TillExpectedAsync(id, await Session(token), token);
            if (Read((db, pc) => CheckDrawer(db, pc, id)) != seq)
                throw new Refusal("The drawer changed. Start the count again.");
            prepared = new(id, seq, expected);
            return true;
        });

    public Task<bool> CloseAsync(Guid id, decimal counted, int[] counts, CancellationToken token = default) =>
        RunAsync(async () =>
        {
            var start = prepared;
            prepared = null;
            if (start?.Id != id) throw new Refusal("Confirm withdrawals and refresh before counting.");
            Read((db, pc) => CheckDrawer(db, pc, id));
            var notes = Count(counted, counts);
            var expected = await server.TillExpectedAsync(id, await Session(token), token);
            token.ThrowIfCancellationRequested();
            var variance = TillMath.Variance(counted, expected);
            var saved = Write(true, (tx, pc, at) =>
            {
                var db = tx.Context;
                if (expected != start.Expected || CheckDrawer(db, pc, id) != start.Sequence)
                    throw new Refusal("The drawer changed. Start the count again.");
                var row = Find(db, pc, id);
                db.Entry(row).CurrentValues.SetValues(new
                {
                    ClosedAt = at, ClosedBy = actor, ClosingCashCounted = counted,
                    ClosingDenominations = JsonSerializer.Serialize(notes)
                });
                // D4 allowlist strips local snapshot fields. Only SQL computes the final F8 result.
                tx.Enqueue("till_sessions", "update", id, new
                {
                    ClosedAt = at, ClosedBy = actor, ClosingCashCounted = counted, ClosingDenominations = notes,
                    LocalExpected = expected, LocalVariance = variance, LocalDeviceId = pc.DeviceId
                });
            });
            if (saved) Result = new(id, counted, expected, variance, true);
            return saved;
        });

    private static OutboxMessage? CloseMessage(SalonDbContext db, Guid id) =>
        db.Outbox.Where(x => x.Table == "till_sessions" && x.RecordId == id && x.Op == "update")
            .OrderByDescending(x => x.Seq).AsEnumerable()
            .FirstOrDefault(x => x.Payload.Contains("\"local_variance\"", StringComparison.Ordinal));

    public Task<bool> LoadResultAsync(Guid id, bool online, CancellationToken token = default) =>
        RunAsync(async () =>
        {
            var counted = Read((db, pc) => Find(db, pc, id).ClosingCashCounted)
                ?? throw new Refusal("Close the session first.");
            var local = Read((db, pc) => CloseMessage(db, id));
            if (online && (local == null || local.Status == "done"))
            {
                var result = await server.TillResultAsync(id, await Session(token), token);
                Read((db, pc) => Find(db, pc, id));
                Result = new(id, counted, result.Expected, result.Variance, false);
            }
            else if (local != null)
            {
                using var doc = JsonDocument.Parse(local.Payload);
                decimal Value(string name) => decimal.Parse(doc.RootElement.GetProperty(name).GetString()!, CultureInfo.InvariantCulture);
                Result = new(id, counted, Value("local_expected"), Value("local_variance"), true);
                if (local.Status == "dead") Error = "Close sync failed. Resolve the conflict.";
            }
            else throw new Refusal("Connect to load the closing result.");
            return true;
        });

    public bool Approve(Guid id) => Write(false, (tx, pc, at) =>
    {
        var db = tx.Context;
        var row = Find(db, pc, id);
        if (row.ClosedAt == null || row.ClosedAt > at) throw new Refusal("Check the closing time before approval.");
        var parent = CloseMessage(db, id);
        if (parent?.Status == "dead" || db.Outbox.Any(x => x.Table == "till_sessions" &&
            x.RecordId == id && x.Status == "dead")) throw new Refusal("Resolve the session sync error first.");
        if (row.ApprovedAt != null)
        {
            if (row.ApprovedBy != actor) throw new Refusal("Already approved by another staff member.");
            return;
        }
        var patch = new { ApprovedBy = actor, ApprovedAt = at, LocalDeviceId = pc.DeviceId };
        db.Entry(row).CurrentValues.SetValues(patch);
        tx.Enqueue("till_sessions", "update", id, patch, parent?.Status == "done" ? null : parent?.Id);
    });
}
