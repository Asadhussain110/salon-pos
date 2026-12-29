using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Salon.Data;

namespace Salon.Sync;

/// <summary>D4 business-key reconciliation. The failed insert is retained and marked done, never deleted.</summary>
public static class ConflictIdRemapper
{
    public static string? BusinessKey(string table) => table switch
    {
        "customers" => "phone", "products" => "barcode", "service_categories" => "name",
        "ledger_accounts" => "code", _ => null,
    };

    public static string BusinessKeyValue(OutboxMessage row)
    {
        var key = BusinessKey(row.Table) ?? throw new ArgumentException("Table has no remappable business key.", nameof(row));
        using var json = JsonDocument.Parse(row.Payload);
        var value = json.RootElement.GetProperty(key).GetString();
        if (string.IsNullOrWhiteSpace(value)) throw new InvalidOperationException("Business-key conflict payload has no key value.");
        return value;
    }

    public static void Remap(LocalDatabase database, long outboxSeq, string table, Guid oldId, string serverJson,
        Action<string>? fault = null)
    {
        if (BusinessKey(table) is null) throw new ArgumentException("No remappable business key.", nameof(table));
        if (table == "ledger_accounts")
        {
            // Expenses refer to code. Keep the original dependency ID and never pull the ledger.
            using var doc = JsonDocument.Parse(serverJson);
            var account = doc.RootElement;
            using var db = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
            using var tx = database.Connection.BeginTransaction(deferred: false);
            db.Database.UseTransaction(tx);
            var row = db.Outbox.AsNoTracking().Single(x => x.Seq == outboxSeq && x.RecordId == oldId && x.Table == table);
            var code = account.GetProperty("code").GetString();
            var key = account.GetProperty("id").GetGuid();
            using var update = Command(database, tx,
                "update local_expense_categories set id=$new where id=$old and code=$code and name=$name");
            update.Parameters.AddWithValue("$new", key);
            update.Parameters.AddWithValue("$old", oldId);
            update.Parameters.AddWithValue("$code", code);
            update.Parameters.AddWithValue("$name", account.GetProperty("name").GetString());
            if (code != BusinessKeyValue(row) || account.GetProperty("type").GetString() != "expense" ||
                account.GetProperty("is_system").GetBoolean() || !account.GetProperty("is_active").GetBoolean() ||
                update.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("Category conflict requires owner reconciliation.");
            var payload = JsonNode.Parse(row.Payload)!;
            payload["id"] = key;
            var json = payload.ToJsonString();
            db.Outbox.Where(x => x.Seq == outboxSeq).ExecuteUpdate(s => s.SetProperty(x => x.RecordId, key)
                .SetProperty(x => x.Payload, json).SetProperty(x => x.Status, "done")
                .SetProperty(x => x.ErrorClass, (string?)null).SetProperty(x => x.ErrorMessage, (string?)null));
            tx.Commit();
            return;
        }
        RemapEntity(database, table, oldId, serverJson, outboxSeq, fault);
    }

    internal static void RemapEntity(LocalDatabase database, string table, Guid oldId, string serverJson,
        long? outboxSeq, Action<string>? fault = null)
    {
        using var context = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
        var entity = context.Model.GetEntityTypes().Single(row => row.GetTableName() == table);
        using var server = JsonDocument.Parse(serverJson);
        var newId = server.RootElement.GetProperty("id").GetGuid();
        if (newId == oldId) throw new InvalidOperationException("Conflict lookup returned the failed local id.");
        using var transaction = database.Connection.BeginTransaction(deferred: false);
        context.Database.UseTransaction(transaction);
        Execute(database, transaction, "PRAGMA defer_foreign_keys = ON;");
        var current = CurrentOutbox(database, transaction, outboxSeq);
        if (!Exists(database, transaction, table, oldId) && current is ("done", var id) && id == newId) return;
        if (!Exists(database, transaction, table, newId) && !Exists(database, transaction, table, oldId))
            throw new InvalidOperationException("Neither the local conflict row nor its server row exists.");
        GuardNoDoneOldId(database, transaction, oldId);

        fault?.Invoke("references");
        var references = context.Model.GetEntityTypes().SelectMany(row => row.GetForeignKeys())
            .Where(fk => fk.PrincipalEntityType.GetTableName() == table)
            .SelectMany(fk => fk.Properties.Select(property => (Table: fk.DeclaringEntityType.GetTableName()!, Property: property)))
            .OrderBy(reference => PullWorker.PullOrder.ToList().IndexOf(reference.Table)).ToArray();
        foreach (var reference in references)
            UpdateId(database, transaction, reference.Table, Column(reference.Property, reference.Table), oldId, newId);

        fault?.Invoke("outbox");
        RemapOutbox(database, transaction, table, oldId, newId);
        fault?.Invoke("server-row");
        if (Exists(database, transaction, table, oldId))
        {
            if (Exists(database, transaction, table, newId))
            {
                var duplicate = context.Find(entity.ClrType, oldId) ?? throw new InvalidOperationException("Local conflict row is missing.");
                context.Remove(duplicate); context.SaveChanges(); // only non-money master rows reach this merge path
            }
            else Execute(database, transaction, $"update \"{table}\" set id=$new where id=$old;", oldId, newId);
        }
        if (outboxSeq is not null)
        {
            using var done = Command(database, transaction,
                "update outbox set status='done',record_id=$new,next_attempt_at=null,error_class=null,error_message=null where seq=$seq and status in ('pending','dead','inflight');");
            done.Parameters.AddWithValue("$seq", outboxSeq); done.Parameters.AddWithValue("$new", newId);
            if (done.ExecuteNonQuery() != 1) throw new InvalidOperationException("Conflict outbox row changed unexpectedly.");
        }
        fault?.Invoke("commit");
        transaction.Commit();
        fault?.Invoke("committed");
    }

    private static void RemapOutbox(LocalDatabase database, SqliteTransaction transaction, string table, Guid oldId, Guid newId)
    {
        var rows = new List<(long Seq, string Payload)>();
        using (var query = Command(database, transaction, "select seq,payload from outbox where status in ('pending','dead','inflight');"))
        using (var reader = query.ExecuteReader())
            while (reader.Read()) rows.Add((reader.GetInt64(0), reader.GetString(1)));
        foreach (var row in rows)
        {
            var payload = JsonNode.Parse(row.Payload) ?? throw new InvalidOperationException("Outbox payload is not JSON.");
            payload = ReplaceGuid(payload, oldId, newId)!;
            using var update = Command(database, transaction, "update outbox set payload=$payload where seq=$seq;");
            update.Parameters.AddWithValue("$payload", payload.ToJsonString()); update.Parameters.AddWithValue("$seq", row.Seq);
            update.ExecuteNonQuery();
        }
        using var ids = Command(database, transaction, """
            update outbox set record_id=case when "table"=$table and record_id=$old then $new else record_id end,
                depends_on=case when depends_on=$old then $new else depends_on end
            where status in ('pending','dead','inflight') and (record_id=$old or depends_on=$old);
            """);
        ids.Parameters.AddWithValue("$table", table); ids.Parameters.AddWithValue("$old", oldId); ids.Parameters.AddWithValue("$new", newId);
        ids.ExecuteNonQuery();
    }

    private static void GuardNoDoneOldId(LocalDatabase database, SqliteTransaction transaction, Guid oldId)
    {
        using var command = Command(database, transaction, """
            select count(*) from outbox where status='done' and
            (record_id=$old or depends_on=$old or instr(lower(payload),lower($oldText))>0);
            """);
        command.Parameters.AddWithValue("$old", oldId); command.Parameters.AddWithValue("$oldText", oldId.ToString("D"));
        if ((long)command.ExecuteScalar()! != 0)
            throw new InvalidOperationException("A done outbox row still carries the failed conflict id; manual reconciliation is required.");
    }

    private static (string, Guid)? CurrentOutbox(LocalDatabase database, SqliteTransaction transaction, long? seq)
    {
        if (seq is null) return null;
        using var command = Command(database, transaction, "select status,record_id from outbox where seq=$seq;");
        command.Parameters.AddWithValue("$seq", seq); using var reader = command.ExecuteReader();
        return reader.Read() ? (reader.GetString(0), Guid.Parse(reader.GetString(1))) : throw new InvalidOperationException("Conflict outbox row is missing.");
    }

    private static bool Exists(LocalDatabase database, SqliteTransaction transaction, string table, Guid id)
    {
        using var command = Command(database, transaction, $"select count(*) from \"{table}\" where id=$id;");
        command.Parameters.AddWithValue("$id", id); return (long)command.ExecuteScalar()! != 0;
    }
    private static void UpdateId(LocalDatabase database, SqliteTransaction transaction, string table, string column, Guid oldId, Guid newId) =>
        Execute(database, transaction, $"update \"{table}\" set \"{column}\"=$new where \"{column}\"=$old;", oldId, newId);
    private static void Execute(LocalDatabase database, SqliteTransaction transaction, string sql, Guid oldId, Guid newId)
    {
        using var command = Command(database, transaction, sql);
        command.Parameters.AddWithValue("$old", oldId); command.Parameters.AddWithValue("$new", newId); command.ExecuteNonQuery();
    }
    private static void Execute(LocalDatabase database, SqliteTransaction transaction, string sql)
    { using var command = Command(database, transaction, sql); command.ExecuteNonQuery(); }
    private static SqliteCommand Command(LocalDatabase database, SqliteTransaction transaction, string sql)
    { var command = database.Connection.CreateCommand(); command.Transaction = transaction; command.CommandText = sql; return command; }
    private static string Column(IProperty property, string table) => property.GetColumnName(StoreObjectIdentifier.Table(table, null))!;
    private static JsonNode? ReplaceGuid(JsonNode? node, Guid oldId, Guid newId)
    {
        if (node is JsonValue value && value.TryGetValue<string>(out var text) && Guid.TryParse(text, out var id) && id == oldId)
            return newId.ToString("D");
        if (node is JsonObject obj) foreach (var property in obj.ToArray()) obj[property.Key] = ReplaceGuid(property.Value, oldId, newId);
        else if (node is JsonArray array) for (var index = 0; index < array.Count; index++) array[index] = ReplaceGuid(array[index], oldId, newId);
        return node;
    }
}
