namespace Salon.Sync;

public sealed record SyncDownActor(Guid StaffId, string Role)
{
    public int Rank => Role switch { "owner" => 0, "manager" => 1, "helper" => 2,
        _ => throw new ArgumentException("Sync-down role must be owner, manager or helper.", nameof(Role)) };
}

/// <summary>D3 production selector over the PC's stored sessions and active staff roster.</summary>
public sealed class SyncDownSessionProvider(IActorSessionProvider sessions, IEnumerable<SyncDownActor> roster) : ISyncDownSessionProvider
{
    private readonly IReadOnlyList<SyncDownActor> _roster = roster.OrderBy(actor => actor.Rank).ToArray();
    public async ValueTask<ActorSession?> GetSyncDownSessionAsync(CancellationToken cancellationToken)
    {
        foreach (var actor in _roster)
            if (await sessions.GetSessionAsync(actor.StaffId, cancellationToken) is { } session) return session;
        return null;
    }
    public ValueTask<ActorSession?> GetSessionAsync(Guid actorStaffId, CancellationToken cancellationToken) =>
        sessions.GetSessionAsync(actorStaffId, cancellationToken);
    public ValueTask<ActorSession?> RefreshSessionAsync(Guid actorStaffId, CancellationToken cancellationToken) =>
        sessions.RefreshSessionAsync(actorStaffId, cancellationToken);
}
