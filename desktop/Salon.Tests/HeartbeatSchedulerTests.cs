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
    [Fact(DisplayName = "SYN-07 UXX-04: heartbeat drift and real counts feed banners and device_sync_status")]
    public async Task SYN07_HeartbeatCycle_ReportsRealCountsAndDailyAcknowledgement()
    {
        using var db = _host.OpenInitialized(); var actor = Guid.NewGuid();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            context.Outbox.AddRange(Row(actor, "pending", Now), Row(actor, "inflight", Now),
                Row(actor, "dead", Now), Row(actor, "dead", Now.AddDays(-2))); context.SaveChanges();
        }
        var clock = new FixedTimeProvider(Now); var activity = new SyncActivity();
        activity.NotePush(Now.AddHours(-2)); activity.NotePull(Now.AddHours(-1));
        var heartbeat = new FakeHeartbeat(Now, TimeSpan.FromMinutes(40));
        var reporter = new FakeReporter(); var path = Path.Combine(Path.GetTempPath(), "SalonPosTests", Guid.NewGuid().ToString("N"), "drift-day.txt");
        var cycle = new HeartbeatCycle(heartbeat, new FakeIdle(), db, activity, reporter,
            new FakeActorSessions().Add(actor).UseSyncDown(actor), new FileDriftAcknowledgementStore(path), clock, "1.2.3",
            (pending, errors) => new HeartbeatHealth(pending, errors, 2.5, null, null));
        await cycle.RunAsync(CancellationToken.None);
        Assert.Equal((4, 1), heartbeat.Health); Assert.Equal((2, 2), (cycle.Current!.PendingCount, cycle.Current.DeadCount));
        Assert.True(cycle.Current.Drift.ClockDriftBanner); Assert.True(cycle.Current.Drift.ManagerDriftAcknowledgementRequired);
        var status = reporter.Statuses.Single(); Assert.Equal(4, status.PendingSyncCount); Assert.Equal(Now.AddHours(-1), status.LastSyncAt);
        Assert.Equal(2400, status.ClockDriftSeconds); Assert.Equal(heartbeat.DeviceId, status.DeviceId);
        cycle.AcknowledgeDrift(); Assert.False(cycle.Current.Drift.ManagerDriftAcknowledgementRequired);
        await cycle.RunAsync(CancellationToken.None); Assert.False(cycle.Current.Drift.ManagerDriftAcknowledgementRequired);
        clock.Now = Now.AddHours(7); await cycle.RunAsync(CancellationToken.None); Assert.True(cycle.Current.Drift.ManagerDriftAcknowledgementRequired);
        Assert.Equal("2026-11-30", File.ReadAllText(path)); Assert.DoesNotContain(heartbeat.Token, cycle.ToString());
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
        public Task<HeartbeatResult> SendAsync(HeartbeatHealth health, CancellationToken ct)
        {
            Health = (health.PendingSyncCount, health.ErrorCount24h);
            var state = new ActivationState("http://localhost", "public-anon", "Salon", null, [], Token, DeviceId.ToString());
            return Task.FromResult(new HeartbeatResult(state, server, drift));
        }
    }
    private sealed class FakeReporter : IDeviceSyncStatusReporter
    {
        public List<DeviceSyncStatusPayload> Statuses { get; } = [];
        public Task ReportDeviceSyncStatusAsync(DeviceSyncStatusPayload status, ActorSession session, CancellationToken ct) { Statuses.Add(status); return Task.CompletedTask; }
    }
}
