using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Salon.Data;

namespace Salon.Sync;

/// <summary>Single-owner D4 push worker with idempotent crash recovery and per-row failure isolation.</summary>
public sealed class OutboxPushWorker : IOutboxPushRunner
{
    private readonly LocalDatabase _database;
    private readonly IActorSessionProvider _sessions;
    private readonly ISalonRestClient _rest;
    private readonly TimeProvider _time;
    private readonly Random _random;
    private readonly SyncActivity? _activity;
    private bool _checkedExclusions;
    private readonly HashSet<Guid> _pausedActors = [];

    public OutboxPushWorker(LocalDatabase database, IActorSessionProvider sessions, ISalonRestClient rest,
        TimeProvider? timeProvider = null, Random? random = null, SyncActivity? activity = null)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _rest = rest ?? throw new ArgumentNullException(nameof(rest));
        _time = timeProvider ?? TimeProvider.System;
        _random = random ?? Random.Shared;
        _activity = activity;
    }

    public string? Banner { get; private set; }
    public bool LicensePaused { get; private set; }
    public bool IsActorPaused(Guid actor) => _pausedActors.Contains(actor);
    public void ResumeActor(Guid actor) { _pausedActors.Remove(actor); Banner = null; }
    public void ResumeLicenseAfterTokenRefresh() { LicensePaused = false; Banner = null; }
    public void ResetInflightAfterInterruption()
    {
        using var transaction = _database.Connection.BeginTransaction(deferred: false);
        using var command = _database.Connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "update outbox set status='pending', error_class=null, error_message=null where status='inflight';";
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    public async Task<int> PushPendingAsync(CancellationToken cancellationToken = default)
    {
        // Recover unreviewed exclusions left dead by pre-7.5 installations.
        if (!LicensePaused && !_checkedExclusions)
        {
            using var db = new SalonDbContext(_database.CreateContextOptions<SalonDbContext>());
            var reviewed = db.Database.SqlQuery<long>($"select outbox_seq as Value from dead_letter_resolutions");
            db.Outbox.Where(x => x.Table == "till_sessions" && x.Op == "insert" && x.Status == "dead" &&
                x.ErrorClass == "validation" && x.ErrorMessage != null &&
                x.ErrorMessage.Contains("till_sessions_branch_id_tstzrange_excl") && !reviewed.Contains(x.Seq))
                .ExecuteUpdate(s => s.SetProperty(x => x.Status, "pending")
                    .SetProperty(x => x.ErrorClass, (string?)null).SetProperty(x => x.ErrorMessage, (string?)null));
            db.Outbox.Where(x => x.Table == "ledger_accounts" && x.Status == "dead" &&
                x.ErrorClass == "conflict" && !reviewed.Contains(x.Seq))
                .ExecuteUpdate(s => s.SetProperty(x => x.Status, "pending"));
            _checkedExclusions = true;
        }
        var sent = 0; var refreshedSessions = new Dictionary<Guid, ActorSession>();
        while (!LicensePaused)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = await NextBatchAsync(cancellationToken);
            if (batch.Count == 0) return sent;
            if (batch.Count == 1) { sent += await PushOneAsync(batch[0], cancellationToken, refreshedSessions); continue; }
            MarkInflight(batch);
            try
            {
                await SendAsync(batch[0], batch, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                MarkDone(batch);
                _activity?.NotePush(_time.GetUtcNow());
                sent += batch.Count;
            }
            catch (Exception error) when (IsPushFailure(error, cancellationToken))
            {
                ResetInflight(batch);
                foreach (var row in batch)
                {
                    if (LicensePaused) break;
                    if (!_pausedActors.Contains(row.Row.ActorStaffId)) sent += await PushOneAsync(row, cancellationToken, refreshedSessions);
                }
            }
        }
        return sent;
    }

    private async Task<int> PushOneAsync(PushCandidate row, CancellationToken cancellationToken, Dictionary<Guid, ActorSession> refreshedSessions)
    {
        MarkInflight([row]);
        try
        {
            try { await SendAsync(row, [row], cancellationToken); }
            catch (SalonRestException error) when (IsAuth(error) && !error.LicenseLocked)
            {
                if (!refreshedSessions.TryGetValue(row.Row.ActorStaffId, out var refreshed))
                {
                    refreshed = await _sessions.RefreshSessionAsync(row.Row.ActorStaffId, cancellationToken);
                    if (refreshed is null) throw;
                    refreshedSessions[row.Row.ActorStaffId] = refreshed;
                }
                row.Session = refreshed;
                await SendAsync(row, [row], cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            MarkDone([row]);
            _activity?.NotePush(_time.GetUtcNow());
            return 1;
        }
        catch (SalonRestException error) when (IsPushFailure(error, cancellationToken) && row.Row.Op == "update" &&
                                               row.Row.Table == "bills" && error.PostgresCode == "P0001")
        {
            // D4 idempotency: a void that finds the bill already void with the SAME reason is success.
            // A different reason is a conflict and goes dead with the (redacted) server message.
            try
            {
                var server = await _rest.FetchRowAsync(row.Row.Table, row.Row.RecordId, row.Session, cancellationToken);
                if (OutboxUpdates.IsIdempotentVoid(server, row.Row.Payload))
                {
                    MarkDone([row]);
            _activity?.NotePush(_time.GetUtcNow());
                    return 1;
                }
            }
            catch (Exception fetchError) when (IsPushFailure(fetchError, cancellationToken))
            {
                Fail(row.Row, fetchError);
                return 0;
            }
            Fail(row.Row, error);
            return 0;
        }
        catch (SalonRestException error) when (error.PostgresCode == "23P01" &&
            row.Row is { Table: "till_sessions", Op: "insert" })
        {
            try
            {
                await TillAdoption.Recover(_database, _rest, row.Row, row.Session, cancellationToken);
                _activity?.NotePush(_time.GetUtcNow());
                return 1;
            }
            catch (Exception failure) when (IsPushFailure(failure, cancellationToken))
            { Fail(row.Row, failure); return 0; }
        }
        catch (SalonRestException error) when (IsPushFailure(error, cancellationToken) && error.PostgresCode == "23505" &&
                                               row.Row.Op == "insert" && ConflictIdRemapper.BusinessKey(row.Row.Table) is not null)
        {
            try
            {
                var key = ConflictIdRemapper.BusinessKey(row.Row.Table)!;
                var server = await _rest.FetchConflictRowAsync(row.Row.Table, key,
                    ConflictIdRemapper.BusinessKeyValue(row.Row), row.Session, cancellationToken);
                ConflictIdRemapper.Remap(_database, row.Row.Seq, row.Row.Table, row.Row.RecordId, server);
                _activity?.NotePush(_time.GetUtcNow());
                return 1;
            }
            catch (Exception remapError) when (IsPushFailure(remapError, cancellationToken))
            { Fail(row.Row, remapError); return 0; }
            catch (Exception remapError) when (remapError is InvalidOperationException or JsonException or SqliteException or KeyNotFoundException)
            {
                Fail(row.Row, remapError, SyncFailureKind.Conflict,
                    "Conflict remap requires manual reconciliation; the row is dead.");
                return 0;
            }
        }
        catch (Exception error) when (IsPushFailure(error, cancellationToken)) { Fail(row.Row, error); return 0; }
    }

    private Task SendAsync(PushCandidate first, IReadOnlyList<PushCandidate> rows, CancellationToken cancellationToken) =>
        first.Row.Op switch
        {
            "update" => _rest.PushUpdateAsync(first.Row.Table, first.Row.RecordId,
                OutboxUpdates.Sanitize(first.Row.Table, first.Row.Payload), first.Session, cancellationToken),
            "rpc" => _rest.PushRpcAsync(StaffPinRpc.Function,
                StaffPinRpc.Params(first.Row.Payload), first.Session, cancellationToken),
            _ => _rest.PushInsertsAsync(first.Row.Table,
                rows.Select(row => OutboxPushPayload.Sanitize(first.Row.Table, row.Row.Payload)).ToArray(),
                first.Session, cancellationToken),
        };

    private void Fail(OutboxMessage row, Exception error, SyncFailureKind? forcedKind = null, string? safeMessage = null)
    {
        var kind = forcedKind ?? (error is SalonRestException restError ?
            SyncFailureClassifier.Classify(restError, row.Table, restError.LicenseLocked) : SyncFailureKind.Network);
        var dead = kind == SyncFailureKind.Validation || (kind == SyncFailureKind.Dependency && row.Attempts >= 3) ||
                   (kind == SyncFailureKind.Conflict && (forcedKind == SyncFailureKind.Conflict || row.Op == "update" ||
                                                         !SyncFailureClassifier.CanRemap(row.Table)));
        DateTimeOffset? next = kind switch
        {
            SyncFailureKind.Network or SyncFailureKind.Dependency when !dead => _time.GetUtcNow() + SyncBackoff.Calculate(row.Attempts, _random.NextDouble()),
            SyncFailureKind.Conflict when !dead => DateTimeOffset.MaxValue,
            _ => null,
        };
        if (kind == SyncFailureKind.Auth) { _pausedActors.Add(row.ActorStaffId); Banner = "Actor sign-in required; that actor's sync is paused."; }
        if (kind == SyncFailureKind.License) { LicensePaused = true; Banner = "License is locked or read-only; the sync queue is paused."; }
        var message = safeMessage ?? (error is SalonRestException rest ? rest.SafeMessage :
            error is HttpRequestException or OperationCanceledException ? "Network failure; retry scheduled." :
            $"Conflict remap failed ({error.GetType().Name}); retry scheduled.");
        if (row.Op == "rpc" && StaffPinRpc.TryRead(row.Payload, out _, out var pin))
            message = SyncErrorText.RedactExact(message, pin) ?? message;
        var scrub = dead && row.Op == "rpc";
        using var transaction = _database.Connection.BeginTransaction(deferred: false);
        using var command = _database.Connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "update outbox set status=$status,next_attempt_at=$next,error_class=$class,error_message=$message" +
            (scrub ? ",payload=$payload" : "") + " where seq=$seq;";
        command.Parameters.AddWithValue("$status", dead ? "dead" : "pending");
        command.Parameters.AddWithValue("$next", next is null ? DBNull.Value : next);
        command.Parameters.AddWithValue("$class", kind.ToString().ToLowerInvariant());
        command.Parameters.AddWithValue("$message", message);
        if (scrub) command.Parameters.AddWithValue("$payload", StaffPinRpc.Scrub(row.Payload));
        command.Parameters.AddWithValue("$seq", row.Seq);
        command.ExecuteNonQuery();
        SyncErrorEvents.Record(_database, _time.GetUtcNow(), transaction);
        transaction.Commit();
    }

    private async Task<IReadOnlyList<PushCandidate>> NextBatchAsync(CancellationToken cancellationToken)
    {
        using var context = new SalonDbContext(_database.CreateContextOptions<SalonDbContext>());
        var now = _time.GetUtcNow();
        var rows = await context.Outbox.FromSqlInterpolated($"""
            select * from outbox
            where status='pending' and (next_attempt_at is null or next_attempt_at <= {now})
            """).AsNoTracking().OrderBy(row => row.Seq).ToListAsync(cancellationToken);
        var statusById = rows.ToDictionary(row => row.Id, row => row.Status);
        var dependencyIds = rows.Where(row => row.DependsOn != null).Select(row => row.DependsOn!.Value).ToArray();
        foreach (var row in await context.Outbox.AsNoTracking().Where(row => dependencyIds.Contains(row.Id))
                     .Select(row => new { row.Id, row.Status }).ToListAsync(cancellationToken)) statusById[row.Id] = row.Status;
        var sessions = new Dictionary<Guid, ActorSession?>();
        var batch = new List<PushCandidate>();

        foreach (var row in rows)
        {
            if (row.Status != "pending" || (row.NextAttemptAt is not null && row.NextAttemptAt > now)) continue;
            if (row.Op == "rpc" && (!StaffPinRpc.TryRead(row.Payload, out var rpcTarget, out var pin) ||
                                    pin is null || rpcTarget != row.RecordId))
            {
                Fail(row, new InvalidOperationException("Invalid set_staff_pin envelope."),
                    SyncFailureKind.Validation, "The set_staff_pin request is invalid.");
                continue;
            }
            if (row.Op == "update")
            {
                try { _ = OutboxUpdates.Sanitize(row.Table, row.Payload); } // money-shape guard fires before any HTTP call
                catch (Exception error) when (error is InvalidOperationException or JsonException)
                {
                    Fail(row, error, SyncFailureKind.Validation, error.Message);
                    continue;
                }
            }
            if (row.DependsOn is Guid dependency &&
                (!statusById.TryGetValue(dependency, out var dependencyStatus) || dependencyStatus != "done")) continue;
            // A bill item can reference an offline product whose insert is still waiting for its actor or retry.
            if (row.Table == "bill_items" && row.Op == "insert" && await context.Outbox.AnyAsync(product =>
                product.Table == "products" && product.Op == "insert" && product.Status != "done" &&
                context.BillItems.Any(item => item.Id == row.RecordId && item.ProductId == product.RecordId),
                cancellationToken)) continue;
            // Keep the whole purchase behind offline products, even when the supplier has synced.
            if (row.Table == "purchases" && await context.Outbox.AnyAsync(product =>
                product.Table == "products" && product.Op == "insert" && product.Status != "done" &&
                context.PurchaseItems.Any(item => item.PurchaseId == row.RecordId && item.ProductId == product.RecordId),
                cancellationToken)) continue;
            // A single DependsOn cannot cover every earlier bill child, movement or delayed open.
            if (row.Table == "till_sessions" && row.Op == "update" && row.Payload.Contains("\"closed_at\"", StringComparison.Ordinal)
                && await context.Outbox.AnyAsync(x => x.Seq < row.Seq && x.Status != "done" &&
                    (x.Table != "till_sessions" || x.Op == "insert") && OutboxUpdates.MoneyTables.Contains(x.Table), cancellationToken)) continue;
            // reverse_bill can only reverse entries already posted, including delayed sale children.
            if (row.Table == "bills" && row.Op == "update" && await context.Outbox.AnyAsync(child =>
                child.Status != "done" && child.Op == "insert" &&
                ((child.Table == "bill_items" && context.BillItems.Any(i => i.Id == child.RecordId && i.BillId == row.RecordId)) ||
                 (child.Table == "bill_payments" && context.BillPayments.Any(p => p.Id == child.RecordId && p.BillId == row.RecordId))),
                cancellationToken)) continue;
            if (!sessions.TryGetValue(row.ActorStaffId, out var session))
            {
                session = _pausedActors.Contains(row.ActorStaffId) ? null :
                    await _sessions.GetSessionAsync(row.ActorStaffId, cancellationToken);
                sessions[row.ActorStaffId] = session;
            }
            if (session is null)
            {
                if (batch.Count > 0) break;
                continue;
            }

            var candidate = new PushCandidate(row, session);
            if (batch.Count == 0)
            {
                batch.Add(candidate);
                if (row.Op is "update" or "rpc") break; // updates and RPCs are sent one at a time
                continue;
            }
            var first = batch[0].Row;
            // A row already isolated as a dependency failure must spend its remaining sends
            // individually; re-batching would give it extra transmissions beyond the bound of three.
            if (first.Op is "update" or "rpc" || row.Op is "update" or "rpc" ||
                first.ErrorClass == "dependency" || row.ErrorClass == "dependency" ||
                row.Table != first.Table || row.ActorStaffId != first.ActorStaffId) break;
            batch.Add(candidate);
            if (batch.Count == 50) break;
        }
        return batch;
    }

    private static bool IsAuth(SalonRestException error) => error.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
    private static bool IsPushFailure(Exception error, CancellationToken cancellationToken) =>
        error is HttpRequestException or SalonRestException ||
        error is OperationCanceledException && !cancellationToken.IsCancellationRequested;
    private void ResetInflight(IReadOnlyList<PushCandidate> rows) => ChangeStatus(rows, "inflight", "status='pending'");
    private void MarkDone(IReadOnlyList<PushCandidate> rows) => ChangeStatus(rows, "inflight",
        "status='done',next_attempt_at=null,error_class=null,error_message=null", scrubRpc: true);

    private void MarkInflight(IReadOnlyList<PushCandidate> rows)
    {
        ChangeStatus(rows, "pending", "status='inflight',attempts=attempts+1");
        foreach (var row in rows) row.Row = row.Row with { Status = "inflight", Attempts = row.Row.Attempts + 1 };
    }

    private void ChangeStatus(IReadOnlyList<PushCandidate> rows, string from, string set, bool scrubRpc = false)
    {
        using var transaction = _database.Connection.BeginTransaction(deferred: false);
        foreach (var row in rows)
        {
            var scrub = scrubRpc && row.Row.Op == "rpc";
            using var command = _database.Connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"update outbox set {set}" +
                (scrub ? ",payload=$payload" : "") + " where seq=$seq and status=$from;";
            command.Parameters.AddWithValue("$seq", row.Row.Seq);
            command.Parameters.AddWithValue("$from", from);
            if (scrub) command.Parameters.AddWithValue("$payload", StaffPinRpc.Scrub(row.Row.Payload));
            if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("Outbox row changed unexpectedly.");
        }
        transaction.Commit();
    }

    private sealed class PushCandidate(OutboxMessage row, ActorSession session)
    {
        public OutboxMessage Row { get; set; } = row;
        public ActorSession Session { get; set; } = session;
    }
}
