using System.Globalization;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Salon.Data;

namespace Salon.Services.Auth;

public enum PinUnlockStatus { Unlocked, Invalid, Locked }
public enum ElevatedAction { Void, ManualDrawerOpen, OpeningCountAdjustment }
public enum SensitiveStaffOperation { AddFingerprint, PinReset }
public sealed record StaffActor(Guid StaffId, string FullName, string Role);
public sealed record ElevatedActor(Guid StaffId, string FullName, string Role, ElevatedAction Action);
public sealed record PinUnlockResult(PinUnlockStatus Status, StaffActor? Actor, DateTimeOffset? LockedUntil)
{
    public override string ToString() => $"PinUnlockResult {{ Status = {Status}, LockedUntil = {LockedUntil} }}";
}
public sealed class PinElevationException() : InvalidOperationException(
    "Manager or owner authorisation failed. Check the credential and try again.");

/// <summary>D3/SEC-04: offline bcrypt verification and local-only, durable throttling.</summary>
public sealed class OfflinePinService(LocalDatabase database, TimeProvider clock)
{
    public StaffActor? GetActiveActor(Guid staffId)
    {
        if (staffId == Guid.Empty) return null;
        using var context = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
        return context.Staff.AsNoTracking().Where(row => row.Id == staffId && row.IsActive)
            .Select(row => new StaffActor(row.Id, row.FullName, row.Role)).SingleOrDefault();
    }

    public PinUnlockResult Unlock(Guid staffId, string pin)
    {
        if (staffId == Guid.Empty) return Invalid();
        using var transaction = database.BeginWriteTransaction();
        using var context = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
        context.Database.UseTransaction(transaction.Transaction);
        var credential = (from staff in context.Staff.AsNoTracking()
                          join secret in context.StaffPrivate.AsNoTracking() on staff.Id equals secret.StaffId
                          where staff.Id == staffId && staff.IsActive && secret.PinHash != null
                          select new { Actor = new StaffActor(staff.Id, staff.FullName, staff.Role), secret.PinHash })
            .SingleOrDefault();
        if (credential is null) return Invalid();

        var now = clock.GetUtcNow();
        var (failures, lockedUntil) = ReadState(transaction.Transaction, staffId);
        if (lockedUntil > now) return new PinUnlockResult(PinUnlockStatus.Locked, null, lockedUntil);
        if (lockedUntil is not null) failures = 0; // exactly at expiry a fresh attempt is allowed

        bool matches;
        try
        {
            matches = pin is { Length: >= 4 and <= 8 } && pin.All(char.IsAsciiDigit) &&
                      BCrypt.Net.BCrypt.Verify(pin, credential.PinHash);
        }
        catch (Exception error) when (error is ArgumentException or FormatException or BCrypt.Net.SaltParseException)
        {
            throw new InvalidOperationException("The cached staff credential is unavailable.", null);
        }
        if (matches)
        {
            using var reset = Command(transaction.Transaction, """
                insert into pin_unlock_states (staff_id,failed_count,locked_until) values ($id,0,null)
                on conflict(staff_id) do update set failed_count=0,locked_until=null;
                """, staffId);
            reset.ExecuteNonQuery(); transaction.Commit();
            return new PinUnlockResult(PinUnlockStatus.Unlocked, credential.Actor, null);
        }

        failures++;
        lockedUntil = failures >= 5 ? now.AddMinutes(5) : null;
        using (var save = Command(transaction.Transaction, """
            insert into pin_unlock_states (staff_id,failed_count,locked_until) values ($id,$count,$until)
            on conflict(staff_id) do update set failed_count=$count,locked_until=$until;
            """, staffId))
        {
            save.Parameters.AddWithValue("$count", failures);
            save.Parameters.AddWithValue("$until", lockedUntil is null ? DBNull.Value : lockedUntil.Value.ToString("O", CultureInfo.InvariantCulture));
            save.ExecuteNonQuery();
        }
        transaction.Commit();
        return new PinUnlockResult(lockedUntil is null ? PinUnlockStatus.Invalid : PinUnlockStatus.Locked, null, lockedUntil);
    }

    private (int Failures, DateTimeOffset? LockedUntil) ReadState(SqliteTransaction transaction, Guid staffId)
    {
        using var command = Command(transaction,
            "select failed_count,locked_until from pin_unlock_states where staff_id=$id;", staffId);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return (0, null);
        DateTimeOffset? until = reader.IsDBNull(1) ? null : DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        return (reader.GetInt32(0), until);
    }

    private SqliteCommand Command(SqliteTransaction transaction, string sql, Guid staffId)
    {
        var command = database.Connection.CreateCommand();
        command.Transaction = transaction; command.CommandText = sql;
        command.Parameters.AddWithValue("$id", staffId.ToString().ToUpperInvariant());
        return command;
    }

    private static PinUnlockResult Invalid() => new(PinUnlockStatus.Invalid, null, null);
}

/// <summary>D9: PIN elevation exists only inside one callback; sensitive operations use password sign-in.</summary>
public sealed class PinElevationService(OfflinePinService pins, SalonAuthSessionProvider passwordSessions)
{
    public async Task<T> RunElevatedAsync<T>(Guid sessionStaffId, ElevatedAction action, Guid managerStaffId,
        string pin, Func<ElevatedActor, Task<T>> perform)
    {
        ArgumentNullException.ThrowIfNull(perform);
        if (!Enum.IsDefined(action) || pins.GetActiveActor(sessionStaffId)?.Role != "helper") throw new PinElevationException();
        var unlocked = pins.Unlock(managerStaffId, pin);
        if (unlocked.Status != PinUnlockStatus.Unlocked || unlocked.Actor!.Role is not ("manager" or "owner"))
            throw new PinElevationException();
        var actor = unlocked.Actor;
        return await perform(new ElevatedActor(actor.StaffId, actor.FullName, actor.Role, action));
    }

    public Task ReauthenticateAsync(Guid actorStaffId, SensitiveStaffOperation operation, string email,
        string password, CancellationToken cancellationToken, string attendanceMode = "pin",
        bool fingerprintEnabled = false)
    {
        if (!Enum.IsDefined(operation) || pins.GetActiveActor(actorStaffId)?.Role is not ("manager" or "owner"))
            throw new PinElevationException();
        if (operation == SensitiveStaffOperation.AddFingerprint &&
            !AttendanceAccess.Evaluate(attendanceMode, fingerprintEnabled).AddFingerprintVisible)
            throw new PinElevationException();
        return passwordSessions.SignInAsync(actorStaffId, email, password, cancellationToken);
    }
}
