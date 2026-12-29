using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Salon.Data;

/// <summary>Versioned local SQLite schema. EnsureCreated bootstraps version 1 only; every later change is an ordered step.</summary>
public static class LocalSchema
{
    public const int CurrentVersion = 16;
    private static readonly IReadOnlyList<Action<SqliteConnection, SqliteTransaction>> UpgradeSteps =
    [
        AddLocalCashPayments,
        AddForeignKeysV3,
        AddDeadLetterResolutionsV4,
        AddPullCursorsV5,
        AddSyncErrorEventsV6,
        AddPinUnlockStatesV7,
        AddStaffPinAuditV8,
        AddOutboxRpcV9,
        AddReceiptActivityV10,
        (connection, transaction) => Execute(connection, transaction, """
            create table if not exists bill_void_audit (
              bill_id text not null primary key references bills (id),
              initiated_by text not null references staff (id),
              actor_staff_id text not null references staff (id), created_at text not null);
            """),
        (connection, transaction) => Execute(connection, transaction, """
            create table if not exists late_till_results (
              session_id text primary key, expected_cash text not null, variance text not null, reconciled_at text not null);
            """),
        (connection, transaction) => Execute(connection, transaction, """
            create table if not exists local_expense_categories (
              id text primary key, code text not null unique, name text not null,
              actor_staff_id text not null references staff(id), device_id text not null references devices(id),
              branch_id text not null references branches(id));
            """),
        (connection, transaction) => Execute(connection, transaction, """
            create table if not exists local_suppliers (
              id text primary key, name text not null, phone text, address text, notes text, is_active integer not null);
            """),
        (connection, transaction) => Execute(connection, transaction, """
            create table if not exists dues_snapshot (
              source text not null, id text not null, customer_id text not null, branch_id text,
              bill_id text, amount text not null, primary key(source,id));
            """),
        (connection, transaction) => Execute(connection, transaction, """
            create table if not exists expense_directory (id text primary key, code text not null unique, name text not null, active integer not null);
            """),
    ];

    /// <summary>
    /// STF-05 version 9: the outbox op CHECK gains 'rpc'. The table is rebuilt because SQLite cannot
    /// alter a CHECK in place; seq, rows, indexes and the dead-letter FK are preserved.
    /// </summary>
    private static void AddOutboxRpcV9(SqliteConnection connection, SqliteTransaction transaction)
    {
        var existing = TableSql(connection, transaction, "outbox");
        if (existing is null || existing.Contains("'rpc'", StringComparison.Ordinal)) return;
        var columns = ColumnNames(connection, transaction, "outbox");
        var indexes = IndexSql(connection, transaction, "outbox");
        var (tables, _) = CanonicalDdl();
        if (!tables.TryGetValue("outbox", out var createSql))
            throw new InvalidOperationException("Local model has no canonical DDL for the outbox.");
        // R5-3: SQLite's default ALTER TABLE RENAME rewrites dead_letter_resolutions'
        // REFERENCES to the legacy name even with foreign_keys=OFF, and dropping the
        // legacy table then leaves a dangling FK. legacy_alter_table=ON restores the
        // old behaviour: the rename does not touch other tables' FK clauses, so the
        // dependent FK keeps pointing at the name "outbox" throughout the rebuild.
        var list = string.Join(", ", columns.Select(column => "\"" + column + "\""));
        Execute(connection, transaction, "PRAGMA legacy_alter_table = ON;");
        try
        {
            Execute(connection, transaction, "alter table outbox rename to legacy_v9_outbox;");
            Execute(connection, transaction, createSql);
            Execute(connection, transaction,
                $"insert into outbox ({list}) select {list} from legacy_v9_outbox;");
            Execute(connection, transaction, "drop table legacy_v9_outbox;");
        }
        finally
        {
            Execute(connection, transaction, "PRAGMA legacy_alter_table = OFF;");
        }
        foreach (var index in indexes) Execute(connection, transaction, index);
    }

