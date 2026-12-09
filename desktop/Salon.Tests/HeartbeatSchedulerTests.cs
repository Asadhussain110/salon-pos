using System.Net;
using Microsoft.EntityFrameworkCore;
using Salon.Core;
using Salon.Data;
using Salon.Services.Activation;
using Salon.Services.Licensing;
using Salon.Sync;
namespace Salon.Tests;
public sealed class HeartbeatSchedulerTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);
    private readonly SyncTestHost _host = new();
    [Fact(DisplayName = "LIC-06: scheduler starts immediately then waits four hours after success")]
    public async Task LIC06_Scheduler_StartupAndFourHourCadence()
    {
        var timer = new FakeTimer(); var calls = 0;
        await using var scheduler = new HeartbeatScheduler(_ => { calls++; return Task.CompletedTask; },
            new FixedTimeProvider(Now), timer);
        scheduler.Start();
        await timer.FirstWait.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(1, calls); Assert.Equal(TimeSpan.FromHours(4), timer.Delays.Single());
    }
    [Fact(DisplayName = "LIC-06: heartbeat failure backs off exponentially without overlapping runs")]
    public async Task LIC06_Scheduler_BackoffAndNoOverlap()
    {
        var timer = new FakeTimer { CompleteWaits = 2 };
        await using var scheduler = new HeartbeatScheduler(_ => throw new HttpRequestException("secret-token"),
            new FixedTimeProvider(Now), timer);
        scheduler.Start(); await timer.SecondWait.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(timer.Delays.Count >= 2);
        Assert.InRange(timer.Delays[0].TotalSeconds, 2, 3); Assert.InRange(timer.Delays[1].TotalSeconds, 4, 6);
        Assert.Equal("Heartbeat failed; retry scheduled.", scheduler.LastError);
        Assert.DoesNotContain("secret-token", scheduler.ToString());
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var running = 0; var maximum = 0;
        await using var guarded = new HeartbeatScheduler(async _ =>
        {
            var current = Interlocked.Increment(ref running); maximum = Math.Max(maximum, current);
            entered.SetResult(); await release.Task; Interlocked.Decrement(ref running);
        }, new FixedTimeProvider(Now), new FakeTimer());
        var first = guarded.TryRunOnceAsync(CancellationToken.None); await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(await guarded.TryRunOnceAsync(CancellationToken.None));
        release.SetResult(); Assert.True(await first); Assert.Equal(1, maximum);
    }
    [Fact(DisplayName = "LIC-05: license restriction waits for open bill to finish and queue")]
    public async Task LIC05_IdleProvider_AppliesRestrictionAfterBillIsQueued()
    {
        var stored = new FakeStoredState(); var provider = new IdleLicenseStateProvider(stored);
        Assert.Equal(LicenseState.Active, (await provider.RefreshAsync(CancellationToken.None)).EffectiveState);
        provider.BillOpened(); stored.State = LicenseState.Locked;
        var during = await provider.RefreshAsync(CancellationToken.None);
        Assert.Equal(LicenseState.Locked, during.ComputedState); Assert.Equal(LicenseState.Active, during.EffectiveState);
        Assert.True(during.IsCheckoutAllowed); Assert.False(during.IsNewBusinessWriteAllowed);
        var idle = await provider.BillFinishedAndQueuedAsync(CancellationToken.None);
        Assert.Equal(LicenseState.Locked, idle.EffectiveState); Assert.False(idle.IsCheckoutAllowed);
    }
    [Fact(DisplayName = "LIC-06 R5-12: a heartbeat with no signed-in actor is a successful beat")]
    public async Task LIC06_R5_12_NoActorSession_IsNotAFailure()
    {
        using var db = _host.OpenInitialized("no-actor");
        var heartbeat = new FakeHeartbeat(Now, TimeSpan.FromMinutes(1));
        var idle = new FakeIdle();
        var cycle = new HeartbeatCycle(heartbeat, idle, db, new SyncActivity(), new FakeReporter(),
            new FakeActorSessions(), new FileDriftAcknowledgementStore(
                Path.Combine(Path.GetTempPath(), "SalonPosTests", Guid.NewGuid().ToString("N"), "drift.txt")),
            new FixedTimeProvider(Now), "1.2.3", (pending, errors) => new HeartbeatHealth(pending, errors, 1, null, null));
        await using var scheduler = new HeartbeatScheduler(ct => cycle.RunAsync(ct), new FixedTimeProvider(Now), new FakeTimer());
        Assert.True(await scheduler.TryRunOnceAsync(CancellationToken.None));
        Assert.Null(scheduler.LastError);
        Assert.NotNull(cycle.Current);
        Assert.Equal(1, idle.Refreshes);
    }

    [Fact(DisplayName = "LIC-05 R5-14: idle refresh is bounded under continuous activity")]
    public async Task LIC05_R5_14_RefreshIsBounded()
    {
        var stored = new ChangingStoredState();
        var provider = new IdleLicenseStateProvider(stored);
        stored.OnRead = provider.BillOpened;
        var result = await provider.RefreshAsync(CancellationToken.None);
        Assert.Equal(8, stored.Calls);
        Assert.Equal(LicenseState.Active, result.EffectiveState);
    }

    [Fact(DisplayName = "SYN-07 LIC-09 UXX-04: heartbeat drift, real counts and notices feed banners and device_sync_status")]
    public async Task SYN07_HeartbeatCycle_ReportsRealCountsAndDailyAcknowledgement()
    {
        using var db = _host.OpenInitialized(); var actor = Guid.NewGuid();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            context.Outbox.AddRange(Row(actor, "pending", Now), Row(actor, "inflight", Now),
                Row(actor, "dead", Now), Row(actor, "dead", Now.AddDays(-2))); context.SaveChanges();
        }
        SyncErrorEvents.Record(db, Now); // a real failure occurrence, independent of outbox creation time
        var clock = new FixedTimeProvider(Now); var activity = new SyncActivity();
        activity.NotePush(Now.AddHours(-2)); activity.NotePull(Now.AddHours(-1));
        var heartbeat = new FakeHeartbeat(Now, TimeSpan.FromMinutes(40))
        {
            Notices = new HeartbeatNotices([new SalonAnnouncement(Guid.NewGuid(), "Mandatory update", "Restart to install.", Now, null)],
                new UpdateNotice("2.0.0", "stable", true, "unverified-sha", "unverified-sig"))
        };
        var reporter = new FakeReporter(); var path = Path.Combine(Path.GetTempPath(), "SalonPosTests", Guid.NewGuid().ToString("N"), "drift-day.txt");
        var idle = new FakeIdle();
        var cycle = new HeartbeatCycle(heartbeat, idle, db, activity, reporter,
            new FakeActorSessions().Add(actor).UseSyncDown(actor), new FileDriftAcknowledgementStore(path), clock, "1.2.3",
            (pending, errors) => new HeartbeatHealth(pending, errors, 2.5, null, null));
        await cycle.RunAsync(CancellationToken.None);
        Assert.Equal(1, idle.Refreshes); // the first beat publishes notices in the same idle-aware provider refresh
        Assert.Equal((4, 1), heartbeat.Health); Assert.Equal((2, 2), (cycle.Current!.PendingCount, cycle.Current.DeadCount));
        Assert.True(cycle.Current.Drift.ClockDriftBanner); Assert.True(cycle.Current.Drift.ManagerDriftAcknowledgementRequired);
        var status = reporter.Statuses.Single(); Assert.Equal(4, status.PendingSyncCount); Assert.Equal(Now.AddHours(-1), status.LastSyncAt);
        Assert.Equal(2400, status.ClockDriftSeconds); Assert.Equal(heartbeat.DeviceId, status.DeviceId);
        cycle.AcknowledgeDrift(); Assert.False(cycle.Current.Drift.ManagerDriftAcknowledgementRequired);
        await cycle.RunAsync(CancellationToken.None); Assert.False(cycle.Current.Drift.ManagerDriftAcknowledgementRequired);
        clock.Now = Now.AddHours(7); await cycle.RunAsync(CancellationToken.None); Assert.True(cycle.Current.Drift.ManagerDriftAcknowledgementRequired);
        Assert.Equal("2026-11-30", File.ReadAllText(path)); Assert.DoesNotContain(heartbeat.Token, cycle.ToString());
        Assert.True(cycle.MustUpdateAtNextIdle); // LIC-09: min_required reaches the 5.5 banner data ("update at the next idle moment")
        Assert.Equal("2.0.0", cycle.Current!.Notices.Release!.Version);
        Assert.Equal("Mandatory update", cycle.Current.Notices.Announcements.Single().TitleHtml);
        Assert.Equal(3, idle.Refreshes); // every beat refreshes the idle-aware provider that applies it at idle
    }
    [Fact(DisplayName = "SYN-07 B52-1: error_count_24h records old-row and retryable failure occurrences")]
    public async Task SYN07_ErrorCount_OldRowRetryableFailuresAreRealEvents()
    {
        using var db = _host.OpenInitialized("error-events"); var actor = Guid.NewGuid();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        { context.Outbox.Add(Row(actor, "pending", Now.AddDays(-2))); context.SaveChanges(); }
        var rest = new RecordingRestClient { Failure = _ => new SalonRestException("customers", HttpStatusCode.ServiceUnavailable) };
        var time = new FixedTimeProvider(Now);
        var worker = new OutboxPushWorker(db, new FakeActorSessions().Add(actor), rest, time, new Random(1));
        await worker.PushPendingAsync(); Assert.Equal(1, DeviceSyncStatus.ReadCounts(db, Now).ErrorCount24h);
        time.Now = Now.AddMinutes(1); await worker.PushPendingAsync();
        Assert.Equal(2, DeviceSyncStatus.ReadCounts(db, time.Now).ErrorCount24h);
        Assert.Equal(0, DeviceSyncStatus.ReadCounts(db, Now.AddDays(2)).ErrorCount24h);
    }
    [Fact(DisplayName = "SYN-07 B52-2: partial push success survives later cancellation")]
    public async Task SYN07_Activity_PartialSuccessBeforeCancellationIsRetained()
    {
        using var db = _host.OpenInitialized("partial-activity"); var actor = Guid.NewGuid(); var cancel = new CancellationTokenSource();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            context.Outbox.Add(OutboxMessage.Create("customers", "insert", Guid.NewGuid(), "{}", actor));
            context.Outbox.Add(OutboxMessage.Create("products", "insert", Guid.NewGuid(), "{}", actor)); context.SaveChanges();
        }
        var rest = new RecordingRestClient(); var activity = new SyncActivity();
        rest.Failure = _ => { if (rest.Batches.Count < 2) return null; cancel.Cancel(); return new OperationCanceledException(cancel.Token); };
        var worker = new OutboxPushWorker(db, new FakeActorSessions().Add(actor), rest, new FixedTimeProvider(Now), activity: activity);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.PushPendingAsync(cancel.Token));
        Assert.Equal(Now, activity.LastSuccessfulPushAt);
    }
    [Fact(DisplayName = "SYN-07 B52-3: device status refreshes one expired session")]
    public async Task SYN07_Status_ExpiredSessionRefreshesOnce()
    {
        using var db = _host.OpenInitialized("status-auth"); var actor = Guid.NewGuid();
        var sessions = new FakeActorSessions().Add(actor, "stale").UseSyncDown(actor);
        sessions.RefreshResult = new ActorSession(actor, "fresh");
        var reporter = new FakeReporter { AuthFailures = 1 };
        var cycle = new HeartbeatCycle(new FakeHeartbeat(Now, TimeSpan.Zero), new FakeIdle(), db, new SyncActivity(), reporter,
            sessions, new FileDriftAcknowledgementStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))),
            new FixedTimeProvider(Now), "1.2.3", (pending, errors) => new HeartbeatHealth(pending, errors, 1, null, null));
        await cycle.RunAsync(CancellationToken.None);
        Assert.Equal(1, sessions.RefreshCount); Assert.Single(reporter.Statuses);
    }
    [Fact(DisplayName = "SYN-07 B52-5: old-day acknowledgement cannot clear a newer presentation")]
    public async Task SYN07_Acknowledgement_ConcurrentNextDayRemainsRequired()
    {
        using var db = _host.OpenInitialized("ack-race"); var actor = Guid.NewGuid(); var clock = new FixedTimeProvider(Now);
        var store = new BlockingAckStore(); var cycle = new HeartbeatCycle(new FakeHeartbeat(Now, TimeSpan.FromMinutes(40)),
            new FakeIdle(), db, new SyncActivity(), new FakeReporter(), new FakeActorSessions().Add(actor).UseSyncDown(actor),
            store, clock, "1.2.3", (pending, errors) => new HeartbeatHealth(pending, errors, 1, null, null));
        await cycle.RunAsync(CancellationToken.None);
        var oldAck = Task.Run(cycle.AcknowledgeDrift); await store.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        clock.Now = Now.AddDays(1); var nextRun = Task.Run(() => cycle.RunAsync(CancellationToken.None));
        await Task.Delay(100); store.Release.SetResult(); await oldAck; await nextRun;
        Assert.True(cycle.Current!.Drift.ManagerDriftAcknowledgementRequired);
        Assert.Equal("2026-11-30", store.LastSavedDay);
    }
    [Fact(DisplayName = "LIC-06 B52-6: four-hour cadence starts at heartbeat start")]
    public async Task LIC06_Scheduler_LongHeartbeatUsesRemainingInterval()
    {
        var clock = new FixedTimeProvider(Now); var timer = new FakeTimer();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var scheduler = new HeartbeatScheduler(async _ => { started.SetResult(); await release.Task; }, clock, timer);
        scheduler.Start(); await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        clock.Now = Now.AddMinutes(10); release.SetResult();
        await timer.FirstWait.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(TimeSpan.FromHours(4) - TimeSpan.FromMinutes(10), timer.Delays.Single());
    }
    [Fact(DisplayName = "SYN-07 B52-4: activity snapshots are synchronized across workers")]
    public void SYN07_Activity_ConcurrentSnapshotIsSafe()
    {
        var activity = new SyncActivity();
        Parallel.For(0, 1000, i =>
        {
            if (i % 2 == 0) activity.NotePush(Now.AddSeconds(i)); else activity.NotePull(Now.AddSeconds(i));
            _ = activity.Snapshot();
        });
        activity.NotePush(Now); activity.NotePull(Now.AddSeconds(1));
        var snapshot = activity.Snapshot();
        Assert.Equal(Now, snapshot.LastSuccessfulPushAt); Assert.Equal(Now.AddSeconds(1), snapshot.LastSuccessfulPullAt);
    }
    public void Dispose() => _host.Dispose();
    private static OutboxMessage Row(Guid actor, string status, DateTimeOffset created) =>
        OutboxMessage.Create("customers", "insert", Guid.NewGuid(), "{}", actor, createdAt: created) with { Status = status };
    private sealed class FakeTimer : IHeartbeatTimer
    {
        public List<TimeSpan> Delays { get; } = []; public int CompleteWaits { get; init; }
        public TaskCompletionSource FirstWait { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SecondWait { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task WaitAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            Delays.Add(delay); if (Delays.Count == 1) FirstWait.SetResult(); if (Delays.Count == 2) SecondWait.SetResult();
            return Delays.Count <= CompleteWaits ? Task.CompletedTask : Task.Delay(Timeout.Infinite, cancellationToken);
        }
    }
    private sealed class ChangingStoredState : IStoredLicenseStateProvider
    {
        public Action? OnRead;
        public int Calls;
        public Task<LicenseStateResult> GetAsync(LicenseState? previous = null, bool open = false,
            bool idle = true, CancellationToken ct = default)
        {
            Calls++;
            if (Calls > 20) throw new InvalidOperationException("unbounded refresh");
            OnRead?.Invoke();
            return Task.FromResult(new LicenseStateResult(LicenseState.Active, LicenseState.Active,
                false, false, true, true, null));
        }
    }

    private sealed class FakeStoredState : IStoredLicenseStateProvider
    {
        public LicenseState State { get; set; } = LicenseState.Active;
        public Task<LicenseStateResult> GetAsync(LicenseState? previous = null, bool open = false, bool idle = true, CancellationToken ct = default)
        {
            var defer = open && !idle && previous.HasValue && State > previous.Value;
            return Task.FromResult(new LicenseStateResult(State, defer ? previous!.Value : State, false, false, defer || State < LicenseState.ReadOnly,
                State < LicenseState.ReadOnly, null));
        }
    }
    private sealed class FakeIdle : IIdleLicenseStateProvider
    {
        public LicenseStateResult? Current { get; private set; } public int Refreshes { get; private set; }
        public void BillOpened() { }
        public Task<LicenseStateResult> RefreshAsync(CancellationToken ct) { Refreshes++; return Task.FromResult(Current ??= new(LicenseState.Active, LicenseState.Active, false, false, true, true, null)); }
        public Task<LicenseStateResult> BillFinishedAndQueuedAsync(CancellationToken ct) => RefreshAsync(ct);
    }
    private sealed class FakeHeartbeat(DateTimeOffset server, TimeSpan drift) : IHeartbeatClient
    {
        public string Token { get; } = "secret-token"; public Guid DeviceId { get; } = Guid.NewGuid(); public (int Pending, int Errors) Health { get; private set; }
        public HeartbeatNotices Notices { get; init; } = HeartbeatNotices.Empty;
        public Task<HeartbeatResult> SendAsync(HeartbeatHealth health, CancellationToken ct)
        {
            Health = (health.PendingSyncCount, health.ErrorCount24h);
            var state = new ActivationState("http://localhost", "public-anon", "Salon", null, [], Token, DeviceId.ToString());
            return Task.FromResult(new HeartbeatResult(state, server, drift, Notices));
        }
    }
    private sealed class FakeReporter : IDeviceSyncStatusReporter
    {
        public List<DeviceSyncStatusPayload> Statuses { get; } = []; public int AuthFailures { get; init; }
        private int _remainingAuthFailures;
        public Task ReportDeviceSyncStatusAsync(DeviceSyncStatusPayload status, ActorSession session, CancellationToken ct)
        {
            if (_remainingAuthFailures++ < AuthFailures) throw new SalonRestException("device_sync_status", HttpStatusCode.Unauthorized);
            Statuses.Add(status); return Task.CompletedTask;
        }
    }
    private sealed class BlockingAckStore : IDriftAcknowledgementStore
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string? LastSavedDay { get; private set; }
        public string? Read() => LastSavedDay;
        public void Save(string karachiDay) { LastSavedDay = karachiDay; Started.SetResult(); Release.Task.GetAwaiter().GetResult(); }
    }
}
