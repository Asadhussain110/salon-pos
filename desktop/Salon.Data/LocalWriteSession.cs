using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Salon.Data;

/// <summary>
/// SYN-01/D4 single-transaction write path. The business row and its outbox row are staged on one
/// context bound to one BEGIN IMMEDIATE transaction, then committed with a single SaveChanges.
/// </summary>
public sealed class LocalWriteSession : IDisposable
{
    private readonly SqliteTransaction _transaction;
    private readonly SalonDbContext _context;
    private readonly LocalDatabase _database;
    private readonly Guid _actorStaffId;
    private bool _completed;

    private LocalWriteSession(SqliteTransaction transaction, SalonDbContext context,
        LocalDatabase database, Guid actorStaffId)
    {
        _transaction = transaction;
        _context = context;
        _database = database;
        _actorStaffId = actorStaffId;
    }

    internal Action<string>? Fault { get; set; }

    public SalonDbContext Context => _context;

    public static LocalWriteSession Begin(LocalDatabase database, Guid actorStaffId)
    {
        ArgumentNullException.ThrowIfNull(database);
        if (actorStaffId == Guid.Empty)
            throw new ArgumentException("An actor staff id is required for the outbox.", nameof(actorStaffId));

        database.EnterWriteTransaction();
        SqliteTransaction transaction;
        try
        {
            transaction = database.Connection.BeginTransaction(deferred: false);
        }
        catch
        {
            database.ExitWriteTransaction();
            throw;
        }
        SalonDbContext? context = null;
        try
        {
            context = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
            context.Database.UseTransaction(transaction);
            return new LocalWriteSession(transaction, context, database, actorStaffId);
        }
        catch
        {
            database.ExitWriteTransaction();
            context?.Dispose();
            transaction.Dispose();
            throw;
        }
    }

    public OutboxMessage Add<TEntity>(TEntity entity, string table, string op, Guid recordId, Guid? dependsOn = null)
        where TEntity : class
    {
        if (_completed) throw new InvalidOperationException("This local write session is already completed.");
        ArgumentNullException.ThrowIfNull(entity);

        var message = OutboxMessage.Create(table, op, recordId, OutboxPayload.Serialize(entity), _actorStaffId, dependsOn);
        if (op == "update") _context.Update(entity);
        else _context.Add(entity);
        Fault?.Invoke("business-added");
        _context.Outbox.Add(message);
        return message;
    }

    public OutboxMessage Enqueue(string table, string op, Guid recordId, object payload, Guid? dependsOn = null)
    {
        if (_completed) throw new InvalidOperationException("This local write session is already completed.");
        ArgumentNullException.ThrowIfNull(payload);

        var message = OutboxMessage.Create(table, op, recordId, OutboxPayload.Serialize(payload), _actorStaffId, dependsOn);
        _context.Outbox.Add(message);
        return message;
    }

    public void Commit()
    {
        if (_completed) throw new InvalidOperationException("This local write session is already completed.");
        _context.SaveChanges();
        _transaction.Commit();
        _completed = true;
        _database.NotifyBusinessWriteCommitted();
    }

    public void Dispose()
    {
        try
        {
            if (!_completed)
            {
                try
                {
                    _transaction.Rollback();
                }
                catch (InvalidOperationException)
                {
                    _completed = true;
                }
                catch (SqliteException)
                {
                    _completed = true;
                }
            }
        }
        finally
        {
            _completed = true;
            _context.Dispose();
            _transaction.Dispose();
            _database.ExitWriteTransaction();
        }
    }
}
