namespace Salon.Sync;

/// <summary>R5R-4: the push surface hosted by the production sync loop.</summary>
public interface IOutboxPushRunner
{
    bool LicensePaused { get; }
    void ResumeLicenseAfterTokenRefresh();
    void ResetInflightAfterInterruption();
    Task<int> PushPendingAsync(CancellationToken cancellationToken = default);
}

/// <summary>R5R-4: the pull surface hosted by the production sync loop.</summary>
public interface IPullRunner
{
    SyncFailureKind? FailureKind { get; }
    void ResumeLicenseAfterTokenRefresh();
    Task<PullResult> PullAsync(CancellationToken cancellationToken = default);
}