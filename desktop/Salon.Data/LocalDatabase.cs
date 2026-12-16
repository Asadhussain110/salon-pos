using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Salon.Data;

public sealed class LocalWriteBusyException() : TimeoutException("Local writer gate is busy.");

public sealed class LocalDatabaseIntegrityException(IReadOnlyList<string> results, Exception? innerException = null)
    : InvalidOperationException("Local database quick_check failed; do not open or write this database.", innerException)
{
    public IReadOnlyList<string> Results { get; } = results;
}

public sealed class LocalDatabaseKeyMissingException()
    : InvalidOperationException("Local database key missing, restore from backup; no new key was created.");

/// <summary>R8-1/SEC-03: the protected key exists and is well-formed, but it does not decrypt this
/// database (wrong backup restored / key file swapped). Never contains key material.</summary>
public sealed class LocalDatabaseKeyMismatchException(Exception? innerException = null)
    : InvalidOperationException(
        "Local database key does not match the database; restore the matching key or a backup. No file was changed.",
        innerException);

/// <summary>An owned, non-pooled SQLCipher connection opened through ordered, versioned local schema upgrades.</summary>
public sealed class LocalDatabase : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly object _writeGateSync = new();
    private readonly SemaphoreSlim _syncGate = new(1, 1);
    private readonly AsyncLocal<bool> _syncContext = new();
    private readonly object _syncInterruptSync = new();
    private CancellationTokenSource _syncInterrupt = new();
    private SqliteTransaction? _pullTransaction;
    private int _writeTransactions;
    private int _writerThreadId;
    private TaskCompletionSource _writeTransactionsClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public SqliteConnection Connection => _connection;

    /// <summary>R5R-4: one gated write transaction (business row + outbox + gate).</summary>
    public LocalWriteTransaction BeginWriteTransaction() => new(this);

    /// <summary>R5R-4: true while any business write (LocalWriteSession/bill counter) is open.</summary>
    public bool IsWriteTransactionOpen
    {
        get { lock (_writeGateSync) return _writeTransactions > 0; }
    }

    /// <summary>R5R-4: token cancelled when a writer needs the database, so sync yields promptly.</summary>
    public CancellationToken SyncCancellationToken
    {
        get { lock (_syncInterruptSync) return _syncInterrupt.Token; }
    }

    /// <summary>R5R-4: raised after a business write commits. Handlers must not throw.</summary>
    public event Action? BusinessWriteCommitted;

    public Task WaitForWriteTransactionCloseAsync(CancellationToken cancellationToken = default)
    {
        lock (_writeGateSync)
        {
            if (_writeTransactions == 0) return Task.CompletedTask;
            return _writeTransactionsClosed.Task.WaitAsync(cancellationToken);
        }
    }

    /// <summary>R5R-4: sync takes the gate; a writer interrupts and excludes it.</summary>
    public async Task EnterSyncAsync(CancellationToken cancellationToken)
    {
        await _syncGate.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public void ExitSync()
    {
        // The interrupting writer may already have timed out. Allow the next sync to run.
        ResetInterrupt();
        _syncGate.Release();
    }

    /// <summary>Protect preflight reads on the shared connection before number allocation.</summary>
    public T ReadForWrite<T>(Func<T> read)
    {
        EnterWriteTransaction();
        try { return read(); }
        finally { ExitWriteTransaction(); }
    }

    internal void EnterWriteTransaction()
    {
        if (_syncContext.Value)
            throw new InvalidOperationException("A local write cannot be started from inside a sync operation.");
        if (_syncGate.CurrentCount == 0 && Volatile.Read(ref _writerThreadId) == Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Nested local write transactions are not supported.");
        // A writer has priority: cancel the in-flight sync action, then take the write lock.
        lock (_syncInterruptSync)
        {
            _ = _syncInterrupt.CancelAsync(); // Never run sync callbacks on the checkout thread.
        }
        if (!_syncGate.Wait(TimeSpan.FromSeconds(1))) throw new LocalWriteBusyException();
        Volatile.Write(ref _writerThreadId, Environment.CurrentManagedThreadId);
        lock (_writeGateSync)
        {
            if (_writeTransactions++ == 0)
                _writeTransactionsClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        ResetInterrupt();
    }

    private void ResetInterrupt()
    {
        lock (_syncInterruptSync)
        {
            if (!_syncInterrupt.IsCancellationRequested) return;
            _syncInterrupt.Dispose();
            _syncInterrupt = new CancellationTokenSource();
        }
    }

    internal void ExitWriteTransaction()
    {
        lock (_writeGateSync)
        {
            if (_writeTransactions > 0 && --_writeTransactions == 0) _writeTransactionsClosed.TrySetResult();
        }
        Volatile.Write(ref _writerThreadId, 0);
        _syncGate.Release();
    }

    public void SetSyncContext(bool active) => _syncContext.Value = active;

    internal void NotifyBusinessWriteCommitted()
    {
        try { BusinessWriteCommitted?.Invoke(); }
        catch { /* A sync trigger must never fail or undo a committed business write. */ }
    }

    private LocalDatabase(SqliteConnection connection) => _connection = connection;

    public static LocalDatabase Open(string databasePath, string protectedKeyPath, ILocalKeyProtector protector)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(protectedKeyPath);
        ArgumentNullException.ThrowIfNull(protector);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(protectedKeyPath))!);
        var key = LoadOrCreateKey(protectedKeyPath, protector, File.Exists(databasePath));
        try
        {
            var csb = new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                Cache = SqliteCacheMode.Private,
                Pooling = false,
            };
            var connection = new SqliteConnection(csb.ToString());
            try
            {
                connection.Open();
                using var keyCommand = connection.CreateCommand();
                // Hex is generated in-process, cannot inject SQL, and avoids plaintext in the connection string.
                keyCommand.CommandText = $"PRAGMA key = \"x'{Convert.ToHexString(key)}'\";";
                keyCommand.ExecuteNonQuery();
                // ADR-005: the FIRST keyed read tells a wrong key (or a decrypt-breakable header)
                // apart from later corruption - it fails with SQLite 26 before quick_check ever
                // runs, so translate it to the dedicated typed recovery error here.
                try
                {
                    Scalar<string>(connection, "SELECT count(*) FROM sqlite_schema;");
                }
                catch (SqliteException error) when (error.SqliteErrorCode == 26)
                {
                    throw new LocalDatabaseKeyMismatchException(error);
                }
                var cipher = Scalar<string>(connection, "PRAGMA cipher_version;");
                if (string.IsNullOrWhiteSpace(cipher)) throw new InvalidOperationException("SQLCipher is not active.");
                var checks = QuickCheck(connection);
                if (checks.Count == 0 || checks.Any(result => !string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase)))
                    throw new LocalDatabaseIntegrityException(checks);
                if (!string.Equals(Scalar<string>(connection, "PRAGMA journal_mode = WAL;"), "wal", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("SQLite could not enable WAL.");
                Execute(connection, "PRAGMA synchronous = FULL;");
                if (Scalar<long>(connection, "PRAGMA synchronous;") != 2)
                    throw new InvalidOperationException("SQLite could not enable synchronous=FULL.");
                Execute(connection, "PRAGMA foreign_keys = ON;");
                if (Scalar<long>(connection, "PRAGMA foreign_keys;") != 1)
                    throw new InvalidOperationException("SQLite could not enable foreign keys.");
                Execute(connection, "PRAGMA busy_timeout = 5000;");
                LocalSchema.Upgrade(connection);
                // The upgrade toggles foreign_keys off for its table rebuild; enforcement must be
                // verified again AFTER it, or a future step could leave the database unprotected.
                if (Scalar<long>(connection, "PRAGMA foreign_keys;") != 1)
                    throw new InvalidOperationException("SQLite foreign key enforcement was lost during the local schema upgrade.");
                ResetInflightOutbox(connection);
                return new LocalDatabase(connection);
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public DbContextOptions<TContext> CreateContextOptions<TContext>() where TContext : DbContext =>
        new DbContextOptionsBuilder<TContext>().UseSqlite(_connection).Options;

    /// <summary>
    /// ADR-004: one-page pull transaction. BEGIN IMMEDIATE plus PRAGMA defer_foreign_keys = ON, so
    /// child rows may precede parents inside one fetched page; an unresolved orphan fails Commit
    /// and rolls that page/cursor back. HTTP fetches occur before this transaction is opened.
    /// Mirrors opened during the short page apply are enlisted automatically (CreateMirrorContext).
    /// </summary>
    public LocalPullTransaction BeginPullTransaction()
    {
        var transaction = _connection.BeginTransaction(deferred: false);
        try
        {
            using (var command = _connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = "PRAGMA defer_foreign_keys = ON;";
                command.ExecuteNonQuery();
            }
            var pull = new LocalPullTransaction(this, transaction);
            _pullTransaction = transaction;
            return pull;
        }
        catch
        {
            transaction.Dispose();
            throw;
        }
    }

    internal void EndPullTransaction(LocalPullTransaction pull)
    {
        if (_pullTransaction == pull.Transaction)
            _pullTransaction = null;
    }

    /// <summary>Mirror context that enlists in the active pull transaction, if any, so read-only
    /// mirror queries observe mid-pull state on the same connection (ADR-004).</summary>
    internal SalonDbContext CreateMirrorContext()
    {
        var context = new SalonDbContext(CreateContextOptions<SalonDbContext>());
        if (_pullTransaction is not null) context.Database.UseTransaction(_pullTransaction);
        return context;
    }

    internal static byte[] LoadOrCreateKey(string path, ILocalKeyProtector protector, bool databaseExists)
    {
        if (File.Exists(path)) return ValidateKey(protector.Unprotect(File.ReadAllBytes(path)));
        if (databaseExists) throw new LocalDatabaseKeyMissingException();
        var random = RandomNumberGenerator.GetBytes(32);
        string? temp = null;
        try
        {
            var protectedKey = protector.Protect(random);
            temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(protectedKey);
                stream.Flush(true);
            }
            try
            {
                File.Move(temp, path);
                temp = null;
                return random;
            }
            catch (IOException) when (File.Exists(path))
            {
                // F36: another process won the atomic create. Never overwrite its key; use it.
                var winner = ValidateKey(protector.Unprotect(File.ReadAllBytes(path)));
                CryptographicOperations.ZeroMemory(random);
                File.Delete(temp!);
                temp = null;
                return winner;
            }
        }
        catch
        {
            CryptographicOperations.ZeroMemory(random);
            if (temp is not null) File.Delete(temp);
            throw;
        }
    }

    private static byte[] ValidateKey(byte[] key)
    {
        if (key.Length == 32) return key;
        CryptographicOperations.ZeroMemory(key);
        throw new InvalidOperationException("Local database key is missing or malformed.");
    }

    private static void ResetInflightOutbox(SqliteConnection connection)
    {
        if (!TableExists(connection, "outbox")) return;
        // Recovery preserves attempts and next_attempt_at: a crash/reopen must not reset a bounded
        // dependency budget or shorten backoff. Only inflight status and stale error text are reset.
        Execute(connection,
            "update outbox set status = 'pending', error_class = null, error_message = null where status = 'inflight';");
    }

    private static bool TableExists(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "select count(*) from sqlite_schema where type = 'table' and name = $name;";
        command.Parameters.AddWithValue("$name", table);
        return Convert.ToInt64(command.ExecuteScalar()) > 0;
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static IReadOnlyList<string> QuickCheck(SqliteConnection connection)
    {
        var checks = new List<string>();
        try
        {
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA quick_check;";
            using var reader = command.ExecuteReader();
            while (reader.Read()) checks.Add(reader.GetString(0));
            return checks;
        }
        catch (SqliteException exception)
        {
            throw new LocalDatabaseIntegrityException(
                [$"SQLite error {exception.SqliteErrorCode}: integrity check could not complete."], exception);
        }
    }

    private static T Scalar<T>(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (T?)Convert.ChangeType(command.ExecuteScalar(), typeof(T))
            ?? throw new InvalidOperationException($"SQLite PRAGMA/query returned no value: {sql}");
    }

    public void Dispose()
    {
        _connection.Dispose();
        _syncGate.Dispose();
        lock (_syncInterruptSync) _syncInterrupt.Dispose();
    }
}
