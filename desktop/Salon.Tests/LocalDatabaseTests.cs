using System.Security.Cryptography;
using System.Text;
using Salon.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Salon.Tests;

public sealed class LocalDatabaseTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SalonPosTests", Guid.NewGuid().ToString("N"));
    private string DbPath => Path.Combine(_directory, "salon.db");
    private string KeyPath => Path.Combine(_directory, "salon.key.dpapi");
    private LocalDatabase Open(FakeProtector? protector = null) =>
        LocalDatabase.Open(DbPath, KeyPath, protector ?? new FakeProtector());

    [Fact(DisplayName = "SEC-03: SQLCipher encrypts the local file and EF Core persists data across reopen")]
    public void SEC03_SQLCipher_Encrypts_File_And_EFCore_Persists_Across_Reopen()
    {
        var protector = new FakeProtector();
        using (var db = Open(protector))
        {
            using var context = new ProbeContext(db.CreateContextOptions<ProbeContext>());
            context.Database.ExecuteSqlRaw("create table if not exists startup_probe (id text not null primary key, payload text not null);");
            context.Rows.Add(new ProbeRow { Id = Guid.NewGuid(), Payload = "private customer note" });
            Assert.Equal(1, context.SaveChanges());
        }
        var databaseBytes = File.ReadAllBytes(DbPath);
        Assert.NotEqual("SQLite format 3\0"u8.ToArray(), databaseBytes.Take(16).ToArray());
        foreach (var file in Directory.GetFiles(_directory))
        {
            var bytes = File.ReadAllBytes(file);
            Assert.DoesNotContain(Encoding.UTF8.GetBytes("private customer note"), bytes);
            Assert.DoesNotContain(protector.LastPlaintext!, bytes);
        }

        using (var db = Open(protector))
        {
            using var context = new ProbeContext(db.CreateContextOptions<ProbeContext>());
            Assert.Equal("private customer note", context.Rows.Single().Payload);
        }
    }

    [Fact(DisplayName = "SEC-03: encrypted file cannot be read without the key")]
    public void SEC03_Encrypted_File_Cannot_Be_Read_Without_Key()
    {
        using (var db = Open())
        {
            Execute(db, "CREATE TABLE private_data(value TEXT NOT NULL); INSERT INTO private_data VALUES('secret');");
        }

        using var raw = new SqliteConnection($"Data Source={DbPath};Mode=ReadOnly;Pooling=False");
        raw.Open();
        using var command = raw.CreateCommand();
        command.CommandText = "SELECT count(*) FROM sqlite_schema;";
        var error = Assert.Throws<SqliteException>(() => command.ExecuteScalar());
        Assert.Equal(26, error.SqliteErrorCode);
    }

    [Fact(DisplayName = "SEC-03: Windows DPAPI protects and unprotects the key for the current user")]
    public void SEC03_Windows_DPAPI_Protects_And_Unprotects_For_Current_User()
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Real DPAPI verification requires Windows.");
#pragma warning disable CA1416 // This test deliberately fails on non-Windows rather than skipping DPAPI evidence.
        var protector = new DpapiProtector();
