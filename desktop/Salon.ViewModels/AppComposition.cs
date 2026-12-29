using Microsoft.EntityFrameworkCore;
using Salon.Core;
using Salon.Data;
using Salon.Services.Activation;
using Salon.Services.Auth;
using Salon.Services.Licensing;
using Salon.Services.Setup;
using Salon.Sync;

namespace Salon.ViewModels;

public enum AppStartupState { Activation, Ready }

/// <summary>
/// R5-1: the single platform-neutral composition root. Production defaults are the
/// DPAPI-backed stores; tests replace the external boundaries (HTTP, stores, clock,
/// timer, machine id) with fakes while the real services are still wired.
/// </summary>
public sealed record AppCompositionOptions
{
    public required string DataDirectory { get; init; }
    public required HttpClient CentralHttp { get; init; }
    public required IReadOnlyDictionary<string, byte[]> LicensePublicKeys { get; init; }
    public required IMachineIdentifierSource Machine { get; init; }
    public required string AppVersion { get; init; }
    public IReadOnlyList<SyncDownActor>? SyncDownRoster { get; init; }
    public TimeProvider? Clock { get; init; }
    public IHeartbeatTimer? HeartbeatTimer { get; init; }
    public ILocalKeyProtector? KeyProtector { get; init; }
    public IActivationStore? ActivationStore { get; init; }
    public IMaxSeenUtcStore? MaxSeenStore { get; init; }
    public Func<ActivationState, IHeartbeatClient>? HeartbeatClientFactory { get; init; }
    public Func<Task>? RenderLoading { get; init; }
    public Func<ActivationState, ISalonRestClient>? RestClientFactory { get; init; }
    public Func<ActivationState, ISalonPullClient>? PullClientFactory { get; init; }
    public Func<ActivationState, IDeviceSyncStatusReporter>? StatusReporterFactory { get; init; }
    public SyncLoopOptions? Sync { get; init; }
    public IOutboxPushRunner? OutboxRunner { get; init; }
    public IPullRunner? PullRunner { get; init; }
    public IIdleLicenseStateProvider? LicenseProvider { get; init; }
}

public sealed class AppComposition : IAsyncDisposable
{
    private readonly AppCompositionOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILocalKeyProtector _protector;
    private readonly LocalDatabase _database;
    private readonly IActivationStore _activations;
    private readonly IMaxSeenUtcStore _maxSeen;
    private readonly IIdleLicenseStateProvider _licenses;
    private readonly SyncActivity _activity = new();
    private HeartbeatScheduler? _scheduler;
    private int _started;
    private bool _disposed;

    public AppComposition(AppCompositionOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        Directory.CreateDirectory(options.DataDirectory);
        _clock = options.Clock ?? TimeProvider.System;
        _protector = options.KeyProtector ?? (OperatingSystem.IsWindows()
            ? new DpapiProtector()
            : throw new PlatformNotSupportedException("DPAPI is required for the production composition."));
        _database = LocalDatabase.Open(Path.Combine(options.DataDirectory, "salon.db"),
            Path.Combine(options.DataDirectory, "salon.key"), _protector);
        _activations = options.ActivationStore ?? new DpapiActivationStore(
            Path.Combine(options.DataDirectory, "activation.dpapi"), _protector);
        _maxSeen = options.MaxSeenStore ?? new DpapiMaxSeenUtcStore(
            Path.Combine(options.DataDirectory, "max-seen.dpapi"), _protector);
        _licenses = options.LicenseProvider ?? new IdleLicenseStateProvider(
            new StoredLicenseStateProvider(_activations, _maxSeen, options.LicensePublicKeys, _clock));
        Pins = new OfflinePinService(_database, _clock);
        PinAdmin = new StaffPinAdminService(_database, _clock);
    }

