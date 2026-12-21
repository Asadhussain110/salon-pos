using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Salon.Core;
using Salon.Data;
using Salon.Services.Activation;
using Salon.Services.Licensing;
using Salon.Sync;
using Salon.ViewModels;

namespace Salon.Tests;

public sealed partial class AppCompositionTests : IDisposable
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

    [Fact(DisplayName = "D13: activated empty mirror signs in, binds its owner and registers the PC")]
    public async Task D13_FreshActivatedPcFinishesSetup()
    {
        var actor = Guid.NewGuid();
        var authUser = Guid.NewGuid();
        var branch = Guid.NewGuid();
        using var api = new SetupHandler(actor, authUser, branch);
        using var http = new HttpClient(api);
        await using var app = await ComposeAsync(new FakeHeartbeat(), new FakeTimer(), actor, centralHttp: http, licenses: new FakeLicenses());
        var shell = new ShellViewModel(app, _ => throw new InvalidOperationException()) { Email = "fixture@example.test" };
        using var db = new SalonDbContext(app.Database.CreateContextOptions<SalonDbContext>());
        Assert.Empty(db.Staff);
        Assert.Equal(ShellScreen.FinishSetup, shell.Route.Screen);

        await shell.SignInForSetupAsync("fixture-password");
        Assert.Null(shell.Setup);
        Assert.Empty(db.Staff);
        Assert.Null(await app.ActorSessions!.GetSessionAsync(actor, default));

        api.SubjectMatches = true;
        api.Role = "helper";
        await shell.SignInForSetupAsync("fixture-password");
        Assert.Null(shell.Setup);
        Assert.Empty(db.Staff);
        api.Role = "owner";
        await shell.SignInForSetupAsync("fixture-password");
        Assert.NotNull(shell.Setup);
        Assert.Equal(branch, shell.Setup.BranchId);
        Assert.Equal("D2", shell.Setup.SuggestedPrefix);
        Assert.Equal(actor, (await app.ActorSessions!.GetSessionAsync(actor, default))!.ActorStaffId);
        shell.Setup.DeviceName = "Fixture till";
        shell.Setup.IsMainTill = true;
        await shell.CompleteSetupAsync();
        Assert.Equal(ShellScreen.Login, shell.Route.Screen);
        Assert.Equal(DeviceId, DeviceIdentityStore.GetRequired(app.Database).DeviceId);
        Assert.Equal("D2", db.Devices.Single(row => row.Id == DeviceId).BillPrefix);
        Assert.True(db.Devices.Single(row => row.Id == DeviceId).IsMainTillPc);
        Assert.Equal(actor, db.Outbox.Single().ActorStaffId);
    }

    [Fact]
    public async Task BIL20_D13_P2_OwnerSignsInOnSecondBranch()
    {
        var actor = Guid.NewGuid(); var second = Guid.NewGuid();
        using var api = new SetupHandler(actor, Guid.NewGuid(), second) { SubjectMatches = true, TwoBranches = true };
        using var http = new HttpClient(api);
        await using var app = await ComposeAsync(new FakeHeartbeat(), new FakeTimer(), actor, centralHttp: http, licenses: new FakeLicenses());
        var hardware = app.CreateCheckoutHardware(_ => false, null, () => false, () => false, (_, _, _, _) => { }, new TestOutput());
        var shell = new ShellViewModel(app, staff => new(app, staff, hardware)) { Email = "fixture@example.test" };
        await shell.SignInForSetupAsync("fixture-password");
        await shell.SelectSetupBranchAsync(second);
        shell.Setup!.DeviceName = "Second";
        await shell.CompleteSetupAsync();
        Assert.Equal(second, app.Device!.BranchId);
        shell.SelectedStaff = Assert.Single(shell.Staff);
        await shell.AuthenticateAsync("fixture-password", true);
        Assert.NotNull(shell.Till);
        Assert.Empty(hardware.Receipts.Recent(actor));
        using var db = new SalonDbContext(app.Database.CreateContextOptions<SalonDbContext>());
        db.Entry(db.Staff.Single()).Property(x => x.LeftOn).CurrentValue = new DateOnly(2026, 6, 1);
        db.SaveChanges();
        await shell.RefreshAsync();
        Assert.Empty(shell.Staff);
    }

    [Theory]
    [InlineData(LicenseState.Active, true, true)]
    [InlineData(LicenseState.DueSoon, true, true)]
    [InlineData(LicenseState.Grace, true, false)]
    [InlineData(LicenseState.ReadOnly, true, false)]
    [InlineData(LicenseState.Locked, false, false)]
    public async Task LIC03_BIL20_SavedActions(LicenseState state, bool saved, bool writable)
    {
        var actor = Guid.NewGuid(); var branch = Guid.NewGuid();
        var licenses = new FakeLicenses();
        using var api = new SetupHandler(actor, Guid.NewGuid(), branch) { SubjectMatches = true };
        using var http = new HttpClient(api);
        await using var app = await ComposeAsync(new FakeHeartbeat(), new FakeTimer(), actor, centralHttp: http, licenses: licenses);
        var shell = new ShellViewModel(app, _ => throw new InvalidOperationException()) { Email = "fixture@example.test" };
        await shell.SignInForSetupAsync("fixture-password");
        shell.Setup!.DeviceName = "Till";
        await shell.CompleteSetupAsync();
        using var db = new SalonDbContext(app.Database.CreateContextOptions<SalonDbContext>());
        db.Services.Add(new(Guid.NewGuid(), null, "Cut", 100m, 30, true, "local", null, Now, Now));
        db.SaveChanges();
        var hardware = app.CreateCheckoutHardware(_ => true, null, () => true, () => true,
            (actions, id, staff, thermal) => actions.Print(id, staff, new TestOutput(), thermal), new TestOutput());
        var view = new CheckoutScreenViewModel(app, Assert.Single(shell.Staff), hardware);
        await view.LoadAsync();
        view.SelectedItem = Assert.Single(view.Items);
        view.Add.Execute(null);
        view.Line = Assert.Single(view.Lines);
        view.Helper = Assert.Single(view.Helpers);
        view.Assign.Execute(null);
        view.CustomerName = "Guest"; view.CustomerPhone = "03001234567"; view.CreateCustomer.Execute(null);
        view.PaymentAmount = "100"; view.AddPayment.Execute(null);
        view.Shortcuts.Save.Execute(null);
        Assert.True(view.IsSaved, view.Message);
        var bill = db.Bills.Single().Id;
        licenses.Current = new(state, state, false, false, state < LicenseState.ReadOnly, state < LicenseState.ReadOnly, null);
        view.Refresh();
        Assert.Equal(writable, view.Writable);
        Assert.Equal((saved, saved, saved), (view.ShowPrint, view.ShowThermal, view.ShowShare));
        view.Recent.Load.Execute(null);
        if (saved) view.Recent.Selected = Assert.Single(view.Recent.Bills);
        else Assert.Empty(view.Recent.Bills);
        Assert.Equal((saved, saved, writable), (view.Recent.ShowPrint, view.Recent.ShowShare, view.Recent.ShowDirectVoid));
        view.Print.Execute(null);
        view.Recent.WhatsApp.Execute(null);
        Assert.Equal(saved ? 2 : 0, db.BillShares.Count());
        Assert.Equal(saved ? 2 : 0, db.Outbox.Count(row => row.Table == "bill_shares" && row.Status == "pending"));
        if (!writable) await Assert.ThrowsAsync<CheckoutSaveException>(() => hardware.Receipts.VoidAsync(bill, actor, "error"));
        if (!saved) Assert.Throws<CheckoutSaveException>(() => hardware.Receipts.Recent(actor));
        if (writable)
        {
            view.Recent.RequestVoid.Execute(null);
            view.Recent.ConfirmReason = "error";
            await view.Recent.ConfirmAsync("");
            Assert.False(view.ShowShare);
            Assert.False(view.Recent.ShowShare);
            Assert.True(view.Recent.ShowPrint);
        }
    }

    private sealed class TestOutput : IBillLinkLauncher, Salon.Services.Checkout.IReceiptPrinter
    {
        public void Open(string uri) => Assert.StartsWith("https://wa.me/", uri);
        public void Print(IReadOnlyList<string> lines) => Assert.NotEmpty(lines);
    }

    private sealed class SetupHandler(Guid actor, Guid authUser, Guid branch) : HttpMessageHandler
    {
        public bool TwoBranches { get; init; }
        private readonly Guid _first = Guid.NewGuid();
        public bool SubjectMatches { get; set; }
        public string Role { get; set; } = "owner";
        private readonly Guid _otherSubject = Guid.NewGuid();
        private readonly JsonSerializerOptions _json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            var access = TestJwt.ForSubject(SubjectMatches ? authUser : _otherSubject, "setup");
            Assert.Equal("anon", request.Headers.GetValues("apikey").Single());
            if (path != "/auth/v1/token")
            {
                Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
                Assert.Equal(access, request.Headers.Authorization?.Parameter);
            }
            object rows = path switch
            {
                "/auth/v1/token" => new { access_token = access, refresh_token = "fake-setup-refresh" },
                "/rest/v1/staff" => new[] { new Staff(actor, authUser, "Fixture owner", Role, null, null,
                    DateOnly.FromDateTime(Now.UtcDateTime), null, true, Now, Now) },
                "/rest/v1/branches" when TwoBranches => new[] { new Branch(_first, "First", null, null, true, Now, Now),
                    new Branch(branch, "Second", null, null, true, Now, Now) },
                "/rest/v1/branches" => new[] { new Branch(branch, "Fixture branch", null, null, true, Now, Now) },
                "/rest/v1/staff_branches" => new[] { new StaffBranch(actor, TwoBranches ? _first : branch) },
                "/rest/v1/devices" => new[] { new Device(Guid.NewGuid(), Guid.NewGuid(), "Other branch till", "D1",
                    "windows", true, false, Now, Now) },
                _ => throw new InvalidOperationException("Unexpected setup request"),
            };
            if (!SubjectMatches && path == "/rest/v1/staff")
                Assert.NotNull(request.Headers.Authorization?.Parameter);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(rows, _json), Encoding.UTF8, "application/json"),
            });
        }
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

    [Fact(DisplayName = "SYN-01 R5R-4: composition pulls at startup and pushes after a local write commits")]
    public async Task SYN01_R5R_4_Composition_PullsAtStartupAndPushesAfterLocalWrite()
    {
        var push = new FakePush(); var pull = new FakePull();
        var pushTimer = new FakeTimer(); var pullTimer = new FakeTimer();
        await using var composition = await ComposeAsync(new FakeHeartbeat(), new FakeTimer(), Guid.NewGuid(),
            outbox: push, pull: pull, licenses: new FakeLicenses(), sync: SyncOptions(pushTimer, pullTimer));
        composition.Start();
        await Until(() => pull.Calls >= 1 && push.Calls >= 1);
        var before = push.Calls;
        var branch = new Branch(Guid.NewGuid(), "Sync Loop Branch", null, null, true, Now, Now);
        using (var session = LocalWriteSession.Begin(composition.Database, Guid.NewGuid()))
        {
            session.Add(branch, "branches", "insert", branch.Id);
            session.Commit();
        }
        await Until(() => push.Calls > before);
    }

    [Fact(DisplayName = "SYN-01 R5R-4: a local write transaction blocks sync until it closes")]
    public async Task SYN01_R5R_4_LocalWriteTransaction_BlocksSyncUntilClosed()
    {
        var push = new FakePush(); var pull = new FakePull();
        var pushTimer = new FakeTimer(); var pullTimer = new FakeTimer();
        await using var composition = await ComposeAsync(new FakeHeartbeat(), new FakeTimer(), Guid.NewGuid(),
            outbox: push, pull: pull, licenses: new FakeLicenses(), sync: SyncOptions(pushTimer, pullTimer));
        composition.Start();
        await Until(() => pushTimer.WaitCalls >= 1 && pullTimer.WaitCalls >= 1);
        var pushBefore = push.Calls;
        var pullBefore = pull.Calls;
        var session = LocalWriteSession.Begin(composition.Database, Guid.NewGuid());
        try
        {
            composition.Sync!.RequestPush();
            composition.Sync!.RequestPull();
            await Task.Delay(100);
            Assert.Equal(pushBefore, push.Calls);
            Assert.Equal(pullBefore, pull.Calls);
        }
        finally { session.Dispose(); }
        await Until(() => push.Calls > pushBefore && pull.Calls > pullBefore);
    }

    [Fact(DisplayName = "SYN-01 R5R-4: a writer interrupts an in-flight sync and never overlaps it")]
    public async Task SYN01_R5R_4_WriterInterruptsSync()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var push = new FakePush
        {
            OnPush = async cancellationToken =>
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
        };
        var pull = new FakePull();
        var pushTimer = new FakeTimer(); var pullTimer = new FakeTimer();
        await using var composition = await ComposeAsync(new FakeHeartbeat(), new FakeTimer(), Guid.NewGuid(),
            outbox: push, pull: pull, licenses: new FakeLicenses(), sync: SyncOptions(pushTimer, pullTimer));
        composition.Start();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));

        var writer = Task.Run(() =>
        {
            using var transaction = composition.Database.BeginWriteTransaction();
            transaction.Commit();
        });
        await writer.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(writer.IsCompletedSuccessfully);
        Assert.Equal(1, push.ResetCalls);
    }

    [Fact(DisplayName = "SYN-03 R5R-4: repeated Start and requests still have exactly one push loop")]
    public async Task SYN03_R5R_4_SinglePushLoop()
    {
        var push = new FakePush(); var pull = new FakePull();
        var pushTimer = new FakeTimer(); var pullTimer = new FakeTimer();
        await using var composition = await ComposeAsync(new FakeHeartbeat(), new FakeTimer(), Guid.NewGuid(),
            outbox: push, pull: pull, licenses: new FakeLicenses(), sync: SyncOptions(pushTimer, pullTimer));
        composition.Start();
        await Until(() => pushTimer.WaitCalls >= 1);
        Assert.Equal(1, push.Calls);
        Assert.Equal(1, pushTimer.WaitCalls);
        var before = push.Calls;
        composition.Start();
        composition.Sync!.RequestPush();
        await Until(() => push.Calls == before + 1);
        await Task.Delay(100);
        Assert.Equal(before + 1, push.Calls);
    }

    [Fact(DisplayName = "SYN-03 R5R-4: repeated Start and requests still have exactly one pull loop")]
    public async Task SYN03_R5R_4_SinglePullLoop()
    {
        var push = new FakePush(); var pull = new FakePull();
        var pushTimer = new FakeTimer(); var pullTimer = new FakeTimer();
        await using var composition = await ComposeAsync(new FakeHeartbeat(), new FakeTimer(), Guid.NewGuid(),
            outbox: push, pull: pull, licenses: new FakeLicenses(), sync: SyncOptions(pushTimer, pullTimer));
        composition.Start();
        await Until(() => pullTimer.WaitCalls >= 1);
        Assert.Equal(1, pull.Calls);
        Assert.Equal(1, pullTimer.WaitCalls);
        var before = pull.Calls;
        composition.Start();
        composition.Sync!.RequestPull();
        await Until(() => pull.Calls == before + 1);
        await Task.Delay(100);
        Assert.Equal(before + 1, pull.Calls);
    }

    [Fact(DisplayName = "SYN-05 R5R-4: failed push and pull cycles back off before retrying")]
    public async Task SYN05_R5R_4_Failures_BackOff()
    {
        var push = new FakePush { Fail = true };
        var pull = new FakePull { FailureKind = SyncFailureKind.Network };
        var pushTimer = new FakeTimer(); var pullTimer = new FakeTimer();
        await using var composition = await ComposeAsync(new FakeHeartbeat(), new FakeTimer(), Guid.NewGuid(),
            outbox: push, pull: pull, licenses: new FakeLicenses(), sync: SyncOptions(pushTimer, pullTimer));
        composition.Start();
        await Until(() => pushTimer.Delays.Count >= 1 && pullTimer.Delays.Count >= 1);
        Assert.InRange(pushTimer.Delays[0], TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3));
        Assert.InRange(pullTimer.Delays[0], TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3));
    }

    [Theory(DisplayName = "LIC-05 R5R-4: sync pauses while the licence forbids writes and resumes after refresh")]
    [InlineData(LicenseState.ReadOnly)]
    [InlineData(LicenseState.Grace)]
    public async Task LIC05_R5R_4_LicenseWritePause(LicenseState state)
    {
        var push = new FakePush(); var pull = new FakePull();
        var licenses = new FakeLicenses { Current = state == LicenseState.ReadOnly ? FakeLicenses.ReadOnly :
            FakeLicenses.Active with { ComputedState = state, EffectiveState = state } };
        var pushTimer = new FakeTimer(); var pullTimer = new FakeTimer();
        await using var composition = await ComposeAsync(new FakeHeartbeat(), new FakeTimer(), Guid.NewGuid(),
            outbox: push, pull: pull, licenses: licenses, sync: SyncOptions(pushTimer, pullTimer));
        composition.Start();
        await Until(() => pushTimer.WaitCalls >= 1 && pullTimer.WaitCalls >= 1);
        Assert.Equal(0, push.Calls);
        Assert.Equal(0, pull.Calls);
        licenses.Current = FakeLicenses.Active;
        composition.Sync!.RequestPush();
        composition.Sync!.RequestPull();
        await Until(() => push.Calls >= 1 && pull.Calls >= 1);
    }

    [Fact(DisplayName = "LIC-05 R5R-4: a successful heartbeat resumes licence-paused workers")]
    public async Task LIC05_R5R_4_HeartbeatResumesWorkers()
    {
        var push = new FakePush { LicensePaused = true };
        var pull = new FakePull { LicensePaused = true };
        var pushTimer = new FakeTimer(); var pullTimer = new FakeTimer();
        await using var composition = await ComposeAsync(new FakeHeartbeat(), new FakeTimer(), Guid.NewGuid(),
            outbox: push, pull: pull, licenses: new FakeLicenses(), sync: SyncOptions(pushTimer, pullTimer));
        composition.Start();
        await Until(() => !push.LicensePaused && !pull.LicensePaused);
    }

    [Fact(DisplayName = "SYN-03 R5R-4: dispose during an in-flight push resets inflight rows")]
    public async Task SYN03_R5R_4_DisposeDuringPush_ResetsInflight()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var push = new FakePush
        {
            OnPush = async cancellationToken =>
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
        };
        var pull = new FakePull();
        var pushTimer = new FakeTimer(); var pullTimer = new FakeTimer();
        var composition = await ComposeAsync(new FakeHeartbeat(), new FakeTimer(), Guid.NewGuid(),
            outbox: push, pull: pull, licenses: new FakeLicenses(), sync: SyncOptions(pushTimer, pullTimer));
        composition.Start();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await composition.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(1, push.ResetCalls);
    }

    [Fact(DisplayName = "SYN-03 R5R-4: dispose and a waiting writer cannot race the inflight reset")]
    public async Task SYN03_R5R_4_DisposeWithWaitingWriter_ResetsBeforeRelease()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writerAcquired = false;
        var resetSawWriterAcquired = false;
        var push = new FakePush
        {
            OnPush = async cancellationToken =>
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            },
            OnReset = () =>
            {
                Thread.Sleep(50);
                resetSawWriterAcquired = Volatile.Read(ref writerAcquired);
            }
        };
        var pull = new FakePull();
        var pushTimer = new FakeTimer(); var pullTimer = new FakeTimer();
        var composition = await ComposeAsync(new FakeHeartbeat(), new FakeTimer(), Guid.NewGuid(),
            outbox: push, pull: pull, licenses: new FakeLicenses(), sync: SyncOptions(pushTimer, pullTimer));
        composition.Start();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var writer = Task.Run(() =>
        {
            using var transaction = composition.Database.BeginWriteTransaction();
            Volatile.Write(ref writerAcquired, true);
            transaction.Commit();
        });
        await composition.Sync!.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        await writer.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(1, push.ResetCalls);
        Assert.False(resetSawWriterAcquired);
        await composition.DisposeAsync();
    }

    [Fact(DisplayName = "SYN-01 R5R-4: a writer invoked from inside sync fails fast instead of deadlocking")]
    public async Task SYN01_R5R_4_WriterInsideSync_FailsFast()
    {
        var push = new FakePush();
        var pull = new FakePull();
        var pushTimer = new FakeTimer(); var pullTimer = new FakeTimer();
        AppComposition? composition = null;
        var error = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        push.OnPush = _ =>
        {
            try
            {
                using var transaction = composition!.Database.BeginWriteTransaction();
            }
            catch (Exception exception)
            {
                error.TrySetResult(exception);
            }
            return Task.CompletedTask;
        };
        composition = await ComposeAsync(new FakeHeartbeat(), new FakeTimer(), Guid.NewGuid(),
            outbox: push, pull: pull, licenses: new FakeLicenses(), sync: SyncOptions(pushTimer, pullTimer));
        await using (composition)
        {
            composition.Start();
            var thrown = await error.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.IsType<InvalidOperationException>(thrown);
        }
    }

    [Fact(DisplayName = "SYN-03 R5R-4: dispose cancels both loops and no push runs afterwards")]
    public async Task SYN03_R5R_4_Dispose_StopsLoops()
    {
        var push = new FakePush(); var pull = new FakePull();
        var pushTimer = new FakeTimer(); var pullTimer = new FakeTimer();
        var composition = await ComposeAsync(new FakeHeartbeat(), new FakeTimer(), Guid.NewGuid(),
            outbox: push, pull: pull, licenses: new FakeLicenses(), sync: SyncOptions(pushTimer, pullTimer));
        composition.Start();
        await Until(() => pushTimer.WaitCalls >= 1 && pullTimer.WaitCalls >= 1);
        await composition.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        var after = push.Calls;
        composition.Sync!.RequestPush();
        await Task.Delay(100);
        Assert.Equal(after, push.Calls);
        Assert.True(pushTimer.Cancelled && pullTimer.Cancelled);
    }

    [Fact(DisplayName = "LIC-06 R5R-4: activation after Start starts sync without a restart")]
    public async Task LIC06_R5R_4_ActivationAfterStart_StartsSync()
    {
        var push = new FakePush(); var pull = new FakePull();
        var pushTimer = new FakeTimer(); var pullTimer = new FakeTimer();
        var token = LicenseStateMachineTests.ValidToken(issuedAt: Now.AddDays(-1),
            salon: SalonId.ToString(), device: DeviceId.ToString(), displayName: "Salon");
        var body = JsonSerializer.Serialize(new
        {
            salon_id = SalonId.ToString(),
            salon_url = "http://127.0.0.1:3001",
            anon_key = "anon",
            branding = new { display_name = "Salon", logo_url = (string?)null },
            features = new Dictionary<string, bool> { ["barcode"] = true },
            token,
            device_id = DeviceId.ToString()
        });
        using var http = new HttpClient(new ActivationHandler(body)) { BaseAddress = new Uri("http://localhost/") };
        await using var composition = await ComposeAsync(new FakeHeartbeat(), new FakeTimer(), Guid.NewGuid(),
            withActivation: false, outbox: push, pull: pull, licenses: new FakeLicenses(),
            sync: SyncOptions(pushTimer, pullTimer), centralHttp: http);
        composition.Start();
        await composition.ActivateAsync("ABCDE-12345", "Front PC");
        await Until(() => push.Calls >= 1 && pull.Calls >= 1);

        var firstSync = composition.Sync;
        await composition.ActivateAsync("ABCDE-12345", "Front PC");
        Assert.NotSame(firstSync, composition.Sync);
        await Until(() => push.Calls >= 2);
        var before = push.Calls;
        firstSync!.RequestPush();
        await Task.Delay(100);
        Assert.Equal(before, push.Calls);
    }

    private static SyncLoopOptions SyncOptions(FakeTimer pushTimer, FakeTimer pullTimer) => new()
    {
        PushTimer = pushTimer,
        PullTimer = pullTimer,
        Random = new Random(0),
    };

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Condition was not met within 5 seconds.");
            await Task.Delay(10);
        }
    }

    private async Task<AppComposition> ComposeAsync(FakeHeartbeat heartbeat, FakeTimer timer,
        Guid actor, bool withActivation = true, IOutboxPushRunner? outbox = null,
        IPullRunner? pull = null, IIdleLicenseStateProvider? licenses = null,
        SyncLoopOptions? sync = null, HttpClient? centralHttp = null)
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
            CentralHttp = centralHttp ?? new HttpClient(),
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
            OutboxRunner = outbox,
            PullRunner = pull,
            LicenseProvider = licenses,
            Sync = sync,
        });
        await composition.InitializeAsync();
        return composition;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private sealed class FakePush : IOutboxPushRunner
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public bool Fail { get; set; }
        public bool LicensePaused { get; set; }
        public int ResetCalls { get; private set; }
        public Func<CancellationToken, Task>? OnPush { get; set; }
        public Action? OnReset { get; set; }
        public void ResumeLicenseAfterTokenRefresh() => LicensePaused = false;
        public void ResetInflightAfterInterruption()
        {
            OnReset?.Invoke();
            ResetCalls++;
        }
        public async Task<int> PushPendingAsync(CancellationToken cancellationToken = default)
        {
            if (LicensePaused) return 0;
            Interlocked.Increment(ref _calls);
            if (OnPush is not null) { await OnPush(cancellationToken); return 0; }
            if (Fail) throw new InvalidOperationException("test-only push failure");
            return 0;
        }
    }

    private sealed class FakePull : IPullRunner
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public SyncFailureKind? FailureKind { get; set; }
        public bool LicensePaused { get; set; }
        public void ResumeLicenseAfterTokenRefresh() => LicensePaused = false;
        public Task<PullResult> PullAsync(CancellationToken cancellationToken = default)
        {
            if (LicensePaused) return Task.FromResult(new PullResult(0, 0));
            Interlocked.Increment(ref _calls);
            return Task.FromResult(new PullResult(0, 0));
        }
    }

    private sealed class FakeLicenses : IIdleLicenseStateProvider
    {
        public static LicenseStateResult Active { get; } = new(
            LicenseState.Active, LicenseState.Active, false, false, true, true, null);
        public static LicenseStateResult ReadOnly { get; } = new(
            LicenseState.ReadOnly, LicenseState.ReadOnly, false, false, false, false, null);
        public LicenseStateResult? Current { get; set; } = Active;
        public void BillOpened() { }
        public Task<LicenseStateResult> RefreshAsync(CancellationToken cancellationToken) => Task.FromResult(Current!);
        public Task<LicenseStateResult> BillFinishedAndQueuedAsync(CancellationToken cancellationToken) => Task.FromResult(Current!);
    }

    private sealed class ActivationHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            return Task.FromResult(response);
        }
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
        private readonly object _sync = new();
        private readonly List<TimeSpan> _delays = [];
        private int _waitCalls;
        public TaskCompletionSource FirstWait { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Cancelled { get; private set; }
        public int WaitCalls => Volatile.Read(ref _waitCalls);
        public IReadOnlyList<TimeSpan> Delays { get { lock (_sync) return _delays.ToArray(); } }
        public async Task WaitAsync(TimeSpan delay, CancellationToken cancellationToken)
        {
            lock (_sync) _delays.Add(delay);
            Interlocked.Increment(ref _waitCalls);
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