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

    private static Guid[] LateSessions(SalonDbContext db, Guid branch) => db.Database.SqlQuery<Guid>($"""
        select session_id as Value from late_till_results join till_sessions on id=session_id
        where branch_id={branch} and closed_at is not null order by closed_at desc
        """).ToArray();

    public IReadOnlyList<Guid> OwnerAlerts
    {
        get
        {
            try
            {
                return Read((db, pc) => CheckoutActor.Require(db, actor, pc.BranchId) != "owner" ? Array.Empty<Guid>() :
                    LateSessions(db, pc.BranchId));
            }
            catch (Exception) { Fail(Failure); return []; }
        }
    }

    private sealed record CountStart(Guid Id, long Sequence, decimal Expected, bool Online);
    private CountStart? prepared;
    private TillResult? displayed;
    private DateTimeOffset displayedAt;
    private LateCash? Cached(Guid id) => Read((db, pc) => db.Database.SqlQuery<LateCash>($"""
        select expected_cash as Expected, variance, reconciled_at as ReconciledAt, session_id=id as Late from late_till_results
        join till_sessions on (id=session_id or 'regular/'||id=session_id)
        where id={id} and branch_id={pc.BranchId} order by Late desc limit 1
        """).SingleOrDefault());
    public TillResult? Result
    {
        get
        {
            if (displayed is not { } current) return null;
            try
            {
                return Cached(current.SessionId) is { } late && late.ReconciledAt > displayedAt
                    ? new(current.SessionId, current.Counted, late.Expected, late.Variance, false, late.Late) : current;
            }
            catch (Exception) { Fail(Failure); return null; }
        }
        private set { displayed = value; displayedAt = default; }
    }
    public decimal? ExpectedBeforeCount => prepared != null && CanDisplay() ? prepared?.Expected : null;

    private static TillSession Find(SalonDbContext db, DeviceIdentity pc, Guid id) =>
        Accepted(db).SingleOrDefault(x => x.BranchId == pc.BranchId && x.Id == id)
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

    private bool ReadError(SalonRestException error) =>
        Fail(SyncFailureClassifier.Classify(error, error.Table, error.LicenseLocked) switch
        {
            SyncFailureKind.Auth => "Sign in with branch manager or owner access.",
            SyncFailureKind.License => "License locked. Check the license status.",
            SyncFailureKind.Network => "Check the connection and try again.",
            _ => "The server refused the till request. Refresh the session."
        });

    private async Task<bool> RunAsync(Func<Task<bool>> run)
    {
        if (IsLoading) return false;
        IsLoading = true;
        Error = null;
        Result = null;
        try { return await run(); }
        catch (Refusal error) { return Fail(error.Message); }
        catch (SalonRestException error) { return ReadError(error); }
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
            PausedClose = local is { ErrorClass: "auth", Status: "pending" } && local.ActorStaffId != actor;
            if (online && (local == null || local.Status == "done"))
            {
                var result = await server.TillResultAsync(id, await Session(token), token);
                Read((db, pc) => Find(db, pc, id));
                Result = new(id, counted, result.Expected, result.Variance, false, result.Late);
                displayedAt = result.At;
            }
            else if (Cached(id) is { } late)
                Result = new(id, counted, late.Expected, late.Variance, false, late.Late);
            else if (local != null)
            {
                using var doc = JsonDocument.Parse(local.Payload);
                decimal Value(string name) => decimal.Parse(doc.RootElement.GetProperty(name).GetString()!, CultureInfo.InvariantCulture);
                Result = new(id, counted, Value("local_expected"), Value("local_variance"), true);
            }
            else throw new Refusal("Connect to load the closing result.");
            if (local?.ErrorClass == "auth") Error = AccessLost;
            if (local?.Status == "dead") Error = "Close sync failed. Resolve the conflict.";
            return true;
        });

    internal bool PausedClose { get; private set; }
    private const string AccessLost = "Close paused. Check branch access or have another manager complete this count on the main PC.";

    internal Task<bool> CompleteAsync(Guid id, CancellationToken token) => RunAsync(async () =>
    {
        var session = await Session(token);
        using var saved = JsonDocument.Parse(await server.FetchRowAsync("till_sessions", id, session, token));
        if (saved.RootElement.GetProperty("closed_at").ValueKind != JsonValueKind.Null)
            throw new Refusal("Already closed on the server. Check the saved count before resolving.");
        await server.TillExpectedAsync(id, session, token);
        token.ThrowIfCancellationRequested();
        return Write(true, (tx, pc, _) =>
        {
            var db = tx.Context;
            var row = Find(db, pc, id);
            if (CloseMessage(db, id) is not { Status: "pending", ErrorClass: "auth" } prior ||
                row.ClosedBy != prior.ActorStaffId || actor == prior.ActorStaffId)
                throw new Refusal("Close changed or needs another manager. Refresh the till.");
            var body = System.Text.Json.Nodes.JsonNode.Parse(prior.Payload)!;
            body["closed_by"] = actor;
            var next = OutboxMessage.Create("till_sessions", "update", id, body.ToJsonString(), actor, prior.DependsOn);
            db.Outbox.Add(next);
            db.Entry(row).Property(x => x.ClosedBy).CurrentValue = actor;
            db.Entry(prior).CurrentValues.SetValues(prior with { Status = "done", ErrorClass = "superseded",
                ErrorMessage = next.Id.ToString() });
            db.Outbox.Where(x => x.DependsOn == prior.Id && x.Status == "pending")
                .ExecuteUpdate(s => s.SetProperty(x => x.DependsOn, next.Id));
        });
    });

    private sealed record LateCash(decimal Expected, decimal Variance, DateTimeOffset ReconciledAt, bool Late);

    public bool Approve(Guid id) => Write(false, (tx, pc, at) =>
    {
        var db = tx.Context;
        var row = Find(db, pc, id);
        if (row.ClosedAt == null || row.ClosedAt > at) throw new Refusal("Check the closing time before approval.");
        var parent = CloseMessage(db, id);
        if (parent?.ErrorClass == "auth") throw new Refusal(AccessLost);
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