    public AppStartupState StartupState { get; private set; } = AppStartupState.Activation;
    public ActivationState? Activation { get; private set; }
    public LocalDatabase Database => _database;
    public IIdleLicenseStateProvider Licenses => _licenses;
    public OfflinePinService Pins { get; }
    public StaffPinAdminService PinAdmin { get; }
    public SalonAuthSessionProvider? ActorSessions { get; private set; }
    public PinElevationService? Elevation { get; private set; }
    public IOutboxPushRunner? Outbox { get; private set; }
    public IPullRunner? Pull { get; private set; }
    public SyncLoop? Sync { get; private set; }
    public HeartbeatCycle? Heartbeat { get; private set; }
    public DeviceIdentity? Device { get; private set; }
    public BrandingViewModel Branding { get; private set; } = BrandingViewModel.Loading();
    public BannerListViewModel Banners { get; private set; } = BannerListViewModel.Loading();

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        Activation = await _activations.LoadAsync(cancellationToken);
        if (Activation is null) { StartupState = AppStartupState.Activation; return; }
        await WireAsync(Activation, cancellationToken);
    }

    public async Task<ActivationState> ActivateAsync(string code, string deviceName,
        CancellationToken cancellationToken = default)
    {
        var client = new ActivationClient(_options.CentralHttp, _activations, _options.Machine,
            _options.LicensePublicKeys, _clock, _maxSeen);
        var state = await client.ActivateAsync(code, deviceName, cancellationToken);
        Activation = state;
        await WireAsync(state, cancellationToken);
        return state;
    }

    internal async Task<FinishSetupViewModel> PrepareSetupAsync(string email, string password, string name)
    {
        if (Activation is not { } activation || Device is not null || ActorSessions is not { } actors)
            throw new FinishSetupException("Activate this PC before finishing setup.");
        var uri = new Uri(activation.SalonUrl.TrimEnd('/') + "/");
        var bootstrap = new FinishSetupBootstrap(_database, _options.CentralHttp, uri, activation.AnonKey);
        FinishSetupSnapshot? snapshot = null;
        await actors.SignInForSetupAsync(email, password, async (subject, access, ct) =>
        {
            snapshot = await bootstrap.LoadAsync(subject, access, ct);
            return snapshot.ActorId;
        }, default);
        var ready = snapshot ?? throw new ActorSessionException();
        return new(new FinishSetupService(_database, _activations, ready.ActorId, _clock, snapshot: ready))
            { DeviceName = name };
    }

    internal void SetupCompleted()
    {
        Device = DeviceIdentityStore.GetRequired(_database);
        Sync?.RequestPull();
    }

    internal TimeProvider Clock => _clock;
    private SalonRestClient? _tillRest;
    internal Func<Task>? RenderLoading => _options.RenderLoading;
    internal ISalonRestClient MoneyRest { get; private set; } = null!;
    internal SyncActivitySnapshot TillActivity => _activity.Snapshot();
    internal (string Role, bool Main)? TillAccess(Guid actor)
    {
        if (!BillAccess.Saved || ActorSessions == null || _tillRest == null) return null;
        try
        {
            using var db = new SalonDbContext(_database.CreateContextOptions<SalonDbContext>());
            var pc = DeviceIdentityStore.GetRequired(db);
            var role = CheckoutActor.Require(db, actor, pc.BranchId);
            if (role is not ("owner" or "manager" or "helper")) return null;
            return (role, db.Devices.Any(x => x.Id == pc.DeviceId && x.IsMainTillPc));
        }
        catch (Exception) { return null; }
    }

    internal TillScreenViewModel CreateTill(Guid actor, Func<bool> active)
    {
        bool Writable() => active() && BillAccess.Writable;
        var service = new TillViewModel(_database, actor, TransactionTime, Writable, ActorSessions!, _tillRest!);
        return new(service, Writable, () => Licenses.RefreshAsync(default));
    }

    public TimeProvider TransactionTime => new TransactionClock(_clock, () => Heartbeat?.ServerMinusLocal);
    internal BillAccess BillAccess => BillAccess.For(Licenses.Current);
    internal IReadOnlyList<StaffActor> ReadStaff()
    {
        using var db = new SalonDbContext(_database.CreateContextOptions<SalonDbContext>());
        if (Device is not { } device) return [];
        var staff = db.StaffFor(device.BranchId);
        return staff.OrderBy(row => row.FullName).Select(row => new StaffActor(row.Id, row.FullName, row.Role)).ToList();
    }

    internal BannerListViewModel ReadBanners(string? role)
    {
        if (Activation is null) return Banners;
        try
        {
            var counts = DeviceSyncStatus.ReadCounts(_database, _clock.GetUtcNow());
            var heartbeat = Heartbeat?.Current;
            return BannerListViewModel.Build(new BannerInputs(Licenses.Current, false,
                heartbeat?.Drift, counts.UnsentCount, counts.DeadCount, heartbeat?.Notices), role is "owner" or "manager");
        }
        catch { return BannerListViewModel.Error(); }
    }

    public CheckoutHardware CreateCheckoutHardware(Func<string, bool> enabled, Salon.Services.Checkout.IDrawer? drawer,
        Func<bool> thermal, Func<bool> windows, Action<ReceiptActions, Guid, Guid, bool> print,
        IBillLinkLauncher links)
    {
        var pulse = drawer is null ? null : new DrawerService(_database, drawer, () => enabled(FeatureFlags.CashDrawer), () => BillAccess.Writable, _clock);
        var receipts = new ReceiptActions(_database, () => enabled(FeatureFlags.ThermalPrinter),
            TransactionTime, canRecord: () => BillAccess.Saved, elevation: () => Elevation, canVoid: () => BillAccess.Writable);
        return new(new CheckoutSaveService(_database, TransactionTime, pulse,
            () => ShellRoute.Resolve(true, true, true, Licenses.Current).Screen == ShellScreen.Checkout), receipts,
            new CheckoutBarcode(_database, () => BillAccess.Writable && enabled(FeatureFlags.Barcode)), thermal, windows, pulse,
            (bill, actor, raw) => print(receipts, bill, actor, raw),
            (bill, actor, channel) => receipts.Share(bill, actor, channel, links), links.Open);
    }

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) return;
        _scheduler?.Start();
        Sync?.Start();
    }

    private async Task WireAsync(ActivationState activation, CancellationToken cancellationToken)
    {
        if (Sync is not null) { await Sync.DisposeAsync(); Sync = null; }
        if (_scheduler is not null) { await _scheduler.DisposeAsync(); _scheduler = null; }
        StartupState = AppStartupState.Ready;
        var rest = _options.RestClientFactory?.Invoke(activation);
        var pull = _options.PullClientFactory?.Invoke(activation);
        var status = _options.StatusReporterFactory?.Invoke(activation);
        if (rest is null || pull is null || status is null)
        {
            var real = new SalonRestClient(new Uri(new Uri(activation.SalonUrl.TrimEnd('/') + "/"), "rest/v1/"),
                _options.CentralHttp, _clock, activation.AnonKey);
            rest ??= real;
            pull ??= real;
            status ??= real;
        }
        MoneyRest = rest;
        _tillRest = rest as SalonRestClient ?? new SalonRestClient(
            new Uri(activation.SalonUrl.TrimEnd('/') + "/rest/v1/"), _options.CentralHttp, _clock, activation.AnonKey);
        var actors = new SalonAuthSessionProvider(_options.CentralHttp,
            new DpapiRefreshTokenStore(Path.Combine(_options.DataDirectory, "refresh"), _protector),
            activation.AnonKey, new LocalStaffAuthBinding(_database), new Uri(activation.SalonUrl.TrimEnd('/') + "/"));
        var syncDown = new SyncDownSessionProvider(actors, () => _options.SyncDownRoster ?? LoadRoster());
        var heartbeat = _options.HeartbeatClientFactory?.Invoke(activation)
            ?? new HeartbeatClient(_options.CentralHttp, _activations, _options.LicensePublicKeys,
                _clock, _options.AppVersion);
        var cycle = new HeartbeatCycle(heartbeat, _licenses, _database, _activity, status, syncDown,
            new FileDriftAcknowledgementStore(Path.Combine(_options.DataDirectory, "drift-day.txt")),
            _clock, _options.AppVersion, Health);
        ActorSessions = actors;
        Elevation = new PinElevationService(Pins, actors);
        Outbox = _options.OutboxRunner ?? new OutboxPushWorker(_database, actors, rest, _clock, activity: _activity);
        Pull = _options.PullRunner ?? new PullWorker(_database, syncDown, pull, _clock, activity: _activity);
        Heartbeat = cycle;
        Device = TryDevice();
        Branding = BrandingViewModel.From(activation);
        _scheduler = new HeartbeatScheduler(async ct =>
        {
            await cycle.RunAsync(ct);
            if (BillAccess.Writable)
            {
                Outbox?.ResumeLicenseAfterTokenRefresh();
                Pull?.ResumeLicenseAfterTokenRefresh();
            }
        }, _clock, _options.HeartbeatTimer);
        Sync = new SyncLoop(Outbox, Pull, _licenses, _database, _clock, _options.Sync);
        try { await _licenses.RefreshAsync(cancellationToken); }
        catch (LicenseStateException) { Banners = BannerListViewModel.Error(); StartScheduler(); return; }
        var counts = DeviceSyncStatus.ReadCounts(_database, _clock.GetUtcNow());
        Banners = BannerListViewModel.Build(new BannerInputs(_licenses.Current, false,
            cycle.Current?.Drift, counts.UnsentCount, counts.DeadCount, cycle.Current?.Notices), false);
        StartScheduler();
    }

    private void StartScheduler()
    {
        if (_started == 0) return;
        _scheduler?.Start();
        Sync?.Start();
    }

    private HeartbeatHealth Health(int pending, int errors)
    {
        var path = Path.Combine(_options.DataDirectory, "salon.db");
        return new HeartbeatHealth(pending, errors,
            File.Exists(path) ? new FileInfo(path).Length / 1048576.0 : 0, null, null);
    }

    private IReadOnlyList<SyncDownActor> LoadRoster()
    {
        using var context = new SalonDbContext(_database.CreateContextOptions<SalonDbContext>());
        return context.WorkingStaff()
            .Select(staff => new SyncDownActor(staff.Id, staff.Role)).ToList();
    }

    private DeviceIdentity? TryDevice()
    {
        try { return DeviceIdentityStore.GetRequired(_database); }
        catch (DeviceIdentityException) { return null; }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        if (Sync is not null) await Sync.DisposeAsync();
        if (_scheduler is not null) await _scheduler.DisposeAsync();
        _database.Dispose();
    }
}