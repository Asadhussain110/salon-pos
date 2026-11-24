using Microsoft.Data.Sqlite;

namespace Salon.Data;

/// <summary>
/// ADR-004 / D4 / SYN-06 pull contract for slice 3: one BEGIN IMMEDIATE transaction with
/// PRAGMA defer_foreign_keys = ON, so per-table pull cursors may apply child rows before their
/// parents. An unresolved orphan makes <see cref="Commit"/> fail and rolls back the current page
/// and its cursor; earlier committed pages persist. Nothing outside a pull transaction may create
/// orphans because enforcement is immediate there.
/// </summary>
public sealed class LocalPullTransaction : IDisposable
{
    private readonly LocalDatabase _database;
    private readonly SqliteTransaction _transaction;
    private bool _completed;

    internal LocalPullTransaction(LocalDatabase database, SqliteTransaction transaction)
    {
        _database = database;
        _transaction = transaction;
    }

    public SqliteTransaction Transaction => _transaction;

    public void Commit()
    {
        if (_completed) throw new InvalidOperationException("This pull transaction is already completed.");
        try
        {
            _transaction.Commit();
        }
        catch
        {
            // A deferred-FK violation leaves the transaction open: roll it back before rethrowing.
            try { _transaction.Rollback(); }
            catch (SqliteException) { }
            _database.EndPullTransaction(this);
            _completed = true;
            throw;
        }
        _database.EndPullTransaction(this);
        _completed = true;
    }

    public void Dispose()
    {
        if (!_completed)
        {
            try { _transaction.Rollback(); }
            catch (InvalidOperationException) { }
            catch (SqliteException) { }
            _database.EndPullTransaction(this);
            _completed = true;
        }
        _transaction.Dispose();
    }
}