#pragma warning restore CA1416
        var key = RandomNumberGenerator.GetBytes(32);
        var encrypted = protector.Protect(key);
        Assert.NotEqual(key, encrypted);
        Assert.Equal(key, protector.Unprotect(encrypted));
        CryptographicOperations.ZeroMemory(key);
    }

    [Fact(DisplayName = "SEC-03: wrong key fails closed")]
    public void SEC03_Wrong_Key_Fails_Closed()
    {
        using (var db = Open()) { }
        var otherProtector = new FakeProtector();
        var otherKey = RandomNumberGenerator.GetBytes(32);
        File.WriteAllBytes(KeyPath, otherProtector.Protect(otherKey));
        try
        {
            using var reopened = Open(otherProtector);
            Assert.Fail("A wrong key unexpectedly opened the encrypted database.");
        }
        catch (SqliteException error)
        {
            Assert.Equal(26, error.SqliteErrorCode);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(otherKey);
        }
    }

    [Fact(DisplayName = "SEC-03: malformed unprotected key fails before the database is opened")]
    public void SEC03_Malformed_Unprotected_Key_Fails_Before_Database_Open()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllBytes(KeyPath, new FakeProtector().Protect([1, 2, 3]));

        var error = Assert.Throws<InvalidOperationException>(() => Open());
        Assert.Equal("Local database key is missing or malformed.", error.Message);
        Assert.False(File.Exists(DbPath));
    }

    [Fact(DisplayName = "SEC-03: key-protection failure leaves no database or plaintext key file")]
    public void SEC03_Key_Protection_Failure_Leaves_No_Database_Or_Key_File()
    {
        var error = Assert.Throws<CryptographicException>(() =>
            LocalDatabase.Open(DbPath, KeyPath, new ThrowingProtector()));

        Assert.Equal("injected protection failure", error.Message);
        Assert.False(File.Exists(DbPath));
        Assert.False(File.Exists(KeyPath));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact(DisplayName = "SEC-03/F40: existing DB with a missing key fails without creating a replacement key")]
    public void SEC03_ExistingDb_MissingKey_FailsClosed_AndDoesNotGenerateKey()
    {
        using (var db = Open()) { }
        var protectedKeyBackup = File.ReadAllBytes(KeyPath);
        File.Delete(KeyPath);

        var error = Assert.Throws<LocalDatabaseKeyMissingException>(() => Open());
        Assert.Contains("key missing, restore from backup", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(KeyPath));
        Assert.True(File.Exists(DbPath));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));

        // Restoring the ORIGINAL protected key is the recovery path; no new key is involved.
        File.WriteAllBytes(KeyPath, protectedKeyBackup);
        using var recovered = Open();
        Assert.Equal("ok", Scalar(recovered, "PRAGMA quick_check;"));
    }

    [Fact(DisplayName = "SEC-03/F40: first run with no DB may create a protected key")]
    public void SEC03_FirstRun_NoExistingDb_CreatesProtectedKey()
    {
        Assert.False(File.Exists(DbPath));
        Assert.False(File.Exists(KeyPath));

        using (var db = Open()) { }

        Assert.True(File.Exists(DbPath));
        Assert.True(File.Exists(KeyPath));
        Assert.NotEqual(new byte[32], new FakeProtector().Unprotect(File.ReadAllBytes(KeyPath)));
    }

    [Fact(DisplayName = "SEC-03: startup enforces WAL and synchronous=FULL")]
    public void SEC03_Startup_Enforces_WAL_And_Synchronous_FULL()
    {
        using var db = Open();
        Assert.Equal("wal", Scalar(db, "PRAGMA journal_mode;").ToString()!.ToLowerInvariant());
        Assert.Equal(2L, Scalar(db, "PRAGMA synchronous;"));
        Assert.Equal("ok", Scalar(db, "PRAGMA quick_check;"));
        Assert.False(string.IsNullOrWhiteSpace(Scalar(db, "PRAGMA cipher_version;").ToString()));
        Assert.Equal(1L, Scalar(db, "PRAGMA foreign_keys;"));
    }

    [Fact(DisplayName = "SEC-03/F41: PRAGMA foreign_keys=ON rejects an orphan child insert")]
    public void SEC03_ForeignKeys_RejectOrphanChildInsert()
    {
        using var db = Open();
        // bill_payments.bill_id references bills (sql/02 line 672); no bills row exists.
        using var command = db.Connection.CreateCommand();
        command.CommandText = """
            insert into bill_payments (id,bill_id,branch_id,device_id,method,amount,created_at,created_by,synced_at)
            values ('10000000-0000-0000-0000-000000000001','20000000-0000-0000-0000-000000000002',
                    '30000000-0000-0000-0000-000000000003','40000000-0000-0000-0000-000000000004',
                    'cash',100.00,'2026-11-21 10:00:00+00:00',null,'2026-11-21 10:00:00+00:00');
            """;
        var error = Assert.Throws<SqliteException>(() => command.ExecuteNonQuery());
        Assert.Equal(19, error.SqliteErrorCode);
        Assert.Contains("FOREIGN KEY constraint failed", error.Message, StringComparison.Ordinal);
        Assert.Equal(0L, Scalar(db, "select count(*) from bill_payments;"));
    }

    [Fact(DisplayName = "SEC-03: startup quick_check fails closed on index corruption")]
    public void SEC03_Startup_Quick_Check_Fails_Closed_On_Index_Corruption()
    {
        using (var db = Open())
        {
            Execute(db, "CREATE TABLE notes(id INTEGER PRIMARY KEY, value TEXT NOT NULL UNIQUE); INSERT INTO notes VALUES(1, 'one');");
            Execute(db, "PRAGMA writable_schema=ON; DELETE FROM sqlite_schema WHERE type='index'; PRAGMA schema_version=2;");
        }
        var error = Assert.Throws<LocalDatabaseIntegrityException>(() => Open());
        Assert.DoesNotContain("ok", AllQuickCheck(error));
    }

    private static string AllQuickCheck(LocalDatabaseIntegrityException error) => string.Join("\n", error.Results);
    private static object Scalar(LocalDatabase db, string sql)
    {
        using var command = db.Connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar()!;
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

    private sealed class FakeProtector : ILocalKeyProtector
    {
        public byte[]? LastPlaintext { get; private set; }
        public byte[] Protect(byte[] plaintext)
        {
            LastPlaintext = plaintext.ToArray();
            return plaintext.Select(b => (byte)(b ^ 0xa5)).ToArray();
        }
        public byte[] Unprotect(byte[] protectedBytes) => protectedBytes.Select(b => (byte)(b ^ 0xa5)).ToArray();
    }
    private sealed class ThrowingProtector : ILocalKeyProtector
    {
        public byte[] Protect(byte[] plaintext) => throw new CryptographicException("injected protection failure");
        public byte[] Unprotect(byte[] protectedBytes) => throw new InvalidOperationException("Unexpected unprotect call.");
    }
    private sealed record ProbeRow
    {
        public Guid Id { get; init; }
        public required string Payload { get; init; }
    }
    private sealed class ProbeContext(DbContextOptions<ProbeContext> options) : DbContext(options)
    {
        public DbSet<ProbeRow> Rows => Set<ProbeRow>();
        protected override void OnModelCreating(ModelBuilder builder)
        {
            builder.Entity<ProbeRow>(entity =>
            {
                entity.ToTable("startup_probe");
                entity.Property(row => row.Id).HasColumnName("id");
                entity.Property(row => row.Payload).HasColumnName("payload");
            });
        }
    }
}
