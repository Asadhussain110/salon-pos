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

        // The local-only set is exactly these three tables; nothing else may be excluded from /sql/02 parity.
        Assert.Equal(new[] { "bill_counter", "local_device", "outbox" },
            OutboxTables.LocalOnly.OrderBy(name => name, StringComparer.Ordinal));

        foreach (var name in OutboxTables.LocalOnly)
            Assert.DoesNotContain(name, OutboxTables.Replicated);

        // SQLite materialises EF Core's HasCheckConstraint calls into the stored CREATE TABLE sql.
        var createSql = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var cmd = db.Connection.CreateCommand())
        {
            cmd.CommandText = "select name, sql from sqlite_master where type = 'table' and name in ('local_device', 'bill_counter', 'outbox');";
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) createSql[reader.GetString(0)] = reader.GetString(1);
        }
        Assert.Equal(3, createSql.Count);
        Assert.Contains("id = 1", createSql["local_device"], StringComparison.Ordinal);
        Assert.Contains("*[^A-Z0-9]*", createSql["local_device"], StringComparison.Ordinal);
        Assert.Contains("last_number >= 1", createSql["bill_counter"], StringComparison.Ordinal);
        Assert.Contains("op in ('insert', 'update')", createSql["outbox"], StringComparison.Ordinal);
        Assert.Contains("status in ('pending', 'inflight', 'done', 'dead')", createSql["outbox"], StringComparison.Ordinal);

        // Enforcement proof, not just DDL text: an out-of-range counter row must be rejected.
        using var write = db.Connection.CreateCommand();
        write.CommandText = "insert into bill_counter (prefix, last_number, updated_at) values ('D1', 0, '2026-01-01');";
        var ex = Assert.ThrowsAny<Exception>(() => write.ExecuteNonQuery());
        Assert.Contains("ck_bill_counter_last_number", ex.Message, StringComparison.Ordinal);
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
