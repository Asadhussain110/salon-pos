using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Salon.Data;

namespace Salon.Sync;

/// <summary>
/// Single-owner D4 outbox push worker. Rows are made inflight before HTTP and done only after a
/// successful response; a crash in that gap is recovered by LocalDatabase.Open and idempotent POST.
/// </summary>
public sealed class OutboxPushWorker
{
    private readonly LocalDatabase _database;
    private readonly IActorSessionProvider _sessions;
    private readonly ISalonRestClient _rest;
    private readonly TimeProvider _time;

    public OutboxPushWorker(LocalDatabase database, IActorSessionProvider sessions, ISalonRestClient rest, TimeProvider? timeProvider = null)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _rest = rest ?? throw new ArgumentNullException(nameof(rest));
        _time = timeProvider ?? TimeProvider.System;
    }

    public async Task<int> PushPendingAsync(CancellationToken cancellationToken = default)
    {
        var sent = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var batch = await NextBatchAsync(cancellationToken);
            if (batch.Count == 0) return sent;
            MarkInflight(batch);
            var first = batch[0];
            var payloads = batch.Select(item => OutboxPushPayload.Sanitize(first.Row.Table, item.Row.Payload)).ToArray();
            await _rest.PushInsertsAsync(first.Row.Table, payloads, first.Session, cancellationToken);
            // This check deliberately separates HTTP success from the durable done transition.
            cancellationToken.ThrowIfCancellationRequested();
            MarkDone(batch);
            sent += batch.Count;
        }
    }

    private async Task<IReadOnlyList<PushCandidate>> NextBatchAsync(CancellationToken cancellationToken)
    {
        using var context = new SalonDbContext(_database.CreateContextOptions<SalonDbContext>());
        var rows = await context.Outbox.AsNoTracking().OrderBy(row => row.Seq).ToListAsync(cancellationToken);
        var statusById = rows.ToDictionary(row => row.Id, row => row.Status);
        var sessions = new Dictionary<Guid, ActorSession?>();
        var now = _time.GetUtcNow();
        var batch = new List<PushCandidate>();

        foreach (var row in rows)
        {
            if (row.Status != "pending" || (row.NextAttemptAt is not null && row.NextAttemptAt > now)) continue;
            if (row.Op == "update" && OutboxTables.InsertOnly.Contains(row.Table))
                throw new InvalidOperationException($"SYN-10: {row.Table} is append-only; update cannot be pushed.");
            if (row.Op != "insert") continue; // PATCH semantics belong to iteration 3.5.
            if (row.DependsOn is Guid dependency &&
                (!statusById.TryGetValue(dependency, out var dependencyStatus) || dependencyStatus != "done")) continue;
            if (!sessions.TryGetValue(row.ActorStaffId, out var session))
            {
                session = await _sessions.GetSessionAsync(row.ActorStaffId, cancellationToken);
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
                continue;
            }
            var first = batch[0].Row;
            if (row.Table != first.Table || row.ActorStaffId != first.ActorStaffId) break;
            batch.Add(candidate);
            if (batch.Count == 50) break;
        }
        return batch;
    }

    private void MarkInflight(IReadOnlyList<PushCandidate> batch)
    {
        using var transaction = _database.Connection.BeginTransaction(deferred: false);
        foreach (var item in batch)
        {
            using var command = _database.Connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "update outbox set status = 'inflight', attempts = attempts + 1 where seq = $seq and status = 'pending';";
            command.Parameters.AddWithValue("$seq", item.Row.Seq);
            if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("Outbox row changed before it could be made inflight.");
        }
        transaction.Commit();
    }

    private void MarkDone(IReadOnlyList<PushCandidate> batch)
    {
        using var transaction = _database.Connection.BeginTransaction(deferred: false);
        foreach (var item in batch)
        {
            using var command = _database.Connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "update outbox set status = 'done', next_attempt_at = null, error_class = null, error_message = null where seq = $seq and status = 'inflight';";
            command.Parameters.AddWithValue("$seq", item.Row.Seq);
            if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("Inflight outbox row changed before completion.");
        }
        transaction.Commit();
    }

    private sealed record PushCandidate(OutboxMessage Row, ActorSession Session);
}
