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
