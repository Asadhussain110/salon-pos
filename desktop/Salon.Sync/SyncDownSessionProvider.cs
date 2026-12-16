namespace Salon.Sync;

public sealed record SyncDownActor(Guid StaffId, string Role)
{
    public int Rank => Role switch { "owner" => 0, "manager" => 1, "helper" => 2,
        _ => throw new ArgumentException("Sync-down role must be owner, manager or helper.", nameof(Role)) };
}

/// <summary>D3 production selector over the PC's stored sessions and active staff roster.</summary>
public sealed class SyncDownSessionProvider(IActorSessionProvider sessions, Func<IEnumerable<SyncDownActor>> roster) : ISyncDownSessionProvider
{
    public SyncDownSessionProvider(IActorSessionProvider sessions, IEnumerable<SyncDownActor> roster)
        : this(sessions, TakeSnapshot(roster)) { }

    private static Func<IEnumerable<SyncDownActor>> TakeSnapshot(IEnumerable<SyncDownActor> roster)
    {
        var snapshot = roster.ToArray();
        return () => snapshot;
    }
    public async ValueTask<ActorSession?> GetSyncDownSessionAsync(CancellationToken cancellationToken)
    {
        foreach (var actor in roster().OrderBy(actor => actor.Rank))
            if (await sessions.GetSessionAsync(actor.StaffId, cancellationToken) is { } session) return session;
        return null;
    }
    public ValueTask<ActorSession?> GetSessionAsync(Guid actorStaffId, CancellationToken cancellationToken) =>
        sessions.GetSessionAsync(actorStaffId, cancellationToken);
    public ValueTask<ActorSession?> RefreshSessionAsync(Guid actorStaffId, CancellationToken cancellationToken) =>
        sessions.RefreshSessionAsync(actorStaffId, cancellationToken);
}
