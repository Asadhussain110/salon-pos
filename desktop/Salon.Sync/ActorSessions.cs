namespace Salon.Sync;

/// <summary>D3: the actor's own access token. Rendering never includes the credential.</summary>
public sealed class ActorSession
{
    public ActorSession(Guid actorStaffId, string accessToken)
    {
        if (actorStaffId == Guid.Empty) throw new ArgumentException("Actor staff id is required.", nameof(actorStaffId));
        ArgumentException.ThrowIfNullOrWhiteSpace(accessToken);
        ActorStaffId = actorStaffId;
        AccessToken = accessToken;
    }

    public Guid ActorStaffId { get; }
    public string AccessToken { get; }

    public override string ToString() => $"ActorSession {{ ActorStaffId = {ActorStaffId} }}";
}

public interface IActorSessionProvider
{
    ValueTask<ActorSession?> GetSessionAsync(Guid actorStaffId, CancellationToken cancellationToken);
    ValueTask<ActorSession?> RefreshSessionAsync(Guid actorStaffId, CancellationToken cancellationToken);
}

/// <summary>D3: selects the highest-role session stored on this PC, including before a fresh-PC pull.</summary>
public interface ISyncDownSessionProvider : IActorSessionProvider
{
    ValueTask<ActorSession?> GetSyncDownSessionAsync(CancellationToken cancellationToken);
}