    private static void AddReceiptActivityV10(SqliteConnection connection, SqliteTransaction transaction) =>
        Execute(connection, transaction, """
            create table if not exists bill_shares (
              id text not null primary key, bill_id text not null references bills (id),
              branch_id text not null references branches (id), device_id text not null references devices (id),
              channel text not null check (channel in ('print', 'whatsapp', 'email')), to_address text,
              created_at text not null, created_by text references staff (id), synced_at text not null);
            create index if not exists ix_bill_shares_bill_id on bill_shares (bill_id);
            create table if not exists drawer_opens (
              id text not null primary key, device_id text not null references devices (id),
              actor_staff_id text not null references staff (id), created_at text not null);
            """);

    /// <summary>STF-05/SEC-07: attributable local PIN set/reset audit; no PIN or hash column exists.</summary>
    private static void AddStaffPinAuditV8(SqliteConnection connection, SqliteTransaction transaction) =>
        Execute(connection, transaction, """
            create table if not exists staff_pin_audit (
              id text not null primary key,
              actor_staff_id text not null references staff (id),
              target_staff_id text not null references staff (id),
              operation text not null check (operation in ('set', 'reset')),
              created_at text not null);
            """);

    private static void AddPinUnlockStatesV7(SqliteConnection connection, SqliteTransaction transaction) =>
        Execute(connection, transaction, """
            create table if not exists pin_unlock_states (
              staff_id text not null primary key references staff (id) on delete cascade,
              failed_count integer not null check (failed_count between 0 and 5),
              locked_until text);
            """);

    private static void AddSyncErrorEventsV6(SqliteConnection connection, SqliteTransaction transaction) =>
        Execute(connection, transaction, """
            create table if not exists sync_error_events (
              seq integer primary key autoincrement,
              occurred_at text not null);
            create index if not exists ix_sync_error_events_occurred on sync_error_events (occurred_at);
            """);

    private static void AddPullCursorsV5(SqliteConnection connection, SqliteTransaction transaction) =>
        Execute(connection, transaction, """
            create table if not exists pull_cursors (
              table_name text not null,
              cursor_column text not null,
              cursor_value text not null,
              last_key text not null,
              primary key (table_name, cursor_column));
            """);

    public static void Upgrade(SqliteConnection connection)
    {
        InitializeVersionOne(connection);
        var version = ReadVersion(connection);
        if (version > CurrentVersion)
            throw new InvalidOperationException($"Local database schema version {version} is newer than supported version {CurrentVersion}.");

        if (version < CurrentVersion)
        {
            // The v3 table rebuild performs renames/drops that SQLite rejects while FK enforcement
            // is active. foreign_keys is a no-op inside a transaction, so it is toggled around the
            // whole loop; integrity is enforced instead by PRAGMA foreign_key_check before commit
            // and LocalDatabase.Open re-verifies enforcement after the upgrade.
            Execute(connection, "PRAGMA foreign_keys = OFF;");
            try
            {
                while (version < CurrentVersion)
                {
                    using var transaction = connection.BeginTransaction(deferred: false);
                    UpgradeSteps[version - 1](connection, transaction);
                    using var command = connection.CreateCommand();
                    command.Transaction = transaction;
                    command.CommandText = "update schema_version set version = $version where id = 1;";
                    command.Parameters.AddWithValue("$version", version + 1);
                    command.ExecuteNonQuery();
                    transaction.Commit();
                    version++;
                }
            }
            finally
            {
                Execute(connection, "PRAGMA foreign_keys = ON;");
            }
        }
    }

    private static void InitializeVersionOne(SqliteConnection connection)
    {
        if (TableExists(connection, "schema_version")) return;
        var fresh = Scalar<long>(connection,
            "select count(*) from sqlite_schema where name not like 'sqlite_%';") == 0;
        if (fresh)
        {
            using var context = new SalonDbContext(
                new DbContextOptionsBuilder<SalonDbContext>().UseSqlite(connection).Options);
            context.Database.EnsureCreated();
        }

        using var transaction = connection.BeginTransaction(deferred: false);
        Execute(connection, transaction, """
            create table schema_version (
              id integer primary key check (id = 1),
              version integer not null check (version >= 1));
            insert into schema_version (id, version) values (1, 1);
            """);
        transaction.Commit();
    }

