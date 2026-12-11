using Microsoft.Data.Sqlite;
using Salon.Core;
using Salon.Data;
using Salon.Services.Activation;
using Salon.Services.Licensing;
using Salon.Sync;
using Salon.ViewModels;

namespace Salon.Tests;

public sealed class AppCompositionTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid DeviceId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid SalonId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "SalonCompositionTests", Guid.NewGuid().ToString("N"));

    [Fact(DisplayName = "LIC-06 R5-1: composition starts exactly one heartbeat, ignores a second Start and shuts down cleanly")]
    public async Task LIC06_R5_1_Composition_StartsOnceAndStopsCleanly()
    {
        var heartbeat = new FakeHeartbeat();
        var timer = new FakeTimer();
        var composition = await ComposeAsync(heartbeat, timer, Guid.NewGuid());
        Assert.Equal(AppStartupState.Ready, composition.StartupState);
        Assert.NotNull(composition.Outbox);
        Assert.NotNull(composition.Pull);
        Assert.NotNull(composition.ActorSessions);
        Assert.NotNull(composition.Elevation);
        Assert.NotNull(composition.Pins);
        Assert.NotNull(composition.PinAdmin);
        Assert.NotNull(composition.Heartbeat);
        Assert.Equal("Salon", composition.Branding.DisplayNamePlain);
        composition.Start();
        await timer.FirstWait.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(1, heartbeat.Calls);
        composition.Start();
        Assert.Equal(1, heartbeat.Calls);
        await composition.DisposeAsync();
        Assert.True(timer.Cancelled);
    }

    [Fact(DisplayName = "LIC-03 R5-1: a fresh install composes without throwing and routes to activation")]
    public async Task LIC03_R5_1_FreshInstall_RoutesToActivation()
    {
        var heartbeat = new FakeHeartbeat();
        var timer = new FakeTimer();
        await using var composition = await ComposeAsync(heartbeat, timer, Guid.NewGuid(), withActivation: false);
        Assert.Equal(AppStartupState.Activation, composition.StartupState);
        Assert.Null(composition.Activation);
        Assert.Null(composition.Heartbeat);
        composition.Start();
        Assert.Equal(0, heartbeat.Calls);
    }

    [Fact(DisplayName = "SEC-03 R5-1: production DPAPI composition opens a fresh install without throwing")]
    public async Task SEC03_R5_1_RealDpapiComposition_FreshInstall()
    {
        if (!OperatingSystem.IsWindows()) return;
        var options = new AppCompositionOptions
        {
            DataDirectory = Path.Combine(_dir, "dpapi"),
            CentralHttp = new HttpClient(),
            LicensePublicKeys = LicenseStateMachineTests.Keys(),
            Machine = new FakeMachine(),
            AppVersion = "1.2.3",
            Clock = new FixedTimeProvider(Now),
            HeartbeatTimer = new FakeTimer(),
        };
        await using var composition = new AppComposition(options);
        await composition.InitializeAsync();
        Assert.Equal(AppStartupState.Activation, composition.StartupState);
        Assert.True(File.Exists(Path.Combine(options.DataDirectory, "salon.db")));
    }

    private async Task<AppComposition> ComposeAsync(FakeHeartbeat heartbeat, FakeTimer timer,
        Guid actor, bool withActivation = true)
    {
        var protector = new XorProtector();
        if (withActivation)
        {
            var token = LicenseStateMachineTests.ValidToken(issuedAt: Now.AddDays(-1),
                salon: SalonId.ToString(), device: DeviceId.ToString(), displayName: "Salon");
            await new DpapiActivationStore(Path.Combine(_dir, "activation.dpapi"), protector).SaveAsync(
                new ActivationState("http://127.0.0.1:3001", "anon", "Salon", null,
                    new Dictionary<string, bool> { ["barcode"] = true }, token, DeviceId.ToString(),
                    SalonId.ToString(), MaxSeenInitialized: true), default);
            await new DpapiMaxSeenUtcStore(Path.Combine(_dir, "max-seen.dpapi"), protector)
                .InitializeAsync(Now, default);
        }
        var rest = new FakeRest();
        var composition = new AppComposition(new AppCompositionOptions
        {
            DataDirectory = _dir,
            CentralHttp = new HttpClient(),
            LicensePublicKeys = LicenseStateMachineTests.Keys(),
            Machine = new FakeMachine(),
            AppVersion = "1.2.3",
            SyncDownRoster = [new SyncDownActor(actor, "owner")],
            Clock = new FixedTimeProvider(Now),
            HeartbeatTimer = timer,
            KeyProtector = protector,
            HeartbeatClientFactory = _ => heartbeat,
            RestClientFactory = _ => rest,
            PullClientFactory = _ => rest,
            StatusReporterFactory = _ => rest,
        });
        await composition.InitializeAsync();
        return composition;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private sealed class FakeHeartbeat : IHeartbeatClient
    {
        public int Calls { get; private set; }
        public Task<HeartbeatResult> SendAsync(HeartbeatHealth health, CancellationToken cancellationToken)
        {
            Calls++;
            var state = new ActivationState("http://127.0.0.1:3001", "anon", "Salon", null,
                new Dictionary<string, bool> { ["barcode"] = true }, "token", DeviceId.ToString(),
                SalonId.ToString(), MaxSeenInitialized: true);
            return Task.FromResult(new HeartbeatResult(state, Now, TimeSpan.Zero, HeartbeatNotices.Empty));
        }
    }

    private sealed class FakeRest : ISalonRestClient, ISalonPullClient, IDeviceSyncStatusReporter
    {
        public Task PushInsertsAsync(string table, IReadOnlyList<string> payloads, ActorSession session,
            CancellationToken cancellationToken) => Task.CompletedTask;
        public Task PushUpdateAsync(string table, Guid id, string payload, ActorSession session,
            CancellationToken cancellationToken) => Task.CompletedTask;
        public Task PushRpcAsync(string function, string paramsJson, ActorSession session,
            CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<string> FetchRowAsync(string table, Guid id, ActorSession session,
            CancellationToken cancellationToken) => Task.FromResult("{}");
        public Task<string> FetchConflictRowAsync(string table, string businessKey, string value,
            ActorSession session, CancellationToken cancellationToken) => Task.FromResult("{}");
        public Task<IReadOnlyList<string>> PullPageAsync(PullPageRequest request, ActorSession session,
            CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task ReportDeviceSyncStatusAsync(DeviceSyncStatusPayload status, ActorSession session,
            CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class FakeTimer : IHeartbeatTimer
    {
        public TaskCompletionSource FirstWait { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Cancelled { get; private set; }
        public async Task WaitAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            FirstWait.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, cancellationToken); }
            catch (OperationCanceledException)
            {
                Cancelled = true;
                throw;
            }
        }
    }

    private sealed class FakeMachine : IMachineIdentifierSource
    {
        public string ReadRawIdentifier() => "test-only-machine-guid";
    }

    private sealed class XorProtector : ILocalKeyProtector
    {
        public byte[] Protect(byte[] plaintext) => plaintext.Select(value => (byte)(value ^ 0xa5)).ToArray();
        public byte[] Unprotect(byte[] protectedBytes) => protectedBytes.Select(value => (byte)(value ^ 0xa5)).ToArray();
    }
}