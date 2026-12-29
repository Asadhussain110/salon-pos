using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Salon.Data;

namespace Salon.Sync;

/// <summary>D4 incremental pull. Every page and its cursor commit in one ADR-004 deferred-FK transaction.
/// Retry backoff is worker-lifetime scheduling: a process restart deliberately makes one immediate recovery
/// attempt while durable cursors preserve all sync progress. The desktop composition root owns worker lifetime.</summary>
public sealed class PullWorker(LocalDatabase database, ISyncDownSessionProvider sessions, ISalonPullClient rest,
    TimeProvider? timeProvider = null, Random? random = null, SyncActivity? activity = null) : IPullRunner
{
    private static readonly HashSet<string> Updated = ["branches", "staff", "staff_private", "devices", "app_state", "salon_settings", "staff_schedule", "customers", "service_categories", "services", "packages", "products", "till_sessions"];
    private static readonly HashSet<string> Synced = ["bill_items", "bill_payments", "till_entries", "expenses", "receivable_payments", "receivable_writeoffs", "payable_payments", "purchases", "purchase_items", "stock_movements", "attendance_logs", "staff_advances"];
    /// <summary>ADR-004: explicit topological order derived from SalonDbContext's declared D4 foreign keys.</summary>
    public static IReadOnlyList<string> PullOrder { get; } =
    [
        "branches", "staff", "staff_branches", "devices", "app_state", "salon_settings", "customers",
        "service_categories", "services", "packages", "package_items", "products", "bills", "bill_items",
        "bill_payments", "till_sessions", "till_entries", "expenses", "staff_private", "staff_schedule",
        "staff_leaves", "receivable_payments", "receivable_writeoffs", "purchases", "payable_payments",
        "purchase_items", "stock_movements", "attendance_logs", "staff_advances",
    ];
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> CursorColumns { get; } = PullOrder.ToDictionary(table => table,
        table => (IReadOnlyList<string>)(table == "bills" ? ["synced_at", "voided_at"] : Updated.Contains(table) ? ["updated_at"] : Synced.Contains(table) ? ["synced_at"] : table == "staff_leaves" ? ["created_at"] : []));
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly Random _random = random ?? Random.Shared;
    private readonly HashSet<Guid> _pausedActors = [];
    private int _attempts;
    private int _applied;
    private int _pages;

    public List<PullOverwrite> OverwriteLog { get; } = [];
    internal Action<string>? Fault { get; init; }
    public SyncFailureKind? FailureKind { get; private set; }
    public DateTimeOffset? NextAttemptAt { get; private set; }
    public bool LicensePaused { get; private set; }
    public string? Banner { get; private set; }
    public bool IsActorPaused(Guid actor) => _pausedActors.Contains(actor);
    public void ResumeActor(Guid actor) { _pausedActors.Remove(actor); FailureKind = null; Banner = null; }
    public void ResumeLicenseAfterTokenRefresh() { LicensePaused = false; FailureKind = null; Banner = null; }

    public async Task<PullResult> PullAsync(CancellationToken cancellationToken = default)
    {
        _applied = 0; _pages = 0;
        if (LicensePaused || NextAttemptAt > _time.GetUtcNow()) return new PullResult(0, 0);
        ActorSession? session;
        try { session = await sessions.GetSyncDownSessionAsync(cancellationToken); }
        catch (Exception error) when (IsTransient(error, cancellationToken)) { return Fail(SyncFailureKind.Network, "Network failure; retry scheduled."); }
        if (session is null) { FailureKind = SyncFailureKind.Auth; Banner = "Sync-down sign-in required."; return new PullResult(0, 0); }
        if (_pausedActors.Contains(session.ActorStaffId)) return new PullResult(0, 0);
        return await PullWithSession(session, false, cancellationToken);
    }

    private async Task<PullResult> PullWithSession(ActorSession session, bool refreshed, CancellationToken cancellationToken)
    {
        FailureKind = null; NextAttemptAt = null; Banner = null;
        try
        {
            var savedCursors = CursorColumns.SelectMany(pair => pair.Value.Select(cursor => (pair.Key, Cursor: cursor)))
                .ToDictionary(row => row, row => ReadCursor(row.Key, row.Cursor));
            foreach (var (table, cursors) in CursorColumns)
                foreach (var cursor in cursors.DefaultIfEmpty())
                {
                    // Read after staff pull. Never reuse a pre-upgrade or helper watermark for wider RLS.
                    var scope = table == "expenses" ? ExpenseScope(session.ActorStaffId) : table;
                    var saved = cursor is null ? null : scope == table
                        ? savedCursors[(table, cursor)] : ReadCursor(scope, cursor);
                    var since = saved?.Value - TimeSpan.FromMinutes(10); string? afterCursor = null, afterKey = null;
                    var holdCursor = false;
                    while (true)
                    {
                        var keys = KeyColumns(table);
                        var request = new PullPageRequest(table, cursor, since, afterCursor, afterKey, keys);
                        // ADR-004: network I/O is never inside a local write transaction.
                        var rows = await rest.PullPageAsync(request, session, cancellationToken);
                        using var pull = database.BeginPullTransaction();
                        using var context = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
                        context.Database.UseTransaction(pull.Transaction);
                        var protectedRows = ProtectedRows(context);
                        var entity = context.Model.GetEntityTypes().Single(row => row.GetTableName() == table);
                        var pageApplied = 0;
                        foreach (var json in rows)
                        {
                            if (Apply(entity, json, pull.Transaction, protectedRows, out var skipped)) pageApplied++;
                            Fault?.Invoke($"row:{table}:{cursor}");
                            holdCursor |= skipped;
                        }
                        if (cursor is not null && rows.Count > 0 && !holdCursor)
                        {
                            Fault?.Invoke($"cursor:{table}:{cursor}");
                            SaveCursor(scope, cursor, rows[^1], entity, pull.Transaction);
                        }
                        pull.Commit();
                        _applied += pageApplied;
                        _pages++;
                        Fault?.Invoke($"page:{table}:{cursor}");
                        if (rows.Count < 1000) break;
                        afterCursor = cursor is null ? null : Cursor(rows[^1], cursor);
                        afterKey = Key(rows[^1], entity);
                    }
                }
            await PullTillResults(session, cancellationToken);
            await PullLookups(session, cancellationToken);
            activity?.NotePull(_time.GetUtcNow());
            _attempts = 0; return new PullResult(_applied, _pages);
        }
        catch (SalonRestException error) when (error.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden && !error.LicenseLocked && !refreshed)
        {
            ActorSession? fresh;
            try { fresh = await sessions.RefreshSessionAsync(session.ActorStaffId, cancellationToken); }
            catch (Exception refreshError) when (IsTransient(refreshError, cancellationToken)) { return Fail(SyncFailureKind.Network, "Network failure; retry scheduled."); }
            if (fresh is not null) return await PullWithSession(fresh, true, cancellationToken);
            return Fail(SyncFailureKind.Auth, error.SafeMessage, session.ActorStaffId);
        }
        catch (SalonRestException error) { return Fail(SyncFailureClassifier.Classify(error, error.Table, error.LicenseLocked), error.SafeMessage, session.ActorStaffId); }
        catch (Exception error) when (IsTransient(error, cancellationToken))
        { return Fail(SyncFailureKind.Network, "Network failure; retry scheduled."); }
        catch (SqliteException error) when (error.SqliteExtendedErrorCode == 787) { return Fail(SyncFailureKind.Dependency, "Pull has an unresolved parent; retry scheduled."); }
        catch (SqliteException error) when (error.SqliteErrorCode == 19)
        { return Fail(SyncFailureKind.Protocol, "Pull data violates the local schema; retry after schema repair."); }
        catch (InvalidOperationException error) when (error.Message.Contains("nested transactions", StringComparison.OrdinalIgnoreCase))
        { return Fail(SyncFailureKind.Network, "Local write is active; pull retry scheduled."); }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested && error is (JsonException or KeyNotFoundException or FormatException or InvalidOperationException))
        { return Fail(SyncFailureKind.Protocol, "Pull data is malformed or the local schema is stale; retry after schema repair."); }
    }

    private static void ApplyDirectory(SqliteCommand command, string source, Guid id, JsonElement row)
    {
        var supplier = source == "supplier_directory";
        command.CommandText = supplier ? """
            insert into local_suppliers values ($id,$name,$phone,$address,$notes,$active)
            on conflict(id) do update set name=excluded.name,phone=excluded.phone,address=excluded.address,
              notes=excluded.notes,is_active=excluded.is_active
            where not exists(select 1 from outbox where [table]='suppliers' and record_id=$id and status!='done')
            """ : """
            insert into expense_directory values ($id,$code,$name,$active)
            on conflict(code) do update set id=excluded.id,name=excluded.name,active=excluded.active
            """;
        command.Parameters.Clear();
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$name", row.GetProperty("name").GetString());
        command.Parameters.AddWithValue("$active", row.GetProperty("is_active").GetBoolean());
        if (supplier)
        {
            foreach (var field in new[] { "phone", "address", "notes" })
                command.Parameters.AddWithValue("$" + field, (object?)row.GetProperty(field).GetString() ?? DBNull.Value);
        }
        else command.Parameters.AddWithValue("$code", row.GetProperty("code").GetString());
        command.ExecuteNonQuery();
    }

    private async Task PullLookups(ActorSession session, CancellationToken token)
    {
        using var db = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
        var manager = db.WorkingStaff().Any(x => x.Id == session.ActorStaffId && (x.Role == "manager" || x.Role == "owner"));
        List<string> sources = ["dues_adjustments", "salon_dues"];
        if (manager) sources.AddRange(["supplier_directory", "expense_directory"]);
        foreach (var source in sources)
        {
            var salon = source == "salon_dues";
            var key = salon ? "customer_id" : "id";
            string? after = null;
            while (true)
            {
                var request = new PullPageRequest(source, null, null, null, after, [key]);
                var rows = await rest.PullPageAsync(request, session, token);
                using var pull = database.BeginPullTransaction();
                using var command = database.Connection.CreateCommand();
                command.Transaction = pull.Transaction;
                command.CommandText = """
                    insert into dues_snapshot values ($source,$id,$customer,$branch,$bill,$amount)
                    on conflict(source,id) do update set amount=excluded.amount
                    """;
                foreach (var json in rows)
                {
                    using var doc = JsonDocument.Parse(json);
                    var row = doc.RootElement;
                    var id = row.GetProperty(key).GetGuid();
                    if (source is "supplier_directory" or "expense_directory")
                    {
                        ApplyDirectory(command, source, id, row);
                        after = id.ToString();
                        continue;
                    }
                    var customer = row.GetProperty("customer_id").GetGuid();
                    Guid? branch = salon ? null : row.GetProperty("branch_id").GetGuid();
                    Guid? bill = salon ? null : row.GetProperty("bill_id").Deserialize<Guid?>();
                    var amount = row.GetProperty(salon ? "dues" : "amount").GetDecimal();
                    command.Parameters.Clear();
                    command.Parameters.AddWithValue("$source", source);
                    command.Parameters.AddWithValue("$id", id);
                    command.Parameters.AddWithValue("$customer", customer);
                    command.Parameters.AddWithValue("$branch", (object?)branch ?? DBNull.Value);
                    command.Parameters.AddWithValue("$bill", (object?)bill ?? DBNull.Value);
                    command.Parameters.AddWithValue("$amount", amount.ToString(CultureInfo.InvariantCulture));
                    command.ExecuteNonQuery();
                    after = id.ToString();
                }
                pull.Commit();
                if (rows.Count < request.Limit) break;
            }
        }
    }

    // Read-only F8 projection. A late payment changes reconciled_at, not till_sessions.updated_at.
    private async Task PullTillResults(ActorSession session, CancellationToken token)
    {
        using var db = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
        if (!db.TillSessions.Any(s => s.ClosedAt != null) ||
            !db.WorkingStaff().Any(s => s.Id == session.ActorStaffId &&
                (s.Role == "owner" || s.Role == "manager"))) return;
        const string table = "all_till_results", column = "reconciled_at"; // separate cursor backfills pre-7.5 history
        var since = ReadCursor(table, column)?.Value - TimeSpan.FromMinutes(10);
        string? cursor = null, key = null;
        do
        {
            var page = new PullPageRequest("till_session_results", "reconciled_at", since, cursor, key, ["session_id"]);
            var rows = await rest.PullPageAsync(page, session, token);
            using var pull = database.BeginPullTransaction();
            foreach (var json in rows)
            {
                using var doc = JsonDocument.Parse(json);
                var row = doc.RootElement;
                var id = row.GetProperty("session_id").GetGuid();
                using var command = database.Connection.CreateCommand();
                command.Transaction = pull.Transaction;
                // Schema 12 uses the bare session GUID for owner alerts. Namespace ordinary
                // results separately so older clients never treat them as late.
                command.CommandText = """
                    update late_till_results set session_id=$id where session_id=$regular and $late=1;
                    insert or replace into late_till_results values (
                        case when $late then $id else $regular end,$expected,$variance,$at);
                    """;
                command.Parameters.AddWithValue("$regular", "regular/" + id.ToString().ToUpperInvariant());
                command.Parameters.AddWithValue("$late", row.GetProperty("late_records_flag").GetBoolean());
                command.Parameters.AddWithValue("$at", row.GetProperty(column).GetDateTimeOffset());
                command.Parameters.AddWithValue("$id", id);
                command.Parameters.AddWithValue("$expected", row.GetProperty("expected_cash").GetDecimal());
                command.Parameters.AddWithValue("$variance", row.GetProperty("variance").GetDecimal());
                command.ExecuteNonQuery();
                cursor = Cursor(json, "reconciled_at");
                key = id.ToString();
            }
            if (rows.Count > 0) SavePosition(table, column, DateTimeOffset.Parse(cursor!, CultureInfo.InvariantCulture), key!, pull.Transaction);
            pull.Commit();
            if (rows.Count < page.Limit) return;
        } while (true);
    }

    private static bool IsTransient(Exception error, CancellationToken cancellationToken) =>
        error is HttpRequestException or TimeoutException || error is SqliteException { SqliteErrorCode: 5 or 6 } ||
        error is OperationCanceledException && !cancellationToken.IsCancellationRequested;

    private PullResult Fail(SyncFailureKind kind, string message, Guid? actor = null)
    {
        FailureKind = kind; Banner = message;
        if (kind == SyncFailureKind.License) LicensePaused = true;
        if (kind == SyncFailureKind.Auth && actor is Guid id) _pausedActors.Add(id);
        if (kind is SyncFailureKind.Network or SyncFailureKind.Dependency)
            NextAttemptAt = _time.GetUtcNow() + SyncBackoff.Calculate(++_attempts, _random.NextDouble());
        return new PullResult(_applied, _pages);
    }

    private static HashSet<string> ProtectedRows(SalonDbContext context)
    {
        var rows = context.Outbox.AsNoTracking().Where(row => row.Status == "pending" || row.Status == "inflight" || row.Status == "dead")
            .Select(row => new { row.Table, row.RecordId, row.Payload }).ToList();
        var protectedRows = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            // Push-only directories have no EF mirror and cannot be overwritten by pull.
            if (!CursorColumns.ContainsKey(row.Table)) continue;
            var entity = context.Model.GetEntityTypes().Single(entity => entity.GetTableName() == row.Table);
            var keys = entity.FindPrimaryKey()!.Properties;
            var key = keys.Count == 1 && keys[0].ClrType == typeof(Guid) ? row.RecordId.ToString("D") : Key(row.Payload, entity);
            protectedRows.Add(row.Table + ":" + key);
        }
        return protectedRows;
    }

    private bool Apply(IEntityType entity, string json, SqliteTransaction transaction, HashSet<string> protectedRows, out bool skipped)
    {
        using var row = JsonDocument.Parse(json); var table = entity.GetTableName()!; var keys = entity.FindPrimaryKey()!.Properties;
        var key = Key(json, entity); skipped = protectedRows.Contains(table + ":" + key);
        if (skipped) return false;
        if (CursorColumns[table].Contains("updated_at") && keys.Count > 0)
        {
            var serverTime = row.RootElement.GetProperty("updated_at").GetDateTimeOffset();
            using (var check = database.Connection.CreateCommand())
            {
                check.Transaction = transaction; check.CommandText = $"select updated_at from \"{table}\" where {Where(keys, table)};";
                Bind(check, keys.Select((property, i) => (property, row.RootElement.GetProperty(Column(property, table)))).ToArray(), table);
                var local = check.ExecuteScalar();
                if (local is not null && local != DBNull.Value && serverTime <= DateTimeOffset.Parse((string)local, CultureInfo.InvariantCulture)) return false;
                if (local is not null) { OverwriteLog.Add(new PullOverwrite(table, key, serverTime)); Upsert(entity, row.RootElement, transaction); return true; }
            }
        }
        Upsert(entity, row.RootElement, transaction); return true;
    }

    internal static void Upsert(IEntityType entity, JsonElement row, SqliteTransaction transaction)
    {
        var table = entity.GetTableName()!; var properties = entity.GetProperties().ToArray(); var keys = entity.FindPrimaryKey()!.Properties;
        var changed = properties.Except(keys).ToArray(); var columns = properties.Select(property => '"' + Column(property, table) + '"').ToArray();
        using var command = transaction.Connection!.CreateCommand(); command.Transaction = transaction;
        command.CommandText = $"insert into \"{table}\" ({string.Join(",", columns)}) values ({string.Join(",", properties.Select((_, i) => "$p" + i))}) on conflict ({string.Join(",", keys.Select(property => '"' + Column(property, table) + '"'))}) do " +
            (changed.Length == 0 || OutboxTables.InsertOnly.Contains(table) ? "nothing" : "update set " + string.Join(",", changed.Select(property => '"' + Column(property, table) + "\"=excluded.\"" + Column(property, table) + '"')));
        Bind(command, properties.Select(property => (property, row.GetProperty(Column(property, table)))).ToArray(), table); command.ExecuteNonQuery();
    }

    private static void Bind(SqliteCommand command, IReadOnlyList<(IProperty Property, JsonElement Value)> values, string table)
    {
        for (var i = 0; i < values.Count; i++)
        {
            var (property, element) = values[i]; object value = element.ValueKind == JsonValueKind.Null ? DBNull.Value :
                property.ClrType == typeof(string) && element.ValueKind != JsonValueKind.String ? element.GetRawText() :
                JsonSerializer.Deserialize(element.GetRawText(), property.ClrType) ?? DBNull.Value;
            command.Parameters.Add(new SqliteParameter("$p" + i, value));
        }
    }

    private string ExpenseScope(Guid actor)
    {
        using var db = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
        var role = db.Staff.Where(x => x.Id == actor).Select(x => x.Role).SingleOrDefault();
        return $"expenses/{actor:N}/{role}";
    }

    private (DateTimeOffset Value, string Key)? ReadCursor(string table, string column)
    {
        using var command = database.Connection.CreateCommand(); command.CommandText = "select cursor_value,last_key from pull_cursors where table_name=$p0 and cursor_column=$p1;";
        command.Parameters.AddWithValue("$p0", table); command.Parameters.AddWithValue("$p1", column); using var reader = command.ExecuteReader();
        return reader.Read() ? (reader.GetDateTimeOffset(0), reader.GetString(1)) : null;
    }

    private void SaveCursor(string table, string column, string json, IEntityType entity, SqliteTransaction transaction)
    {
        using var document = JsonDocument.Parse(json);
        SavePosition(table, column, document.RootElement.GetProperty(column).GetDateTimeOffset(), Key(json, entity), transaction);
    }

    private void SavePosition(string table, string column, DateTimeOffset at, string key, SqliteTransaction transaction)
    {
        using var command = database.Connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "insert into pull_cursors(table_name,cursor_column,cursor_value,last_key) values($p0,$p1,$p2,$p3) on conflict(table_name,cursor_column) do update set cursor_value=$p2,last_key=$p3;";
        command.Parameters.AddWithValue("$p0", table); command.Parameters.AddWithValue("$p1", column);
        command.Parameters.AddWithValue("$p2", at); command.Parameters.AddWithValue("$p3", key); command.ExecuteNonQuery();
    }

    private IReadOnlyList<string> KeyColumns(string table)
    {
        using var context = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
        return context.Model.GetEntityTypes().Single(row => row.GetTableName() == table).FindPrimaryKey()!.Properties.Select(property => Column(property, table)).ToArray();
    }
    private static string Column(IProperty property, string table) => property.GetColumnName(StoreObjectIdentifier.Table(table, null))!;
    private static string Where(IReadOnlyList<IProperty> keys, string table) => string.Join(" and ", keys.Select((key, i) => '"' + Column(key, table) + "\"=$p" + i));
    private static string Key(string json, IEntityType entity)
    {
        using var row = JsonDocument.Parse(json); return string.Join("|", entity.FindPrimaryKey()!.Properties.Select(property => Text(row.RootElement.GetProperty(Column(property, entity.GetTableName()!)))));
    }
    private static string Text(JsonElement value) => value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();
    private static string Cursor(string json, string column)
    {
        using var row = JsonDocument.Parse(json); return row.RootElement.GetProperty(column).GetDateTimeOffset().ToString("O");
    }
}
