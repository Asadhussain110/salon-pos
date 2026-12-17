using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Salon.Sync;
using Salon.Core;
using Salon.Data;

namespace Salon.ViewModels;

public sealed record TillResult(Guid SessionId, decimal Counted, decimal Expected, decimal Variance, bool IsSnapshot, bool Late = false);

public sealed partial class TillViewModel
{
    public IReadOnlyList<PcSync> Pcs { get => field.Count > 0 && CanDisplay() ? field : []; private set; } = [];
    private string? warning;
    public string? SyncWarning => warning != null && CanDisplay() ? warning : null;
    private void SetPcs(IReadOnlyList<PcSync>? pcs)
    {
        Pcs = pcs ?? [];
        warning = pcs == null ? "unknown, this PC is offline" :
            string.Join(", ", pcs.Where(p => p.Pending != 0).Select(p => $"{p.Prefix}: {p.Pending?.ToString() ?? "unknown"}"));
    }

    public IReadOnlyList<Guid> OwnerAlerts
    {
        get
        {
            try
            {
                return Read((db, pc) => CheckoutActor.Require(db, actor, pc.BranchId) != "owner" ? Array.Empty<Guid>() :
                    db.Database.SqlQuery<Guid>($"""
                        select session_id as Value from late_till_results join till_sessions on id=session_id
                        where branch_id={pc.BranchId} and closed_at is not null order by closed_at desc
                        """).ToArray());
            }
            catch (Exception) { Fail(Failure); return []; }
        }
    }

    private sealed record CountStart(Guid Id, long Sequence, decimal Expected, bool Online);
    private CountStart? prepared;
    private TillResult? displayed;
    private DateTimeOffset displayedAt;
    private LateCash? Cached(Guid id) => Read((db, pc) => db.Database.SqlQuery<LateCash>($"""
        select expected_cash as Expected, variance, reconciled_at as ReconciledAt from late_till_results
        join till_sessions on id=session_id where session_id={id} and branch_id={pc.BranchId}
        """).SingleOrDefault());
    public TillResult? Result
    {
        get
        {
            if (displayed is not { } current) return null;
            try
            {
                return Cached(current.SessionId) is { } late && late.ReconciledAt > displayedAt
                    ? new(current.SessionId, current.Counted, late.Expected, late.Variance, false, true) : current;
            }
            catch (Exception) { Fail(Failure); return null; }
        }
        private set { displayed = value; displayedAt = default; }
    }
    public decimal? ExpectedBeforeCount => prepared != null && CanDisplay() ? prepared?.Expected : null;

    private static TillSession Find(SalonDbContext db, DeviceIdentity pc, Guid id) =>
        db.TillSessions.SingleOrDefault(x => x.BranchId == pc.BranchId && x.Id == id)
        ?? throw new Refusal("Refresh this branch's till sessions.");

    private long CheckDrawer(SalonDbContext db, DeviceIdentity pc, Guid id, bool online)
    {
        Require(db, true);
        var row = Find(db, pc, id);
        if (row.ClosedAt != null) throw new Refusal("This session is closed. Record corrections separately.");
        var now = clock.GetUtcNow();
        now = now.AddTicks(-(now.Ticks % 10));
        if (now <= row.OpenedAt || db.TillEntries.Where(x => x.BranchId == pc.BranchId)
            .Select(x => x.CreatedAt).AsEnumerable().Any(at => at >= now))
            throw new Refusal("Close after the last cash movement. Check the PC clock.");
        if (db.Outbox.Any(x => (online ? x.Status != "done" : x.Status == "dead") && OutboxUpdates.MoneyTables.Contains(x.Table)))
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

    public Task<bool> PrepareCloseAsync(Guid id, bool withdrawalsComplete, CancellationToken token = default, bool online = true) =>
        RunAsync(async () =>
        {
            prepared = null;
            if (!withdrawalsComplete) throw new Refusal("Record withdrawals before counting the drawer.");
            var seq = Read((db, pc) => CheckDrawer(db, pc, id, online));
            var session = online ? await Session(token) : null;
            var expected = await Expected(id, session, token);
            var pcs = session == null ? null : await server.BranchPcsAsync(Read((_, pc) => pc.BranchId), session, token);
            if (Read((db, pc) => CheckDrawer(db, pc, id, online)) != seq)
                throw new Refusal("The drawer changed. Start the count again.");
            SetPcs(pcs);
            prepared = new(id, seq, expected, online);
            return true;
        });

    private Task<decimal> Expected(Guid id, ActorSession? session, CancellationToken token) =>
        session != null ? server.TillExpectedAsync(id, session, token) :
            Task.FromResult(Read((_, _) => LocalMirrors.TillExpected(database, id).ExpectedCash));

    public Task<bool> CloseAsync(Guid id, decimal counted, int[] counts, CancellationToken token = default) =>
        RunAsync(async () =>
        {
            var start = prepared;
            prepared = null;
            if (start?.Id != id) throw new Refusal("Confirm withdrawals and refresh before counting.");
            Read((db, pc) => CheckDrawer(db, pc, id, start.Online));
            var notes = Count(counted, counts);
            var session = start.Online ? await Session(token) : null;
            var expected = await Expected(id, session, token);
            if (session != null && !Pcs.SequenceEqual(await server.BranchPcsAsync(Read((_, pc) => pc.BranchId), session, token)))
                throw new Refusal("PC sync counts changed. Review them before closing.");
            token.ThrowIfCancellationRequested();
            var variance = TillMath.Variance(counted, expected);
            var saved = Write(true, (tx, pc, at) =>
            {
                var db = tx.Context;
                if (expected != start.Expected || CheckDrawer(db, pc, id, start.Online) != start.Sequence)
                    throw new Refusal("The drawer changed. Start the count again.");
                var row = Find(db, pc, id);
                var note = string.IsNullOrEmpty(warning) ? row.Note :
                    $"{row.Note} [Sync warning: {warning}]".TrimStart();
                db.Entry(row).CurrentValues.SetValues(new
                {
                    ClosedAt = at, ClosedBy = actor, ClosingCashCounted = counted,
                    Note = note, ClosingDenominations = JsonSerializer.Serialize(notes)
                });
                // D4 allowlist strips local snapshot fields. Only SQL computes the final F8 result.
                tx.Enqueue("till_sessions", "update", id, new
                {
                    ClosedAt = at, ClosedBy = actor, ClosingCashCounted = counted, ClosingDenominations = notes,
                    Note = note, LocalExpected = expected, LocalVariance = variance, LocalDeviceId = pc.DeviceId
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
                Result = new(id, counted, result.Expected, result.Variance, false, result.Late);
                displayedAt = result.At;
            }
            else if (Cached(id) is { } late)
                Result = new(id, counted, late.Expected, late.Variance, false, true);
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

    private sealed record LateCash(decimal Expected, decimal Variance, DateTimeOffset ReconciledAt);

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