    private static void AddLocalCashPayments(SqliteConnection connection, SqliteTransaction transaction) =>
        Execute(connection, transaction, """
            create table if not exists local_cash_payments (
              id text not null primary key,
              amount text not null,
              paid_at text not null,
              till_session_id text not null,
              actor_staff_id text not null);
            create index if not exists ix_local_cash_payments_session
              on local_cash_payments (till_session_id);
            """);

    /// <summary>
    /// D4/SYN-05 version 4: audited local dead-letter resolutions. The server schema has no
    /// client-writable place for the note (audit_log is trigger-written and NEVER-replicate),
    /// so the note stays in the encrypted local database; the outbox row itself is never deleted.
    /// </summary>
    private static void AddDeadLetterResolutionsV4(SqliteConnection connection, SqliteTransaction transaction) =>
        Execute(connection, transaction, """
            create table if not exists dead_letter_resolutions (
              id text not null primary key,
              outbox_seq integer not null unique references outbox (seq),
              actor_staff_id text not null references staff (id),
              note text not null check (length(trim(note)) > 0),
              resolved_at text not null);
            """);

    /// <summary>
    /// F41/F42 version 3: rebuild the 29 replicated tables so they carry the /sql/02 foreign keys.
    /// Existing rows are copied unchanged; any row that would violate a foreign key aborts the
    /// upgrade (rollback) so legacy orphans are never silently imported. Fresh databases created
    /// by the current model already declare the keys and skip the rebuild.
    /// </summary>
    private static void AddForeignKeysV3(SqliteConnection connection, SqliteTransaction transaction)
    {
        if (ForeignKeyCount(connection, transaction, "bill_payments") > 0) return;

        var (tables, indexes) = CanonicalDdl();
        foreach (var table in OutboxTables.Replicated)
        {
            if (!TableExists(connection, transaction, table)) continue;
            DropIndexes(connection, transaction, table);
            Execute(connection, transaction, $"alter table \"{table}\" rename to \"legacy_v3_{table}\";");
        }
        foreach (var table in OutboxTables.Replicated)
        {
            if (!tables.TryGetValue(table, out var createSql))
                throw new InvalidOperationException($"Local model has no canonical DDL for replicated table '{table}'.");
            Execute(connection, transaction, createSql);
        }
        foreach (var createIndex in indexes)
            Execute(connection, transaction, createIndex);
        foreach (var table in OutboxTables.Replicated)
        {
            if (!TableExists(connection, transaction, $"legacy_v3_{table}")) continue;
            // A legacy column the current model does not know would be silently discarded by the
            // copy; abort instead so the operator can inspect the database before any rebuild.
            var extra = ColumnNames(connection, transaction, $"legacy_v3_{table}")
                .Except(ColumnNames(connection, transaction, table), StringComparer.Ordinal).ToList();
            if (extra.Count > 0)
                throw new InvalidOperationException(
                    $"Legacy table '{table}' has columns unknown to the current model ({string.Join(", ", extra)}); " +
                    "the upgrade was rolled back rather than silently discard them.");
            var columns = ColumnNames(connection, transaction, table);
            var list = string.Join(", ", columns.Select(column => $"\"{column}\""));
            Execute(connection, transaction,
                $"insert into \"{table}\" ({list}) select {list} from \"legacy_v3_{table}\";");
        }

        // Integrity gate INSIDE the transaction: legacy orphans roll the whole upgrade back.
        using (var check = connection.CreateCommand())
        {
            check.Transaction = transaction;
            check.CommandText = "PRAGMA foreign_key_check;";
            using var reader = check.ExecuteReader();
            if (reader.Read())
                throw new InvalidOperationException(
                    $"Local database rows violate the /sql/02 foreign keys (first offending table '{reader.GetString(0)}'). " +
                    "The upgrade was rolled back; restore from backup or repair those rows first.");
        }

        foreach (var table in OutboxTables.Replicated)
            if (TableExists(connection, transaction, $"legacy_v3_{table}"))
                Execute(connection, transaction, $"drop table \"legacy_v3_{table}\";");
    }

