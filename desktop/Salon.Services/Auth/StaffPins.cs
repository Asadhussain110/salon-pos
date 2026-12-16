using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Salon.Data;
namespace Salon.Services.Auth;
public sealed record StaffPinDecision(bool Allowed, string Reason)
{
    public override string ToString() => $"StaffPinDecision {{ Allowed = {Allowed}, Reason = {Reason} }}";
}
/// <summary>STF-05 pure authorization: owner any staff, manager helpers only, helper none.</summary>
public static class StaffPinPolicy
{
    public static bool IsPin(string? pin) =>
        pin is { Length: >= 4 and <= 8 } && pin.All(char.IsAsciiDigit);
    public static StaffPinDecision Evaluate(Guid actorId, string? actorRole, bool actorActive,
        Guid targetId, string? targetRole, string? pin, bool targetActive = true)
    {
        if (actorId == Guid.Empty || actorRole is null)
            return Deny("The acting staff member is not available.");
        if (!actorActive)
            return Deny("The acting staff member is inactive.");
        if (actorRole is not ("owner" or "manager"))
            return Deny("Only a manager or owner can set staff PINs.");
        if (targetId == Guid.Empty || targetRole is null)
            return Deny("The target staff member is not available.");
        if (!targetActive)
            return Deny("The target staff member is inactive.");
        if (!IsPin(pin))
            return Deny("PIN must be 4 to 8 digits.");
        if (actorRole == "manager" && targetRole != "helper")
            return Deny("Managers can only set helper PINs.");
        return new StaffPinDecision(true, "PIN change authorised.");
    }
    private static StaffPinDecision Deny(string reason) => new(false, reason);
}
public sealed record StaffPinChange(Guid ActorStaffId, Guid TargetStaffId, string Operation, DateTimeOffset ChangedAt)
{
    public override string ToString() =>
        $"StaffPinChange {{ ActorStaffId = {ActorStaffId}, TargetStaffId = {TargetStaffId}, Operation = {Operation}, ChangedAt = {ChangedAt:O} }}";
}
public sealed class StaffPinAuthorizationException(string message) : InvalidOperationException(message);
/// <summary>STF-05/SEC-07/SEC-04: local bcrypt cache and attributable local audit. Server propagation is 5.4c.</summary>
public sealed class StaffPinAdminService(LocalDatabase database, TimeProvider clock)
{
    public StaffPinChange SetPin(Guid actorStaffId, Guid targetStaffId, string pin)
    {
        using var transaction = database.BeginWriteTransaction();
        using var context = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
        context.Database.UseTransaction(transaction.Transaction);
        var actor = context.Staff.AsNoTracking().SingleOrDefault(row => row.Id == actorStaffId);
        var target = (from staff in context.Staff.AsNoTracking()
                      join secret in context.StaffPrivate.AsNoTracking() on staff.Id equals secret.StaffId
                      where staff.Id == targetStaffId
                      select new { staff.Role, Staff = staff, secret.PinHash }).SingleOrDefault();
        var decision = StaffPinPolicy.Evaluate(actorStaffId, actor?.Role,
            actor is not null && StaffAccess.IsWorking(actor), targetStaffId, target?.Role, pin,
            target is not null && StaffAccess.IsWorking(target.Staff));
        if (!decision.Allowed)
            throw new StaffPinAuthorizationException(decision.Reason);
        var operation = target!.PinHash is null ? "set" : "reset";
        var hash = BCrypt.Net.BCrypt.HashPassword(pin, 6);
        var now = clock.GetUtcNow();
        var nowText = now.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
        var actorText = actorStaffId.ToString().ToUpperInvariant();
        var targetText = targetStaffId.ToString().ToUpperInvariant();
        using (var update = Command(transaction.Transaction, """
            update staff_private set pin_hash=$hash, pin_failed_count=0, pin_locked_until=null, updated_at=$now
            where staff_id=$target;
            """))
        {
            update.Parameters.AddWithValue("$hash", hash);
            update.Parameters.AddWithValue("$now", nowText);
            update.Parameters.AddWithValue("$target", targetText);
            if (update.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("The target staff credential is unavailable.");
        }
        using (var reset = Command(transaction.Transaction, """
            insert into pin_unlock_states (staff_id,failed_count,locked_until) values ($target,0,null)
            on conflict(staff_id) do update set failed_count=0,locked_until=null;
            """))
        {
            reset.Parameters.AddWithValue("$target", targetText);
            reset.ExecuteNonQuery();
        }
        using (var audit = Command(transaction.Transaction, """
            insert into staff_pin_audit (id,actor_staff_id,target_staff_id,operation,created_at)
            values ($id,$actor,$target,$operation,$now);
            """))
        {
            audit.Parameters.AddWithValue("$id", UuidV7.NewGuid().ToString().ToUpperInvariant());
            audit.Parameters.AddWithValue("$actor", actorText);
            audit.Parameters.AddWithValue("$target", targetText);
            audit.Parameters.AddWithValue("$operation", operation);
            audit.Parameters.AddWithValue("$now", nowText);
            audit.ExecuteNonQuery();
        }
        var rpc = OutboxMessage.Create(StaffPinRpc.Table, "rpc", targetStaffId,
            StaffPinRpc.Envelope(targetStaffId, pin), actorStaffId, createdAt: now);
        using (var queued = Command(transaction.Transaction, """
            insert into outbox (id,"table",op,record_id,payload,actor_staff_id,depends_on,status,attempts,next_attempt_at,error_class,error_message,created_at)
            values ($id,$table,$op,$record,$payload,$actor,null,$status,$attempts,null,null,null,$now);
            """))
        {
            queued.Parameters.AddWithValue("$id", rpc.Id.ToString().ToUpperInvariant());
            queued.Parameters.AddWithValue("$table", rpc.Table);
            queued.Parameters.AddWithValue("$op", rpc.Op);
            queued.Parameters.AddWithValue("$record", targetText);
            queued.Parameters.AddWithValue("$payload", rpc.Payload);
            queued.Parameters.AddWithValue("$actor", actorText);
            queued.Parameters.AddWithValue("$status", rpc.Status);
            queued.Parameters.AddWithValue("$attempts", rpc.Attempts);
            queued.Parameters.AddWithValue("$now", nowText);
            queued.ExecuteNonQuery();
        }
        transaction.Commit();
        return new StaffPinChange(actorStaffId, targetStaffId, operation, now);
    }
    private SqliteCommand Command(SqliteTransaction transaction, string sql)
    {
        var command = database.Connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }
}
