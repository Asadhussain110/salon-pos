using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Salon.Data;

public sealed class DeviceIdentityException(string message) : InvalidOperationException(message);

public sealed record DeviceIdentity(Guid DeviceId, Guid BranchId, string BillPrefix);

/// <summary>Local-only singleton. The replicated devices row remains the source of truth.</summary>
[Table("local_device")]
[PrimaryKey(nameof(Id))]
public sealed record LocalDevice(short Id, Guid DeviceId, Guid BranchId, string BillPrefix, DateTimeOffset UpdatedAt);

/// <summary>BIL-11/SYN-08: fail-closed local identity for the PC that owns this database.</summary>
public static class DeviceIdentityStore
{
    public const short SingletonId = 1;

    public static DeviceIdentity Activate(LocalDatabase database, Guid deviceId)
    {
        ArgumentNullException.ThrowIfNull(database);
        if (deviceId == Guid.Empty) throw new DeviceIdentityException("A device id is required.");

        using var context = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
        var device = context.Devices.AsNoTracking().SingleOrDefault(row => row.Id == deviceId)
            ?? throw new DeviceIdentityException("This PC's device row is missing; connect and finish activation first.");
        Validate(device);
        var identity = new DeviceIdentity(device.Id, device.BranchId, device.BillPrefix);

        using var transaction = database.BeginWriteTransaction();
        using (var write = database.Connection.CreateCommand())
        {
            write.Transaction = transaction.Transaction;
            write.CommandText = """
                insert into local_device (id, device_id, branch_id, bill_prefix, updated_at)
                values (1, $device, $branch, $prefix, $updated)
                on conflict(id) do update set device_id = excluded.device_id, branch_id = excluded.branch_id,
                  bill_prefix = excluded.bill_prefix, updated_at = excluded.updated_at;
                """;
            write.Parameters.AddWithValue("$device", identity.DeviceId);
            write.Parameters.AddWithValue("$branch", identity.BranchId);
            write.Parameters.AddWithValue("$prefix", identity.BillPrefix);
            write.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow);
            write.ExecuteNonQuery();
        }
        transaction.Commit();
        return identity;
    }

    public static DeviceIdentity GetRequired(LocalDatabase database)
    {
        ArgumentNullException.ThrowIfNull(database);
        using var context = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
        return GetRequired(context);
    }

    public static DeviceIdentity GetRequired(SalonDbContext context)
    {
        var local = context.LocalDevices.AsNoTracking().SingleOrDefault(row => row.Id == SingletonId)
            ?? throw new DeviceIdentityException("This PC is not activated; no local device identity is stored.");
        var device = context.Devices.AsNoTracking().SingleOrDefault(row => row.Id == local.DeviceId)
            ?? throw new DeviceIdentityException("This PC's device row is missing; connect and finish activation first.");
        Validate(device);
        if (device.BranchId != local.BranchId ||
            !string.Equals(device.BillPrefix, local.BillPrefix, StringComparison.Ordinal))
            throw new DeviceIdentityException("The synced device row no longer matches this PC's activation; re-activate this PC.");
        return new DeviceIdentity(local.DeviceId, local.BranchId, local.BillPrefix);
    }

    private static void Validate(Device device)
    {
        if (device.IsRevoked)
            throw new DeviceIdentityException("This device has been revoked; ask the owner to activate a replacement.");
        if (!BillNumbers.IsValidPrefix(device.BillPrefix))
            throw new DeviceIdentityException($"Device bill prefix '{device.BillPrefix}' is outside the SQL format.");
    }
}
