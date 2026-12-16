using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Salon.Data;
using Salon.Services.Auth;

namespace Salon.Services.Setup;

public sealed record FinishSetupSnapshot(Guid ActorId, IReadOnlySet<Guid> Branches, IReadOnlySet<string> Prefixes);

/// <summary>D13: seed only the setup mirror, using an authenticated salon-scoped read.</summary>
public sealed class FinishSetupBootstrap(LocalDatabase database, HttpClient http, Uri salonUrl, string anonKey)
{
    private const int PageSize = 200;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public async Task<FinishSetupSnapshot> LoadAsync(Guid subject, string access, CancellationToken cancellationToken)
    {
        var own = await Read<Staff>($"staff?auth_user_id=eq.{subject:D}&limit=2", access, cancellationToken);
        if (own is not [var actor] || actor.Id == Guid.Empty || actor.AuthUserId != subject || !actor.IsActive ||
            actor.LeftOn is not null || actor.Role is not ("owner" or "manager")) throw new ActorSessionException();

        var assignments = await List<StaffBranch>($"staff_branches?staff_id=eq.{actor.Id:D}&order=branch_id",
            access, cancellationToken);
        if (assignments.Any(link => link.StaffId != actor.Id)) throw new ActorSessionException();
        var assigned = assignments.Select(link => link.BranchId).ToHashSet();
        var branches = await List<Branch>("branches?order=id", access, cancellationToken);
        var visible = branches.Where(branch => actor.Role == "owner" || assigned.Contains(branch.Id)).ToArray();
        var visibleIds = visible.Select(branch => branch.Id).ToHashSet();
        var devices = await List<Device>("devices?order=id", access, cancellationToken);
        Seed(actor, visible, assignments.Where(link => visibleIds.Contains(link.BranchId)),
            devices.Where(device => visibleIds.Contains(device.BranchId)));
        return new(actor.Id, visible.Where(branch => branch.IsActive).Select(branch => branch.Id).ToHashSet(),
            devices.Select(device => device.BillPrefix).ToHashSet(StringComparer.Ordinal));
    }

    private void Seed(Staff actor, IReadOnlyList<Branch> branches, IEnumerable<StaffBranch> assignments,
        IEnumerable<Device> devices)
    {
        using var transaction = database.BeginPullTransaction();
        using var db = new SalonDbContext(database.CreateContextOptions<SalonDbContext>());
        db.Database.UseTransaction(transaction.Transaction);
        var current = db.Staff.AsNoTracking().SingleOrDefault(staff => staff.Id == actor.Id);
        if (current is null) db.Staff.Add(actor);
        else if (current.AuthUserId != actor.AuthUserId || current.Role != actor.Role ||
            !current.IsActive || current.LeftOn is not null) throw new ActorSessionException();

        var branchIds = db.Branches.Select(branch => branch.Id).ToHashSet();
        var deviceIds = db.Devices.Select(device => device.Id).ToHashSet();
        var existing = db.StaffBranches.Where(link => link.StaffId == actor.Id).Select(link => link.BranchId).ToHashSet();
        db.Branches.AddRange(branches.Where(branch => !branchIds.Contains(branch.Id)));
        db.Devices.AddRange(devices.Where(device => !deviceIds.Contains(device.Id)));
        db.StaffBranches.AddRange(assignments.Where(link => !existing.Contains(link.BranchId)));
        db.SaveChanges();
        transaction.Commit();
    }

    private async Task<List<T>> List<T>(string query, string access, CancellationToken cancellationToken)
    {
        var result = new List<T>();
        while (true)
        {
            var rows = await Read<T>($"{query}&limit={PageSize}&offset={result.Count}", access, cancellationToken);
            if (rows.Length > PageSize) throw new ActorSessionException();
            result.AddRange(rows);
            if (rows.Length < PageSize) return result;
        }
    }

    private async Task<T[]> Read<T>(string query, string access, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(salonUrl, "rest/v1/" + query));
        request.Headers.Add("apikey", anonKey);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", access);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode) throw new ActorSessionException();
        await response.Content.LoadIntoBufferAsync(1024 * 1024, cancellationToken);
        return JsonSerializer.Deserialize<T[]>(await response.Content.ReadAsByteArrayAsync(cancellationToken), Json)
            ?? throw new ActorSessionException();
    }
}
