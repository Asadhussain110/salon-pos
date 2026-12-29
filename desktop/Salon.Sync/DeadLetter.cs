using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Salon.Data;

namespace Salon.Sync;

/// <summary>D4 dead-letter projection. Server messages are redacted again on read; payloads are never listed.</summary>
public sealed record DeadLetterEntry(
    long Seq, Guid Id, string Table, string Op, Guid RecordId, string ErrorClass, string ServerMessage,
    int Attempts, DateTimeOffset CreatedAt, Guid ActorStaffId, string? ActorName,
    bool Resolved, string? ResolvedNote, string? ResolvedByActorName, DateTimeOffset? ResolvedAt);

/// <summary>Only manager/owner actors may retry or resolve (D4 dead-letter screen; helpers are denied).</summary>
public sealed class DeadLetterPermissionException(Guid actorStaffId)
    : InvalidOperationException($"Actor {actorStaffId} is not permitted to manage the dead-letter list; manager or owner role required.");

public static class DeadLetters
{
    /// <summary>Lists dead rows and pending dependants visibly blocked by a dead parent, with table,
    /// op, error class, redacted server message, attempts, created time and actor; optional filters
    /// by table and error class. Money rows are included.</summary>
    public static IReadOnlyList<DeadLetterEntry> List(LocalDatabase database, Guid actorStaffId, string? table = null, string? errorClass = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        using var context = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
        RequireManagerOrOwner(database, actorStaffId);
        var blockedIds = new HashSet<Guid>();
        using (var command = database.Connection.CreateCommand())
        {
            command.CommandText = """
                with recursive blocked(id) as (
                    select id from outbox where status='dead'
                    union
                    select header.id from outbox header
                    join purchase_items item on item.purchase_id=header.record_id
                    join outbox product on product.record_id=item.product_id
                    where header.[table]='purchases' and header.status='pending'
                      and product.[table]='products' and product.op='insert' and product.status='dead'
                    union
                    select child.id from outbox child left join outbox parent on parent.id=child.depends_on
                    where child.status='pending' and child.depends_on is not null and parent.id is null
                    union
                    select child.id from outbox child join blocked parent on child.depends_on=parent.id
                    where child.status='pending'
                ) select id from blocked;
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read()) blockedIds.Add(Guid.Parse(reader.GetString(0)));
        }
        var rows = context.Outbox.AsNoTracking().Where(row => blockedIds.Contains(row.Id));
        if (table is not null) rows = rows.Where(row => row.Table == table);
        var dead = rows.OrderBy(row => row.Seq).ToList();
        if (errorClass is not null) dead = dead.Where(row =>
            (row.Status == "dead" ? row.ErrorClass ?? "unknown" : "dependency") == errorClass).ToList();
        if (dead.Count == 0) return [];

        var actors = dead.Select(row => row.ActorStaffId).ToHashSet();
        var resolutions = new Dictionary<long, (Guid Actor, string Note, DateTimeOffset At)>();
        using (var command = database.Connection.CreateCommand())
        {
            command.CommandText = "select outbox_seq, actor_staff_id, note, resolved_at from dead_letter_resolutions;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var resolution = (Guid.Parse(reader.GetString(1)), reader.GetString(2),
                    DateTimeOffset.Parse(reader.GetString(3), CultureInfo.InvariantCulture));
                resolutions[reader.GetInt64(0)] = resolution;
                actors.Add(resolution.Item1);
            }
        }
        var names = context.Staff.AsNoTracking().Where(staff => actors.Contains(staff.Id))
            .ToDictionary(staff => staff.Id, staff => staff.FullName);
        return dead.Select(row =>
        {
            resolutions.TryGetValue(row.Seq, out var resolution);
            return new DeadLetterEntry(row.Seq, row.Id, row.Table, row.Op, row.RecordId,
                row.Status == "dead" ? row.ErrorClass ?? "unknown" : "dependency",
                row.Status == "dead" ? SalonRestException.SafeDetail(row.Table, row.ErrorMessage) : "Blocked by a dead or missing parent; retry or resolve the parent first.",
                row.Attempts, row.CreatedAt,
                row.ActorStaffId, names.TryGetValue(row.ActorStaffId, out var actor) ? actor : null,
                resolution != default, resolution == default || row.Table == "staff_advances" ? null : resolution.Note,
                resolution == default ? null : names.TryGetValue(resolution.Actor, out var resolver) ? resolver : null,
                resolution == default ? null : resolution.At);
        }).ToList();
    }

    /// <summary>Moves a dead row back to pending (attempts reset, error fields cleared) so the worker
    /// re-pushes it. Dependents keep waiting: they are only sent once their dependency is done.</summary>
    public static void Retry(LocalDatabase database, long seq, Guid actorStaffId)
    {
        ArgumentNullException.ThrowIfNull(database);
        RequireManagerOrOwner(database, actorStaffId);
        using var transaction = database.BeginWriteTransaction();
        RequireDeadAndUnresolved(database, transaction.Transaction, seq);
        using var command = database.Connection.CreateCommand();
        command.Transaction = transaction.Transaction;
        command.CommandText = """
            update outbox set status='pending', attempts=0, next_attempt_at=null, error_class=null, error_message=null
            where seq=$seq and status='dead';
            """;
        command.Parameters.AddWithValue("$seq", seq);
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidOperationException($"Dead-letter row {seq} was not found in status 'dead'.");
        transaction.Commit();
    }

    /// <summary>Marks a dead row resolved with a mandatory, attributable, audited note. The outbox row
    /// itself is never deleted and stays 'dead'; the note is local-only (OPEN_QUESTIONS SYN-05-RESOLVE-AUDIT).</summary>
    public static void Resolve(LocalDatabase database, long seq, Guid actorStaffId, string note, DateTimeOffset? resolvedAt = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        RequireManagerOrOwner(database, actorStaffId);
        var trimmed = (note ?? "").Trim();
        if (trimmed.Length == 0) throw new ArgumentException("A resolution note is mandatory.", nameof(note));
        if (trimmed.Length > 2000) throw new ArgumentOutOfRangeException(nameof(note), "The resolution note is limited to 2000 characters.");
        using var transaction = database.BeginWriteTransaction();
        RequireDeadAndUnresolved(database, transaction.Transaction, seq);
        using var command = database.Connection.CreateCommand();
        command.Transaction = transaction.Transaction;
        command.CommandText = """
            insert into dead_letter_resolutions (id, outbox_seq, actor_staff_id, note, resolved_at)
            values ($id, $seq, $actor, $note, $at);
            """;
        command.Parameters.AddWithValue("$id", UuidV7.NewGuid().ToString().ToUpperInvariant());
        command.Parameters.AddWithValue("$seq", seq);
        // EF Core stores Guid columns as UPPERCASE text in SQLite; match that exact format for the FK.
        command.Parameters.AddWithValue("$actor", actorStaffId.ToString().ToUpperInvariant());
        command.Parameters.AddWithValue("$note", trimmed);
        command.Parameters.AddWithValue("$at", (resolvedAt ?? DateTimeOffset.UtcNow).ToUniversalTime()
            .ToString("O", CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    private static void RequireDeadAndUnresolved(LocalDatabase database, SqliteTransaction transaction, long seq)
    {
        using var command = database.Connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            select (select count(*) from outbox where seq=$seq and status='dead'),
                   (select count(*) from dead_letter_resolutions where outbox_seq=$seq);
            """;
        command.Parameters.AddWithValue("$seq", seq);
        using var reader = command.ExecuteReader();
        if (!reader.Read() || reader.GetInt64(0) != 1)
            throw new InvalidOperationException($"Dead-letter row {seq} was not found in status 'dead'.");
        if (reader.GetInt64(1) != 0)
            throw new InvalidOperationException($"Dead-letter row {seq} is already resolved and is closed.");
    }

    /// <summary>Role gate read from the replicated staff row; missing, inactive or departed staff fails closed.</summary>
    private static void RequireManagerOrOwner(LocalDatabase database, Guid actorStaffId)
    {
        using var context = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
        var staff = context.Staff.AsNoTracking().SingleOrDefault(row => row.Id == actorStaffId);
        if (staff is not { Role: "manager" or "owner" } || !StaffAccess.IsWorking(staff))
            throw new DeadLetterPermissionException(actorStaffId);
    }
}
