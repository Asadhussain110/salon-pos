using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Salon.Data;

namespace Salon.Tests;

/// <summary>Data-layer schema guards: local-only tables and their CHECK constraints.</summary>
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
        Assert.Equal(new[] { "bill_counter", "local_cash_payments", "local_device", "outbox", "schema_version" },
            OutboxTables.LocalOnly.OrderBy(name => name, StringComparer.Ordinal));

        foreach (var name in OutboxTables.LocalOnly)
            Assert.DoesNotContain(name, OutboxTables.Replicated);

        // SQLite materialises EF Core's HasCheckConstraint calls into the stored CREATE TABLE sql.
        var createSql = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var cmd = db.Connection.CreateCommand())
        {
            cmd.CommandText = "select name, sql from sqlite_master where type = 'table' and name in ('local_device', 'bill_counter', 'outbox', 'local_cash_payments', 'schema_version');";
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) createSql[reader.GetString(0)] = reader.GetString(1);
        }
        Assert.Equal(5, createSql.Count);
        Assert.Equal(2L, Scalar(db, "select version from schema_version where id = 1;"));
        Assert.Contains("id = 1", createSql["local_device"], StringComparison.Ordinal);
        Assert.Contains("*[^A-Z0-9]*", createSql["local_device"], StringComparison.Ordinal);
        Assert.Contains("last_number >= 1", createSql["bill_counter"], StringComparison.Ordinal);
        Assert.Contains("op in ('insert', 'update')", createSql["outbox"], StringComparison.Ordinal);
        Assert.Contains("status in ('pending', 'inflight', 'done', 'dead')", createSql["outbox"], StringComparison.Ordinal);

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
    }

    [Fact(DisplayName = "SYN-06/F42: unversioned version-1 upgrades preserve data and are idempotent")]
    public void SYN06_OldSchema_Upgrade_PreservesData_AndIsIdempotent()
    {
        var dbPath = Path.Combine(_directory, "upgrade.db");
        var keyPath = Path.Combine(_directory, "upgrade.key");
        var branch = Guid.NewGuid();
        using (var db = LocalDatabase.Open(dbPath, keyPath, new FakeKeyProtector()))
        {
            using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
            context.Branches.Add(new Branch(branch, "Keep me", null, null, true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
            context.SaveChanges();
            // Reproduce the actually shipped slice-2 layout: baseline tables, no schema_version.
            Execute(db, "drop table local_cash_payments; drop table schema_version;");
        }

        for (var reopen = 0; reopen < 2; reopen++)
        {
            using var db = LocalDatabase.Open(dbPath, keyPath, new FakeKeyProtector());
            Assert.Equal(2L, Scalar(db, "select version from schema_version where id = 1;"));
            Assert.Equal(1L, Scalar(db, "select count(*) from sqlite_schema where type = 'table' and name = 'local_cash_payments';"));
            using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
            Assert.Equal("Keep me", context.Branches.Single(row => row.Id == branch).Name);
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
        if (Directory.Exists(_directory)) Directory.Delete(_directory, true);
    }

    private sealed class FakeKeyProtector : ILocalKeyProtector
    {
        public byte[] Protect(byte[] plaintext) => plaintext.Select(value => (byte)(value ^ 0xa5)).ToArray();
        public byte[] Unprotect(byte[] protectedBytes) => protectedBytes.Select(value => (byte)(value ^ 0xa5)).ToArray();
    }
}
