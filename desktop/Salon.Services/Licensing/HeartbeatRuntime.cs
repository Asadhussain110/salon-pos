using System.Globalization;
using Salon.Core;
using Salon.Data;
using Salon.Sync;
namespace Salon.Services.Licensing;
public interface IHeartbeatTimer { Task WaitAsync(TimeSpan delay, CancellationToken cancellationToken); }
public sealed class SystemHeartbeatTimer(TimeProvider clock) : IHeartbeatTimer
{
    public Task WaitAsync(TimeSpan delay, CancellationToken cancellationToken) => Task.Delay(delay, clock, cancellationToken);
}
/// <summary>One background owner: immediate heartbeat, four-hour success cadence and bounded retry.</summary>
public sealed class HeartbeatScheduler : IAsyncDisposable
{
    private readonly Func<CancellationToken, Task> _beat;
    private readonly TimeProvider _clock;
    private readonly IHeartbeatTimer _timer;
    private readonly Random _random;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stopping = new();
    private Task? _run;
    private int _started;
    public HeartbeatScheduler(Func<CancellationToken, Task> beat, TimeProvider clock, IHeartbeatTimer? timer = null, Random? random = null)
    {
        _beat = beat ?? throw new ArgumentNullException(nameof(beat));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _timer = timer ?? new SystemHeartbeatTimer(clock);
        _random = random ?? Random.Shared;
    }
    public string? LastError { get; private set; }
    public override string ToString() => $"HeartbeatScheduler {{ LastError = {LastError} }}";
    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) return;
        _run = Task.Run(RunLoop);
    }
    public async Task<bool> TryRunOnceAsync(CancellationToken cancellationToken)
    {
        if (!await _gate.WaitAsync(0, cancellationToken)) return false;
        try { await _beat(cancellationToken); LastError = null; return true; }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch { LastError = "Heartbeat failed; retry scheduled."; return false; }
        finally { _gate.Release(); }
    }
    private async Task RunLoop()
    {
        var failures = 0;
        while (!_stopping.IsCancellationRequested)
        {
            var startedAt = _clock.GetUtcNow();
            var success = await TryRunOnceAsync(_stopping.Token);
            failures = success ? 0 : failures + 1;
            var delay = success ? TimeSpan.FromHours(4) - (_clock.GetUtcNow() - startedAt) : SyncBackoff.Calculate(failures, _random.NextDouble());
            if (delay < TimeSpan.Zero) delay = TimeSpan.Zero;
            await _timer.WaitAsync(delay, _stopping.Token);
        }
    }
    public async ValueTask DisposeAsync()
    {
        _stopping.Cancel();
        if (_run is not null)
        {
            try { await _run; } catch (OperationCanceledException) { }
        }
        _gate.Dispose(); _stopping.Dispose();
    }
}
public interface IIdleLicenseStateProvider
{
    LicenseStateResult? Current { get; }
    void BillOpened();
    Task<LicenseStateResult> RefreshAsync(CancellationToken cancellationToken);
    Task<LicenseStateResult> BillFinishedAndQueuedAsync(CancellationToken cancellationToken);
}
/// <summary>ViewModel-facing LIC-05 orchestration. BillOpened never waits on IO or the refresh gate.</summary>
public sealed class IdleLicenseStateProvider(IStoredLicenseStateProvider stored) : IIdleLicenseStateProvider
{
    private readonly object _sync = new();
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private LicenseStateResult? _current;
    private int _openBills;
    private long _activityVersion;
    public LicenseStateResult? Current { get { lock (_sync) return _current; } }
    public void BillOpened() { lock (_sync) { _openBills++; _activityVersion++; } }
    public async Task<LicenseStateResult> BillFinishedAndQueuedAsync(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (_openBills == 0) throw new InvalidOperationException("No open bill is waiting to be finished.");
            _openBills--; _activityVersion++;
        }
        return await RefreshAsync(cancellationToken);
    }
    public async Task<LicenseStateResult> RefreshAsync(CancellationToken cancellationToken)
    {
        await _refresh.WaitAsync(cancellationToken);
        try
        {
            // R5-14: bound the retry loop. Continuous bill activity must not starve
            // the refresh in DPAPI reads and Ed25519 verifications forever. On the
            // final attempt never claim idle, so an open bill still gets LIC-05 deferral.
            for (var attempt = 0; ; attempt++)
            {
                long version; int open; LicenseState? previous;
                lock (_sync) { version = _activityVersion; open = _openBills; previous = _current?.EffectiveState; }
                var finalAttempt = attempt >= 7;
                var next = await stored.GetAsync(previous, open > 0, !finalAttempt && open == 0, cancellationToken);
                lock (_sync)
                {
                    if (version == _activityVersion || finalAttempt) return _current = next;
                }
            }
        }
        finally { _refresh.Release(); }
    }
}
public interface IDriftAcknowledgementStore { string? Read(); void Save(string karachiDay); }
public sealed class FileDriftAcknowledgementStore(string path) : IDriftAcknowledgementStore
{
    public string? Read() => File.Exists(path) ? File.ReadAllText(path) : null;
    public void Save(string karachiDay)
    {
        if (!DateTime.TryParseExact(karachiDay, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new ArgumentException("Karachi day must be yyyy-MM-dd.", nameof(karachiDay));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temp, karachiDay); File.Move(temp, path, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
public sealed record HeartbeatPresentation(ClockDriftResult Drift, int PendingCount, int DeadCount, HeartbeatNotices Notices);
/// <summary>Production D14/SYN-07 composition called by HeartbeatScheduler.</summary>
public sealed class HeartbeatCycle(IHeartbeatClient heartbeat, IIdleLicenseStateProvider licenses,
    LocalDatabase database, SyncActivity activity, IDeviceSyncStatusReporter reporter,
    ISyncDownSessionProvider sessions, IDriftAcknowledgementStore acknowledgements,
    TimeProvider clock, string appVersion, Func<int, int, HeartbeatHealth> health)
{
    private readonly object _sync = new();
    private HeartbeatPresentation? _current;
    private IReadOnlyDictionary<string, bool>? _features;
    public IReadOnlyDictionary<string, bool>? Features { get { lock (_sync) return _features; } }
    private string KarachiDay => clock.GetUtcNow().AddHours(5).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private TimeSpan? _offset;
    public TimeSpan? ServerMinusLocal { get { lock (_sync) return _offset; } }
    public HeartbeatPresentation? Current { get { lock (_sync) return _current; } }
    /// <summary>LIC-09/UXX-04: banner data says "update at the next idle moment" (LIC-05 pattern) — applied by 5.5/11.</summary>
    public bool MustUpdateAtNextIdle { get { lock (_sync) return _current?.Notices.MustUpdateAtNextIdle == true; } }
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var counts = DeviceSyncStatus.ReadCounts(database, clock.GetUtcNow());
        var result = await heartbeat.SendAsync(health(counts.UnsentCount, counts.ErrorCount24h), cancellationToken);
        var drift = LicenseStateMachine.EvaluateClockDrift(result.ServerMinusLocal, KarachiDay, acknowledgements.Read());
        lock (_sync)
        {
            _offset = result.ServerMinusLocal;
            _current = new HeartbeatPresentation(drift, counts.PendingCount, counts.DeadCount, result.Notices);
            _features = result.Activation.Features;
        }
        await licenses.RefreshAsync(cancellationToken);
        var session = await sessions.GetSyncDownSessionAsync(cancellationToken);
        if (session is null)
        {
            // R5-12: the licence refresh and presentation already succeeded. The
            // status upsert needs an authenticated actor; on a signed-out PC there
            // is nothing to report, so this beat is a success, not a failure.
            return;
        }
        var activitySnapshot = activity.Snapshot();
        var status = DeviceSyncStatus.Build(database, Guid.Parse(result.Activation.DeviceId), result.ServerMinusLocal,
            appVersion, activitySnapshot.LastSuccessfulPushAt, activitySnapshot.LastSuccessfulPullAt);
        try { await reporter.ReportDeviceSyncStatusAsync(status, session, cancellationToken); }
        catch (SalonRestException error) when (error.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden && !error.LicenseLocked)
        {
            session = await sessions.RefreshSessionAsync(session.ActorStaffId, cancellationToken) ?? throw new HeartbeatException();
            await reporter.ReportDeviceSyncStatusAsync(status, session, cancellationToken);
        }
    }
    public void AcknowledgeDrift()
    {
        lock (_sync)
        {
            if (_current?.Drift.ManagerDriftAcknowledgementRequired != true) return;
            acknowledgements.Save(KarachiDay);
            _current = _current with { Drift = _current.Drift with { ManagerDriftAcknowledgementRequired = false } };
        }
    }
}
