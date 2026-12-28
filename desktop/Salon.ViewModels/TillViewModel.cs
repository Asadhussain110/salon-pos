using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Salon.Core;
using Salon.Data;
using Salon.Sync;

namespace Salon.ViewModels;

public sealed record TillState(Guid? SessionId, decimal? Prefill, decimal? Expected, bool Offline,
    bool Overdue, IReadOnlyDictionary<string, decimal> NonCash, DateTimeOffset? OpenedAt = null, decimal Opening = 0, decimal TopUps = 0, decimal Withdrawals = 0);

public sealed partial class TillViewModel(LocalDatabase database, Guid actor, TimeProvider clock,
    Func<bool> canWrite, IActorSessionProvider sessions, SalonRestClient server)
{
    // A pull can revoke access while a count or a previous result is still on screen.
    private bool CanDisplay()
    {
        try { return Read((_, _) => true); }
        catch (Exception) { return Fail(Failure); }
    }
    public TillState? State { get => field != null && CanDisplay() ? field : null; private set; }
    public string? Error { get; private set; }
    public bool IsLoading { get; private set; }
    public bool IsEmpty => State is { SessionId: null };
    public string CashLabel => prepared?.Online == false || Result?.IsSnapshot == true || State?.Offline == true ? "ESTIMATE" : "Expected cash";
    private const string Failure = "Till operation failed. Check sync and try again.";
    private sealed class Refusal(string message) : Exception(message);

    internal static string RequireRole(SalonDbContext db, Guid actor, Guid branch)
    {
        var role = CheckoutActor.Require(db, actor, branch);
        return role is "manager" or "owner" ? role : throw new Refusal("Manager or owner required.");
    }

    private DeviceIdentity Require(SalonDbContext db, bool main)
    {
        var pc = DeviceIdentityStore.GetRequired(db);
        RequireRole(db, actor, pc.BranchId);
        if (main && !db.Devices.Any(d => d.Id == pc.DeviceId && d.IsMainTillPc))
            throw new Refusal("Use the main till PC.");
        return pc;
    }

    private T Read<T>(Func<SalonDbContext, DeviceIdentity, T> read) => database.ReadForWrite(() =>
    {
        using var db = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
        return read(db, Require(db, false));
    });

    private bool Fail(string message)
    {
        Error = message;
        State = null;
        Result = null;
        Pcs = [];
        warning = null;
        prepared = null;
        return false;
    }

    private bool Write(bool main, Action<LocalWriteSession, DeviceIdentity, DateTimeOffset> action)
    {
        State = null;
        prepared = null;
        Error = null;
        try
        {
            using var tx = LocalWriteSession.Begin(database, actor);
            if (!canWrite()) throw new Refusal("Till changes are unavailable.");
            var now = clock.GetUtcNow();
            action(tx, Require(tx.Context, main), now.AddTicks(-(now.Ticks % 10))); // PostgreSQL microseconds
            tx.Commit();
            return true;
        }
        catch (Refusal error) { return Fail(error.Message); }
        catch (Exception) { return Fail(Failure); }
    }

    private static Dictionary<int, int> Count(decimal amount, int[] notes)
    {
        if (amount is < 0 or >= 10000000000m || notes is null ||
            notes.Length != Denominations.Denoms.Length || notes.Any(n => n < 0) || !Denominations.Matches(amount, notes))
            throw new Refusal("Check the amount and denomination totals.");
        return Denominations.Denoms.Select((value, i) => ((int)value, notes[i]))
            .Where(pair => pair.Item2 > 0).ToDictionary();
    }

    private static IQueryable<TillSession> Accepted(SalonDbContext db) =>
        db.TillSessions.Where(s => !db.Outbox.Any(o => o.Table == "till_sessions" && o.Op == "insert" &&
            o.RecordId == s.Id && o.ErrorClass == "superseded"));

    internal static TillSession? Current(SalonDbContext db, Guid branch) =>
        Accepted(db).SingleOrDefault(s => s.BranchId == branch && s.ClosedAt == null);

    private static TillSession? Previous(SalonDbContext db, Guid branch) =>
        Accepted(db).Where(s => s.BranchId == branch && s.ClosedAt != null)
            .AsEnumerable().MaxBy(s => s.ClosedAt);

    public bool Open(decimal amount, int[] counts, string? reason = null) => Write(true, (tx, pc, at) =>
    {
        var db = tx.Context;
        var last = Previous(db, pc.BranchId);
        if (Current(db, pc.BranchId) != null || at < last?.ClosedAt)
            throw new Refusal("Check the current session and PC clock.");
        if (last != null && amount != last.ClosingCashCounted && string.IsNullOrWhiteSpace(reason))
            throw new Refusal("Enter a reason for the opening difference.");
        if (reason is { Length: > 256 } || reason?.Any(char.IsControl) == true)
            throw new Refusal("Use a single line of up to 256 characters.");
        var prior = last == null ? null : db.Outbox.Where(x => x.Table == "till_sessions" &&
            x.RecordId == last.Id && x.Op == "update" && x.Status != "done")
            .AsEnumerable().FirstOrDefault(x => x.Payload.Contains("\"closed_at\"", StringComparison.Ordinal));
        if (prior?.Status == "dead") throw new Refusal("Resolve the previous close first.");
        var notes = Count(amount, counts);
        var row = new TillSession(UuidV7.NewGuid(), pc.BranchId, pc.DeviceId, at, actor, amount,
            JsonSerializer.Serialize(notes), null, null, null, null, null, null, reason?.Trim(), at, default, default);
        db.TillSessions.Add(row);
        tx.Enqueue("till_sessions", "insert", row.Id, new
        {
            row.Id, row.BranchId, row.DeviceId, row.OpenedAt, row.OpenedBy, row.OpeningCash,
            OpeningDenominations = notes, row.Note, row.CreatedAt
        }, prior?.Id);
    });

    public bool TopUp(Guid session, decimal amount, int[] counts) => Entry(session, amount, true, counts);
    public bool Withdraw(Guid session, decimal amount) => Entry(session, amount, false, []);

    private bool Entry(Guid session, decimal amount, bool incoming, int[] counts) => Write(false, (tx, pc, at) =>
    {
        var db = tx.Context;
        var current = Current(db, pc.BranchId);
        if (current == null || current.Id != session || at < current.OpenedAt)
            throw new Refusal("Check the open session and PC clock.");
        if (amount is <= 0 or >= 10000000000m || BillMath.Round2(amount) != amount)
            throw new Refusal("Enter a positive amount with up to two decimal places.");
        var parent = CheckoutSaveService.PendingInsert(db, "till_sessions", session);
        if (parent?.Status == "dead") throw new Refusal("Resolve the session sync error first.");
        var notes = incoming ? Count(amount, counts) : null;
        var row = new TillEntry(UuidV7.NewGuid(), pc.BranchId, pc.DeviceId,
            incoming ? "owner_cash_in" : "owner_withdrawal", amount,
            notes == null ? null : JsonSerializer.Serialize(notes), null, at, actor, default);
        db.TillEntries.Add(row);
        tx.Enqueue("till_entries", "insert", row.Id, new
        {
            row.Id, row.BranchId, row.DeviceId, row.Kind, row.Amount,
            Denominations = notes, row.CreatedAt, row.CreatedBy
        }, parent?.Id);
    });

    private async Task<ActorSession> Session(CancellationToken token)
    {
        var session = await sessions.GetSessionAsync(actor, token);
        return session?.ActorStaffId == actor ? session : throw new Refusal("Sign in online to refresh the till.");
    }

    public async Task<bool> RefreshAsync(bool online, CancellationToken token = default)
    {
        if (IsLoading) return false;
        IsLoading = true;
        State = null;
        prepared = null;
        Error = null;
        try
        {
            var current = Read((db, pc) => Current(db, pc.BranchId));
            if (!online) SetPcs(null);
            else { Pcs = []; warning = null; }
            decimal? expected = null;
            if (online && current != null)
                expected = await server.TillExpectedAsync(current.Id, await Session(token), token);
            State = Read((db, pc) =>
            {
                var row = Current(db, pc.BranchId);
                if (row?.Id != current?.Id) throw new Refusal("Session changed. Refresh the till.");
                if (row == null)
                    return new TillState(null, Previous(db, pc.BranchId)?.ClosingCashCounted, null, !online, false,
                        new Dictionary<string, decimal>());
                var nonCash = db.BillPayments.Where(p => p.BranchId == pc.BranchId && p.Method != "cash" &&
                    !db.Bills.Any(b => b.Id == p.BillId && b.Status == "void"))
                    .AsEnumerable().Where(p => p.CreatedAt >= row.OpenedAt)
                    .GroupBy(p => p.Method).ToDictionary(g => g.Key, g => g.Sum(p => p.Amount));
                var movements = db.TillEntries.Where(e => e.BranchId == pc.BranchId).AsEnumerable()
                    .Where(e => e.CreatedAt >= row.OpenedAt).ToArray();
                return new TillState(row.Id, null, expected ?? LocalMirrors.TillExpected(database, row.Id).ExpectedCash,
                    !online, clock.GetUtcNow() - row.OpenedAt > TimeSpan.FromHours(24), nonCash,
                    row.OpenedAt, row.OpeningCash, movements.Where(e => e.Kind == "owner_cash_in").Sum(e => e.Amount),
                    movements.Where(e => e.Kind == "owner_withdrawal").Sum(e => e.Amount));
            });
            return true;
        }
        catch (Refusal error) { return Fail(error.Message); }
        catch (SalonRestException error) { return ReadError(error); }
        catch (Exception) { return Fail(Failure); }
        finally { IsLoading = false; }
    }
}
