using Salon.Core;
using Salon.Data;
using Salon.Services.Licensing;
using Salon.Sync;

namespace Salon.ViewModels;

/// <summary>R5R-4: timing/timer/backoff knobs for the production sync loops.</summary>
public sealed record SyncLoopOptions
{
    public TimeSpan PushInterval { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan PullInterval { get; init; } = TimeSpan.FromMinutes(5);
    public IHeartbeatTimer? PushTimer { get; init; }
    public IHeartbeatTimer? PullTimer { get; init; }
    public Random? Random { get; init; }
}

/// <summary>
/// R5R-4: production host for push/pull. Exactly one push task and one pull task run.
/// Push runs after local writes and on a timer; pull runs at startup and on a timer.
/// Neither starts while a checkout/business write transaction is open. Both loops pause
/// when the licence state forbids writes (pull also writes the local mirror). Failures back
/// off with D4 SyncBackoff; DisposeAsync cancels and awaits both loops.
/// </summary>
public sealed class SyncLoop : IAsyncDisposable
{
    private enum Outcome { Success, Failure, Paused }

    private readonly IOutboxPushRunner _outbox;
    private readonly IPullRunner _pull;
    private readonly IIdleLicenseStateProvider _licenses;
    private readonly LocalDatabase _database;
    private readonly IHeartbeatTimer _pushTimer;
    private readonly IHeartbeatTimer _pullTimer;
    private readonly Random _random;
    private readonly TimeSpan _pushInterval;
    private readonly TimeSpan _pullInterval;
    private readonly CancellationTokenSource _stopping = new();
    private readonly SemaphoreSlim _runGate = new(1, 1);
    private readonly SemaphoreSlim _pushSignal = new(0, 1);
    private readonly SemaphoreSlim _pullSignal = new(0, 1);
    private Task? _pushTask;
    private Task? _pullTask;
    private int _started;
    private bool _disposed;

    public SyncLoop(IOutboxPushRunner outbox, IPullRunner pull, IIdleLicenseStateProvider licenses,
        LocalDatabase database, TimeProvider clock, SyncLoopOptions? options = null)
    {
        _outbox = outbox ?? throw new ArgumentNullException(nameof(outbox));
        _pull = pull ?? throw new ArgumentNullException(nameof(pull));
        _licenses = licenses ?? throw new ArgumentNullException(nameof(licenses));
        _database = database ?? throw new ArgumentNullException(nameof(database));
        ArgumentNullException.ThrowIfNull(clock);
        options ??= new SyncLoopOptions();
        _pushInterval = options.PushInterval;
        _pullInterval = options.PullInterval;
        _pushTimer = options.PushTimer ?? new SystemHeartbeatTimer(clock);
        _pullTimer = options.PullTimer ?? new SystemHeartbeatTimer(clock);
        _random = options.Random ?? Random.Shared;
    }

    public void RequestPush() => Signal(_pushSignal);
    public void RequestPull() => Signal(_pullSignal);

    public void Start()
    {
        if (_disposed || Interlocked.Exchange(ref _started, 1) != 0) return;
        _database.BusinessWriteCommitted += RequestPush;
        _pushTask = Task.Run(() => RunLoop(true, _stopping.Token));
        _pullTask = Task.Run(() => RunLoop(false, _stopping.Token));
    }

    private async Task RunLoop(bool push, CancellationToken cancellationToken)
    {
        var failures = 0;
        var timer = push ? _pushTimer : _pullTimer;
        var interval = push ? _pushInterval : _pullInterval;
        var trigger = push ? _pushSignal : _pullSignal;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var outcome = push ? await RunPush(cancellationToken) : await RunPull(cancellationToken);
                TimeSpan delay;
                if (outcome == Outcome.Failure)
                {
                    failures++;
                    delay = SyncBackoff.Calculate(failures, _random.NextDouble());
                }
                else
                {
                    failures = 0;
                    delay = interval;
                }
                await WaitAsync(trigger, timer, delay, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch { /* A failed loop must never take down the app; the next Start is a no-op. */ }
    }

    private Task<Outcome> RunPush(CancellationToken cancellationToken) => RunGated(
        async token =>
        {
            await _outbox.PushPendingAsync(token);
            return Outcome.Success;
        }, cancellationToken, () => _outbox.ResetInflightAfterInterruption());

    private Task<Outcome> RunPull(CancellationToken cancellationToken) => RunGated(
        async token =>
        {
            await _pull.PullAsync(token);
            return _pull.FailureKind is null ? Outcome.Success : Outcome.Failure;
        }, cancellationToken);

    private async Task<Outcome> RunGated(Func<CancellationToken, Task<Outcome>> action,
        CancellationToken cancellationToken, Action? interrupted = null)
    {
        await WaitForGateAsync(cancellationToken);
        if (WritesForbidden()) return Outcome.Paused;
        await _runGate.WaitAsync(cancellationToken);
        try
        {
            await _database.EnterSyncAsync(cancellationToken);
            try
            {
                if (WritesForbidden()) return Outcome.Paused;
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken, _database.SyncCancellationToken);
                _database.SetSyncContext(true);
                try
                {
                    try
                    {
                        return await action(linked.Token);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        try { interrupted?.Invoke(); }
                        catch { /* The next startup recovery also resets inflight rows. */ }
                        return Outcome.Failure;
                    }
                }
                finally
                {
                    _database.SetSyncContext(false);
                }
            }
            finally
            {
                _database.ExitSync();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            try { interrupted?.Invoke(); }
            catch { /* Startup recovery also resets inflight rows. */ }
            throw;
        }
        catch { return Outcome.Failure; }
        finally { _runGate.Release(); }
    }

    private bool WritesForbidden() =>
        _outbox.LicensePaused || _licenses.Current is not { IsNewBusinessWriteAllowed: true };

    private async Task WaitForGateAsync(CancellationToken cancellationToken)
    {
        while (_database.IsWriteTransactionOpen)
            await _database.WaitForWriteTransactionCloseAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static void Signal(SemaphoreSlim signal)
    {
        if (signal.CurrentCount != 0) return;
        try { signal.Release(); }
        catch (SemaphoreFullException) { }
    }

    private static async Task WaitAsync(SemaphoreSlim signal, IHeartbeatTimer timer,
        TimeSpan delay, CancellationToken cancellationToken)
    {
        using var wake = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var signalled = signal.WaitAsync(wake.Token);
        var elapsed = timer.WaitAsync(delay, wake.Token);
        await Task.WhenAny(signalled, elapsed);
        wake.Cancel();
        try { await Task.WhenAll(signalled, elapsed); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _database.BusinessWriteCommitted -= RequestPush;
        _stopping.Cancel();
        RequestPush();
        RequestPull();
        var tasks = new[] { _pushTask, _pullTask }.Where(task => task is not null).Cast<Task>().ToArray();
        if (tasks.Length > 0)
        {
            try { await Task.WhenAll(tasks); }
            catch (OperationCanceledException) { }
            catch { /* Loop failures are already contained. */ }
        }
        _runGate.Dispose();
        _stopping.Dispose();
    }
}