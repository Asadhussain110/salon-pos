using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Salon.Data;
using Salon.Sync;

namespace Salon.Tests;

/// <summary>Data-layer schema guards: local-only tables, their CHECK constraints, and schema upgrades.</summary>
public sealed class LocalDataSchemaTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SalonPosSchemaTests", Guid.NewGuid().ToString("N"));

    [Fact(DisplayName = "BIL-11/SYN-06: local-only tables carry their CHECK constraints and are never replicated")]
    public void BIL11_LocalOnlyTables_CheckConstraintsAndReplicationGuard()
    {
        Directory.CreateDirectory(_directory);
        var dbPath = Path.Combine(_directory, "schema.db");
        var keyPath = Path.Combine(_directory, "schema.key");
        using var db = LocalDatabase.Open(dbPath, keyPath, new FakeKeyProtector());
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        context.Database.EnsureCreated();

        // The local-only set is exact; migration-managed tables are excluded too.
        Assert.Equal(new[] { "bill_counter", "bill_void_audit", "dead_letter_resolutions", "drawer_opens", "dues_snapshot", "expense_directory", "late_till_results", "local_cash_payments", "local_device", "local_expense_categories", "local_suppliers", "outbox", "pin_unlock_states", "pull_cursors", "schema_version", "staff_pin_audit", "sync_error_events" },
            OutboxTables.LocalOnly.OrderBy(name => name, StringComparer.Ordinal));

        foreach (var name in OutboxTables.LocalOnly)
            Assert.DoesNotContain(name, OutboxTables.Replicated);

        // SQLite materialises EF Core's HasCheckConstraint calls into the stored CREATE TABLE sql.
        var createSql = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var cmd = db.Connection.CreateCommand())
        {
            cmd.CommandText = "select name, sql from sqlite_master where type = 'table' and name in ('local_device', 'bill_counter', 'outbox', 'local_cash_payments', 'schema_version', 'dead_letter_resolutions', 'pin_unlock_states', 'pull_cursors', 'sync_error_events', 'staff_pin_audit', 'drawer_opens', 'bill_void_audit', 'late_till_results', 'local_expense_categories', 'local_suppliers', 'dues_snapshot', 'expense_directory');";
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) createSql[reader.GetString(0)] = reader.GetString(1);
        }
        Assert.Equal(OutboxTables.LocalOnly.Count, createSql.Count);
        Assert.Contains("session_id text primary key", createSql["late_till_results"], StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => OutboxMessage.Create("late_till_results", "insert", Guid.NewGuid(), "{}", Guid.NewGuid()));
        Assert.Equal(16L, Scalar(db, "select version from schema_version where id = 1;"));
        Assert.Contains("id = 1", createSql["local_device"], StringComparison.Ordinal);
        Assert.Contains("*[^A-Z0-9]*", createSql["local_device"], StringComparison.Ordinal);
        Assert.Contains("last_number >= 1", createSql["bill_counter"], StringComparison.Ordinal);
        Assert.Contains("op in ('insert', 'update', 'rpc')", createSql["outbox"], StringComparison.Ordinal);
        Assert.Contains("status in ('pending', 'inflight', 'done', 'dead')", createSql["outbox"], StringComparison.Ordinal);
        Assert.Contains("length(trim(note)) > 0", createSql["dead_letter_resolutions"], StringComparison.Ordinal);
        Assert.Contains("primary key (table_name, cursor_column)", createSql["pull_cursors"], StringComparison.Ordinal);
        Assert.Contains("occurred_at text not null", createSql["sync_error_events"], StringComparison.Ordinal);
        Assert.Contains("failed_count integer not null", createSql["pin_unlock_states"], StringComparison.Ordinal);
        Assert.Contains("failed_count between 0 and 5", createSql["pin_unlock_states"], StringComparison.Ordinal);
        Assert.Contains("operation in ('set', 'reset')", createSql["staff_pin_audit"], StringComparison.Ordinal);
        Assert.DoesNotContain("pin_hash", createSql["staff_pin_audit"], StringComparison.Ordinal);

        // F37 marker intentionally has no pay kind, payee, note or other salary_payments detail.
        using (var columns = db.Connection.CreateCommand())
        {
            columns.CommandText = "select name from pragma_table_info('local_cash_payments') order by name;";
            using var reader = columns.ExecuteReader();
            var names = new List<string>();
            while (reader.Read()) names.Add(reader.GetString(0));
            Assert.Equal(new[] { "actor_staff_id", "amount", "id", "paid_at", "till_session_id" }, names);
        }

        // Enforcement proof, not just DDL text: an out-of-range counter row must be rejected.
        LocalCashPayments.Record(db, Guid.NewGuid(), 125.50m, DateTimeOffset.UtcNow, Guid.NewGuid());
        Assert.Equal(0L, Scalar(db, "select count(*) from outbox;"));
        using var write = db.Connection.CreateCommand();
        write.CommandText = "insert into bill_counter (prefix, last_number, updated_at) values ('D1', 0, '2026-01-01');";
        var ex = Assert.ThrowsAny<Exception>(() => write.ExecuteNonQuery());
        Assert.Contains("ck_bill_counter_last_number", ex.Message, StringComparison.Ordinal);

        // D4/SYN-05: a resolution cannot point at a row that is not in the outbox (FK 19), and the
        // local-only note table exists with enforcement active on a freshly created database.
        using var badResolution = db.Connection.CreateCommand();
        badResolution.CommandText = "insert into dead_letter_resolutions (id, outbox_seq, actor_staff_id, note, resolved_at) values ('00000000-0000-0000-0000-000000000001', 999999, '00000000-0000-0000-0000-000000000002', 'note', '2026-11-22T10:00:00Z');";
        var fk = Assert.ThrowsAny<Exception>(() => badResolution.ExecuteNonQuery());
        Assert.Contains("FOREIGN KEY", fk.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact(DisplayName = "SYN-06/F41/F42: legacy no-FK database upgrades to v12 without data loss and idempotently")]
    public void SYN06_OldSchema_Upgrade_PreservesData_AndIsIdempotent()
    {
        var dbPath = Path.Combine(_directory, "upgrade.db");
        var keyPath = Path.Combine(_directory, "upgrade.key");
        var branch = Guid.NewGuid();
        var device = Guid.NewGuid();
        var customer = Guid.NewGuid();
        using (var db = LocalDatabase.Open(dbPath, keyPath, new FakeKeyProtector()))
        {
            // Write the sentinels through EF first so every value is stored in EF's exact formats.
            using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
            context.Branches.Add(new Branch(branch, "Keep me", null, null, true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
            context.Devices.Add(new Device(device, branch, "Front desk PC", "D1", "windows", true, false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
            context.Customers.Add(new Customer(customer, "03211234567", "Imran Qureshi", null, null, null, true, null, true, device, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
            context.SaveChanges();
            // Reproduce the actually shipped slice-2 layout: identical tables/data but NO foreign
            // keys anywhere, no schema_version, no local_cash_payments - and one replicated table
            // (bills) missing entirely, so the v3 healing path is exercised, not just assumed.
            StripForeignKeys(db);
            Execute(db, "drop table bills; drop table expense_directory; drop table dues_snapshot; drop table local_suppliers; drop table local_expense_categories; drop table late_till_results; drop table local_cash_payments; drop table schema_version;");
        }

        for (var reopen = 0; reopen < 2; reopen++)
        {
            using var db = LocalDatabase.Open(dbPath, keyPath, new FakeKeyProtector());
            Assert.Equal(16L, Scalar(db, "select version from schema_version where id = 1;"));
            Assert.Equal(1L, Scalar(db, "select count(*) from sqlite_schema where type = 'table' and name = 'local_cash_payments';"));
            Assert.Equal(4L, Scalar(db, "select count(*) from pragma_table_info('late_till_results');"));
            Assert.Equal(6L, Scalar(db, "select count(*) from pragma_table_info('local_expense_categories');"));
            Assert.Equal(6L, Scalar(db, "select count(*) from pragma_table_info('local_suppliers');"));
            Assert.Equal(4L, Scalar(db, "select count(*) from pragma_table_info('expense_directory');"));
            Assert.Equal(1L, Scalar(db, "select count(*) from sqlite_schema where type = 'table' and name = 'dead_letter_resolutions';"));
            Assert.Equal(1L, Scalar(db, "select count(*) from sqlite_schema where type = 'table' and name = 'pull_cursors';"));
            Assert.Equal(1L, Scalar(db, "select count(*) from sqlite_schema where type = 'table' and name = 'sync_error_events';"));
            Assert.Equal(1L, Scalar(db, "select count(*) from sqlite_schema where type = 'table' and name = 'pin_unlock_states';"));
            Assert.Equal(1L, Scalar(db, "select count(*) from sqlite_schema where type = 'table' and name = 'staff_pin_audit';"));
            // The rebuilt tables really carry the /sql/02 foreign keys now.
            Assert.True(Scalar(db, "select count(*) from pragma_foreign_key_list('bill_payments');") > 0);
            Assert.Equal(0L, Scalar(db, "select count(*) from sqlite_schema where name like 'legacy_v3_%';"));
            Assert.Equal(0L, Scalar(db, "select count(*) from sqlite_master where sql is not null and instr(sql, 'legacy_') > 0;"));
            using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
            Assert.Equal("Keep me", context.Branches.Single(row => row.Id == branch).Name);
            Assert.Equal(branch, context.Devices.Single(row => row.Id == device).BranchId);
            Assert.Equal(device, context.Customers.Single(row => row.Id == customer).DeviceId);
            // bills was DROPPED in the legacy simulation: its existence here proves the upgrade
            // healed the missing table (F42), and bill_payments survived the strip untouched.
            Assert.Empty(context.Bills);
            Assert.Empty(context.BillPayments);
        }
    }

    [Fact(DisplayName = "SYN-06/F41: a legacy orphan row aborts the upgrade fail-closed without data loss")]
    public void SYN06_OldSchema_Upgrade_RejectsLegacyOrphans()
    {
        var dbPath = Path.Combine(_directory, "orphan-upgrade.db");
        var keyPath = Path.Combine(_directory, "orphan-upgrade.key");
        var branch = Guid.NewGuid();
        using (var db = LocalDatabase.Open(dbPath, keyPath, new FakeKeyProtector()))
        {
            using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
            context.Branches.Add(new Branch(branch, "Keep me", null, null, true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
            context.SaveChanges();
            StripForeignKeys(db);
            // With the FK-free legacy schema in place, an orphan device row is insertable - exactly
            // the corruption class the old slice-2 database could accumulate (F31's root cause).
            Execute(db, """
                insert into devices (id,branch_id,name,bill_prefix,platform,is_main_till_pc,is_revoked,created_at,updated_at)
                values ('50000000-0000-0000-0000-000000000005','60000000-0000-0000-0000-000000000006',
                        'Orphan PC','D9','windows',0,0,'2026-11-21 10:00:00+00:00','2026-11-21 10:00:00+00:00');
                """);
            Execute(db, "drop table local_cash_payments; drop table schema_version;");
        }

        // First open: the v3 integrity gate rejects the orphan and rolls the whole upgrade back.
        var error = Assert.Throws<InvalidOperationException>(() => LocalDatabase.Open(dbPath, keyPath, new FakeKeyProtector()));
        Assert.Contains("violate the /sql/02 foreign keys", error.Message, StringComparison.Ordinal);
        Assert.Contains("restore from backup", error.Message, StringComparison.OrdinalIgnoreCase);
        // Fail-closed is deterministic and state-preserving: reopening fails identically because
        // the version stamp rolled back with the tables (no partial upgrade was committed).
        var again = Assert.Throws<InvalidOperationException>(() => LocalDatabase.Open(dbPath, keyPath, new FakeKeyProtector()));
        Assert.Equal(error.Message, again.Message);
    }

    [Fact(DisplayName = "SYN-01/STF-05: v9 outbox upgrade preserves rows, seq and indexes and allows rpc")]
    public void SYN01_STF05_OutboxRpcUpgrade_PreservesRowsAndIndexes()
    {
        var dbPath = Path.Combine(_directory, "rpc-upgrade.db");
        var keyPath = Path.Combine(_directory, "rpc-upgrade.key");
        var recordId = Guid.NewGuid();
        long originalSeq;
        using (var db = LocalDatabase.Open(dbPath, keyPath, new FakeKeyProtector()))
        {
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                context.Outbox.Add(OutboxMessage.Create("branches", "insert", recordId, "{}", Guid.NewGuid()));
                context.SaveChanges();
            }
            originalSeq = Scalar(db, "select seq from outbox;");
            var create = Text(db, "select sql from sqlite_master where type='table' and name='outbox';");
            var indexes = Text(db, "select group_concat(sql,';') from sqlite_master where type='index' and tbl_name='outbox' and sql is not null;");
            Execute(db, "PRAGMA foreign_keys=OFF; alter table outbox rename to legacy_v8_outbox;");
            Execute(db, create.Replace("op in ('insert', 'update', 'rpc')", "op in ('insert', 'update')"));
            Execute(db, """
                insert into outbox (seq,id,"table",op,record_id,payload,actor_staff_id,depends_on,status,attempts,next_attempt_at,error_class,error_message,created_at)
                select seq,id,"table",op,record_id,payload,actor_staff_id,depends_on,status,attempts,next_attempt_at,error_class,error_message,created_at from legacy_v8_outbox;
                """);
            Execute(db, "drop table legacy_v8_outbox;");
            Execute(db, indexes);
            Execute(db, "update schema_version set version=8 where id=1; PRAGMA foreign_keys=ON;");
        }
        using (var db = LocalDatabase.Open(dbPath, keyPath, new FakeKeyProtector()))
        {
            Assert.Equal(16L, Scalar(db, "select version from schema_version where id = 1;"));
            Assert.Equal(originalSeq, Scalar(db, "select seq from outbox;"));
            Assert.Equal(2L, Scalar(db, "select count(*) from sqlite_master where type='index' and tbl_name='outbox' and sql is not null;"));
            Assert.Contains("op in ('insert', 'update', 'rpc')",
                Text(db, "select sql from sqlite_master where type='table' and name='outbox';"), StringComparison.Ordinal);
            using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
            Assert.Equal(recordId, context.Outbox.Single().RecordId);
        }
    }

    [Fact(DisplayName = "SYN-05 R5-3: a real v8 to v9 upgrade keeps dead-letter resolutions on the real outbox")]
    public void SYN05_R5_3_V8ToV9_DeadLetterResolutionsStayUsable()
    {
        var dbPath = Path.Combine(_directory, "v8-dead-letter.db");
        var keyPath = Path.Combine(_directory, "v8-dead-letter.key");
        var manager = Guid.NewGuid();
        var resolvedRecord = Guid.NewGuid();
        var resolveRecord = Guid.NewGuid();
        var retryRecord = Guid.NewGuid();
        long resolvedSeq, resolveSeq, retrySeq;
        using (var db = LocalDatabase.Open(dbPath, keyPath, new FakeKeyProtector()))
        {
            using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
            {
                context.Staff.Add(new Staff(manager, null, "Manager", "manager", null, null,
                    new DateOnly(2026, 1, 1), null, true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
                context.Outbox.AddRange(
                    OutboxMessage.Create("customers", "insert", resolvedRecord, "{}", manager) with { Status = "dead" },
                    OutboxMessage.Create("customers", "insert", resolveRecord, "{}", manager) with { Status = "dead" },
                    OutboxMessage.Create("customers", "insert", retryRecord, "{}", manager) with { Status = "dead" });
                context.SaveChanges();
            }
            resolvedSeq = SeqOf(db, resolvedRecord);
            resolveSeq = SeqOf(db, resolveRecord);
            retrySeq = SeqOf(db, retryRecord);
            var create = Text(db, "select sql from sqlite_master where type='table' and name='outbox';");
            var indexes = Text(db, "select group_concat(sql,';') from sqlite_master where type='index' and tbl_name='outbox' and sql is not null;");
            Execute(db, "PRAGMA foreign_keys=OFF; alter table outbox rename to legacy_v8_outbox;");
            Execute(db, create.Replace("op in ('insert', 'update', 'rpc')", "op in ('insert', 'update')"));
            Execute(db, """
                insert into outbox (seq,id,"table",op,record_id,payload,actor_staff_id,depends_on,status,attempts,next_attempt_at,error_class,error_message,created_at)
                select seq,id,"table",op,record_id,payload,actor_staff_id,depends_on,status,attempts,next_attempt_at,error_class,error_message,created_at from legacy_v8_outbox;
                """);
            Execute(db, "drop table legacy_v8_outbox;");
            Execute(db, indexes);
            // A genuine v8 database has dead_letter_resolutions referencing the real outbox.
            Execute(db, "drop table dead_letter_resolutions;");
            Execute(db, """
                create table dead_letter_resolutions (
                  id text not null primary key,
                  outbox_seq integer not null unique references outbox (seq),
                  actor_staff_id text not null references staff (id),
                  note text not null check (length(trim(note)) > 0),
                  resolved_at text not null);
                """);
            Execute(db, $"insert into dead_letter_resolutions (id,outbox_seq,actor_staff_id,note,resolved_at) values ('{Guid.NewGuid()}',{resolvedSeq},'{manager.ToString().ToUpperInvariant()}','fixed before upgrade','2026-12-08T00:00:00Z');");
            Execute(db, "update schema_version set version=8 where id=1; PRAGMA foreign_keys=ON;");
        }

        for (var reopen = 0; reopen < 2; reopen++)
        {
            using var db = LocalDatabase.Open(dbPath, keyPath, new FakeKeyProtector());
            Assert.Equal(16L, Scalar(db, "select version from schema_version where id = 1;"));
            Assert.Equal(0L, Scalar(db, "select count(*) from sqlite_schema where name like 'legacy_v9_%';"));
            Assert.Equal("outbox", Text(db, "select \"table\" from pragma_foreign_key_list('dead_letter_resolutions') where \"from\"='outbox_seq';"));
            Assert.Equal(1L, Scalar(db, $"select count(*) from dead_letter_resolutions where outbox_seq={resolvedSeq};"));
            if (reopen == 0)
            {
                DeadLetters.Resolve(db, resolveSeq, manager, "fixed after upgrade",
                    new DateTimeOffset(2026, 12, 8, 12, 0, 0, TimeSpan.Zero));
                DeadLetters.Retry(db, retrySeq, manager);
                Assert.Equal("pending", Text(db, $"select status from outbox where seq={retrySeq};"));
            }
        }
    }

    private static long SeqOf(LocalDatabase db, Guid recordId) =>
        Scalar(db, $"select seq from outbox where record_id='{recordId.ToString().ToUpperInvariant()}';");

    private static string Text(LocalDatabase db, string sql)
    {
        using var command = db.Connection.CreateCommand();
        command.CommandText = sql;
        return (string)command.ExecuteScalar()!;
    }

    /// <summary>
    /// Converts every replicated table into its legacy slice-2 shape: same columns, same rows,
    /// no foreign keys, no explicit indexes - by renaming, recreating from pragma_table_info and
    /// copying back. FK enforcement is disabled for the surgery and restored afterwards.
    /// </summary>
    private static void StripForeignKeys(LocalDatabase db)
    {
        Execute(db, "PRAGMA foreign_keys = OFF;");
        try
        {
            foreach (var table in OutboxTables.Replicated)
            {
                var columns = new List<(string Name, string Type, bool NotNull, long Pk)>();
                using (var read = db.Connection.CreateCommand())
                {
                    read.CommandText = $"select name, type, \"notnull\", pk from pragma_table_info('{table}');";
                    using var reader = read.ExecuteReader();
                    while (reader.Read())
                        columns.Add((reader.GetString(0), reader.GetString(1), reader.GetInt64(2) > 0, reader.GetInt64(3)));
                }
                var definition = string.Join(", ", columns.Select(column =>
                    $"\"{column.Name}\" {column.Type}" + (column.NotNull ? " not null" : "")));
                var primaryKey = string.Join(", ", columns.Where(column => column.Pk > 0)
                    .OrderBy(column => column.Pk).Select(column => $"\"{column.Name}\""));
                if (primaryKey.Length > 0) definition += $", primary key ({primaryKey})";
                var names = string.Join(", ", columns.Select(column => $"\"{column.Name}\""));
                Execute(db, $"alter table \"{table}\" rename to \"strip_{table}\";");
                Execute(db, $"create table \"{table}\" ({definition});");
                Execute(db, $"insert into \"{table}\" ({names}) select {names} from \"strip_{table}\";");
                Execute(db, $"drop table \"strip_{table}\";");
            }
        }
        finally
        {
            Execute(db, "PRAGMA foreign_keys = ON;");
        }
    }

    private static long Scalar(LocalDatabase db, string sql)
    {
        using var command = db.Connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private static void Execute(LocalDatabase db, string sql)
    {
        using var command = db.Connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    private sealed class FakeKeyProtector : ILocalKeyProtector
    {
        public byte[] Protect(byte[] plaintext) => plaintext.Select(value => (byte)(value ^ 0xa5)).ToArray();
        public byte[] Unprotect(byte[] protectedBytes) => protectedBytes.Select(value => (byte)(value ^ 0xa5)).ToArray();
    }
}
