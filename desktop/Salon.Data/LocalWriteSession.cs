using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Salon.Data;

/// <summary>
/// SYN-01/D4 single-transaction write path. The business row and its outbox row are staged on one
/// context bound to one BEGIN IMMEDIATE transaction, then committed with a single SaveChanges.
/// </summary>
public sealed class LocalWriteSession : IDisposable
{
    private readonly LocalWriteTransaction _transaction;
    private readonly SalonDbContext _context;
    private readonly Guid _actorStaffId;
    private bool _completed;

    private LocalWriteSession(LocalWriteTransaction transaction, SalonDbContext context, Guid actorStaffId)
    {
        _transaction = transaction;
        _context = context;
        _actorStaffId = actorStaffId;
    }

    internal Action<string>? Fault { get; set; }

    public SalonDbContext Context => _context;

    public static LocalWriteSession Begin(LocalDatabase database, Guid actorStaffId)
    {
        ArgumentNullException.ThrowIfNull(database);
        if (actorStaffId == Guid.Empty)
            throw new ArgumentException("An actor staff id is required for the outbox.", nameof(actorStaffId));

        var transaction = database.BeginWriteTransaction();
        SalonDbContext? context = null;
        try
        {
            context = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
            context.Database.UseTransaction(transaction.Transaction);
            return new LocalWriteSession(transaction, context, actorStaffId);
        }
        catch
        {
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

    // D4 keeps general ledger data off the PC. Only the owner category insert is pushed.
    public void AddExpenseCategory(DeviceIdentity pc, string code, string name, DateTimeOffset at)
    {
        if (_completed) throw new InvalidOperationException("This local write session is already completed.");
        if (!_context.StaffFor(pc.BranchId).Any(s => s.Id == _actorStaffId && s.Role == "owner"))
            throw new InvalidOperationException("Owner required.");
        var id = UuidV7.NewGuid();
        using var command = _transaction.Transaction.Connection!.CreateCommand();
        command.Transaction = _transaction.Transaction;
        command.CommandText = """
            insert into local_expense_categories(id,code,name,actor_staff_id,device_id,branch_id)
            values ($id,$code,$name,$actor,$device,$branch)
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$code", code);
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$actor", _actorStaffId);
        command.Parameters.AddWithValue("$device", pc.DeviceId);
        command.Parameters.AddWithValue("$branch", pc.BranchId);
        command.ExecuteNonQuery();
        var payload = OutboxPayload.Serialize(new { Id = id, Code = code, Name = name, Type = "expense",
            IsSystem = false, CreatedAt = at });
        _context.Outbox.Add(new(0, UuidV7.NewGuid(), "ledger_accounts", "insert", id, payload,
            _actorStaffId, null, "pending", 0, null, null, null, at));
    }

    // Suppliers are pushed but outside D4 pull. Keep the editable copy with the outbox transaction.
    public void SaveSupplier(Guid id, string name, string? phone, string? address, string? notes,
        bool active, bool create, Guid? dependency)
    {
        if (_completed) throw new InvalidOperationException("Write session already completed.");
        using var command = _transaction.Transaction.Connection!.CreateCommand();
        command.Transaction = _transaction.Transaction;
        command.CommandText = create
            ? "insert into local_suppliers(id,name,phone,address,notes,is_active) values ($id,$name,$phone,$address,$notes,$active)"
            : "update local_suppliers set name=$name,phone=$phone,address=$address,notes=$notes,is_active=$active where id=$id";
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$name", name);
        command.Parameters.AddWithValue("$phone", (object?)phone ?? DBNull.Value);
        command.Parameters.AddWithValue("$address", (object?)address ?? DBNull.Value);
        command.Parameters.AddWithValue("$notes", (object?)notes ?? DBNull.Value);
        command.Parameters.AddWithValue("$active", active);
        if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("Unknown supplier.");
        Enqueue(OutboxTables.Suppliers, create ? "insert" : "update", id,
            new { Id = id, Name = name, Phone = phone, Address = address, Notes = notes, IsActive = active }, dependency);
    }

    public void Commit()
    {
        if (_completed) throw new InvalidOperationException("This local write session is already completed.");
        _context.SaveChanges();
        _transaction.Commit();
        _completed = true;
    }

    public void Dispose()
    {
        try
        {
            if (!_completed)
            {
                try
                {
                    _transaction.Transaction.Rollback();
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
        }
    }
}
