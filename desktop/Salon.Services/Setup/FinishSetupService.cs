using Salon.Data;
using Salon.Services.Activation;
namespace Salon.Services.Setup;
public sealed record BranchOption(Guid Id, string Name);
public sealed record FinishSetupResult(Guid DeviceId, Guid BranchId, string BillPrefix, bool IsMainTillPc);
public sealed class FinishSetupException(string message) : InvalidOperationException(message);
public interface IFinishSetupService
{
    Task<IReadOnlyList<BranchOption>> LoadBranchesAsync(CancellationToken cancellationToken);
    Task<string> SuggestPrefixAsync(Guid branchId, CancellationToken cancellationToken);
    Task<FinishSetupResult> CompleteAsync(Guid branchId, string deviceName, bool isMainTill, CancellationToken cancellationToken);
}
/// <summary>
/// D13: desktop-only "finish setup". Creates the salon devices row with the central
/// activation id and queues it through the normal outbox before recording local identity.
/// </summary>
public sealed class FinishSetupService(LocalDatabase database, IActivationStore activations, Guid actorStaffId, TimeProvider clock) : IFinishSetupService
{
    public Task<IReadOnlyList<BranchOption>> LoadBranchesAsync(CancellationToken cancellationToken)
    {
        var actor = Actor();
        using var context = Context();
        var assigned = actor.Role == "manager"
            ? context.StaffBranches.Where(row => row.StaffId == actor.Id).Select(row => row.BranchId) : null;
        var branches = context.Branches.Where(branch => branch.IsActive &&
            (assigned == null || assigned.Contains(branch.Id)));
        return Task.FromResult<IReadOnlyList<BranchOption>>(branches.OrderBy(branch => branch.Name)
            .ThenBy(branch => branch.Id).Select(branch => new BranchOption(branch.Id, branch.Name)).ToList());
    }
    public Task<string> SuggestPrefixAsync(Guid branchId, CancellationToken cancellationToken)
    {
        using var context = Context();
        return Task.FromResult(NextPrefix(context));
    }
    public async Task<FinishSetupResult> CompleteAsync(Guid branchId, string deviceName, bool isMainTill, CancellationToken cancellationToken)
    {
        var actor = Actor();
        var name = deviceName?.Trim() ?? "";
        if (name.Length is 0 or > 100 || name.Any(c => char.IsControl(c) || c is '<' or '>' or '&'))
            throw new FinishSetupException("Enter a device name up to 100 characters without <, > or &.");
        var activation = await activations.LoadAsync(cancellationToken)
            ?? throw new FinishSetupException("Activate this PC before finishing setup.");
        if (!Guid.TryParse(activation.DeviceId, out var deviceId) || deviceId == Guid.Empty)
            throw new FinishSetupException("Activation is invalid. Activate this PC again.");
        using (var write = LocalWriteSession.Begin(database, actor.Id))
        {
            var context = write.Context;
            EnsureBranchAccess(context, actor, branchId);
            if (context.Devices.Any(device => device.Id == deviceId))
                throw new FinishSetupException("This PC is already set up.");
            if (isMainTill && context.Devices.Any(device => device.BranchId == branchId && device.IsMainTillPc && !device.IsRevoked))
                throw new FinishSetupException("This branch already has a main till PC.");
            var now = clock.GetUtcNow(); var device = new Device(deviceId, branchId, name, NextPrefix(context), "windows", isMainTill, false, now, now);
            write.Add(device, "devices", "insert", deviceId);
            write.Commit();
        }
        // F30: the row is now local, so Activate/GetRequired can re-validate it and fail closed.
        var identity = DeviceIdentityStore.Activate(database, deviceId);
        return new FinishSetupResult(identity.DeviceId, identity.BranchId, identity.BillPrefix, isMainTill);
    }
    private Staff Actor()
    {
        using var context = Context();
        var actor = context.Staff.SingleOrDefault(row => row.Id == actorStaffId && row.IsActive);
        if (actor is null || actor.Role is not ("owner" or "manager"))
            throw new FinishSetupException("Only an active owner or manager can finish setup.");
        return actor;
    }
    private static void EnsureBranchAccess(SalonDbContext context, Staff actor, Guid branchId)
    {
        var allowed = context.Branches.Any(branch => branch.Id == branchId && branch.IsActive) &&
            (actor.Role == "owner" || context.StaffBranches.Any(row => row.StaffId == actor.Id && row.BranchId == branchId));
        if (!allowed) throw new FinishSetupException("This branch is not available for the signed-in account.");
    }
    private static string NextPrefix(SalonDbContext context)
    {
        var used = context.Devices.Select(device => device.BillPrefix).ToHashSet(StringComparer.Ordinal);
        for (var number = 1; number <= 99999; number++)
        {
            var prefix = "D" + number;
            if (used.Add(prefix)) return prefix;
        }
        throw new FinishSetupException("No free device prefix is available.");
    }
    private SalonDbContext Context() => new(database.CreateContextOptions<SalonDbContext>());
}