    /// <summary>The canonical current-model DDL, generated on a throwaway non-pooled in-memory
    /// database so it can never drift from (or be shared with) any other database.</summary>
    private static (Dictionary<string, string> Tables, List<string> Indexes) CanonicalDdl()
    {
        using var scratch = new SqliteConnection("Data Source=:memory:;Pooling=False;");
        scratch.Open();
        using (var context = new SalonDbContext(
            new DbContextOptionsBuilder<SalonDbContext>().UseSqlite(scratch).Options))
        {
            context.Database.EnsureCreated();
        }

        var tables = new Dictionary<string, string>(StringComparer.Ordinal);
        var indexes = new List<string>();
        using (var command = scratch.CreateCommand())
        {
            command.CommandText = "select type, name, tbl_name, sql from sqlite_master where sql is not null;";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (reader.GetString(0) == "table") tables[reader.GetString(1)] = reader.GetString(3);
                else if (reader.GetString(0) == "index" && OutboxTables.Replicated.Contains(reader.GetString(2)))
                    indexes.Add(reader.GetString(3));
            }
        }
        return (tables, indexes);
    }

    private static long ForeignKeyCount(SqliteConnection connection, SqliteTransaction transaction, string table)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"select count(*) from pragma_foreign_key_list('{table}');";
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private static void DropIndexes(SqliteConnection connection, SqliteTransaction transaction, string table)
    {
        var indexNames = new List<string>();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText =
                "select name from sqlite_master where type = 'index' and tbl_name = $table and sql is not null;";
            command.Parameters.AddWithValue("$table", table);
            using var reader = command.ExecuteReader();
            while (reader.Read()) indexNames.Add(reader.GetString(0));
        }
        foreach (var name in indexNames)
            Execute(connection, transaction, $"drop index if exists \"{name}\";");
    }

    private static IReadOnlyList<string> ColumnNames(SqliteConnection connection, SqliteTransaction transaction, string table)
    {
        var columns = new List<string>();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"select name from pragma_table_info('{table}') order by cid;";
        using var reader = command.ExecuteReader();
        while (reader.Read()) columns.Add(reader.GetString(0));
        return columns;
    }

    private static int ReadVersion(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "select version from schema_version where id = 1;";
        return Convert.ToInt32(command.ExecuteScalar());
    }

    private static string? TableSql(SqliteConnection connection, SqliteTransaction transaction, string table)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "select sql from sqlite_master where type = 'table' and name = $table;";
        command.Parameters.AddWithValue("$table", table);
        return command.ExecuteScalar() as string;
    }

    private static IReadOnlyList<string> IndexSql(SqliteConnection connection, SqliteTransaction transaction, string table)
    {
        var indexes = new List<string>();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "select sql from sqlite_master where type = 'index' and tbl_name = $table and sql is not null;";
        command.Parameters.AddWithValue("$table", table);
        using var reader = command.ExecuteReader();
        while (reader.Read()) indexes.Add(reader.GetString(0));
        return indexes;
    }

    private static bool TableExists(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "select count(*) from sqlite_schema where type = 'table' and name = $name;";
        command.Parameters.AddWithValue("$name", table);
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }

    private static bool TableExists(SqliteConnection connection, SqliteTransaction transaction, string table)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "select count(*) from sqlite_schema where type = 'table' and name = $table;";
        command.Parameters.AddWithValue("$table", table);
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }

    private static void Execute(SqliteConnection connection, SqliteTransaction transaction, string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static T Scalar<T>(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (T?)Convert.ChangeType(command.ExecuteScalar(), typeof(T))
            ?? throw new InvalidOperationException("Local schema query returned no value.");
    }
}
