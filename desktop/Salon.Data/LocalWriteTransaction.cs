using Microsoft.Data.Sqlite;

namespace Salon.Data;

/// <summary>
/// R5R-4: one local write transaction. The write gate is entered before BEGIN IMMEDIATE
/// and released after the transaction is disposed, so sync can never overlap it. Commit
/// raises the local-write notification only after the database commit succeeds.
/// </summary>
public sealed class LocalWriteTransaction : IDisposable
{
    private readonly LocalDatabase _database;
    private readonly SqliteTransaction _transaction;
    private bool _completed;
    private bool _gateReleased;

    internal LocalWriteTransaction(LocalDatabase database)
    {
        _database = database;
        _database.EnterWriteTransaction();
        try
        {
            _transaction = database.Connection.BeginTransaction(deferred: false);
        }
        catch
        {
            _database.ExitWriteTransaction();
            _gateReleased = true;
            throw;
        }
    }

    public SqliteTransaction Transaction => _transaction;

    public void Commit()
    {
        if (_completed) throw new InvalidOperationException("This local write transaction is already completed.");
        _transaction.Commit();
        _completed = true;
        _database.NotifyBusinessWriteCommitted();
    }

    public void Dispose()
    {
        try
        {
            _transaction.Dispose();
        }
        finally
        {
            if (!_gateReleased)
            {
                _gateReleased = true;
                _database.ExitWriteTransaction();
            }
        }
    }
}