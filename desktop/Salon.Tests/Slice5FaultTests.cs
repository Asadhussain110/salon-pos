using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Salon.Core;
using Salon.Data;
using Salon.Services.Activation;
using Salon.Services.Auth;
using Salon.Services.Licensing;
using Salon.Services.Setup;
using Salon.Sync;

namespace Salon.Tests;

[CollectionDefinition("Slice 5 security", DisableParallelization = true)]
public sealed class Slice5SecurityCollection;

[Collection("Slice 5 security")]
public sealed class Slice5FaultTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "SalonPos56", Guid.NewGuid().ToString("N"));

    [Theory(DisplayName = "LIC-02 SEC-03: tampered or truncated stored token fails closed offline")]
    [InlineData("tamper")]
    [InlineData("truncate")]
    public async Task LIC02_StoredToken_TamperOrTruncate_FailsClosed(string kind)
    {
        var token = Token();
        var parts = token.Split('.');
        token = kind == "tamper"
            ? parts[0] + "." + parts[1][..^1] + (parts[1][^1] == 'A' ? "B" : "A")
            : token[..(token.Length / 2)];
        var max = new DpapiMaxSeenUtcStore(Path.Combine(Dir("token-" + kind), "clock.dpapi"), new Xor());
        await max.InitializeAsync(Now, default);
        var provider = new StoredLicenseStateProvider(new MemoryActivation(State(token)), max,
            LicenseStateMachineTests.Keys(), new FixedTimeProvider(Now));
        var error = await Assert.ThrowsAsync<LicenseStateException>(() => provider.GetAsync());
        Assert.DoesNotContain(token, error.ToString());
    }

    [Fact(DisplayName = "LIC-06: clock moved back blocks checkout")]
    public async Task LIC06_ClockMovedBack_BlocksCheckout()
    {
        var max = new DpapiMaxSeenUtcStore(Path.Combine(Dir("rollback"), "clock.dpapi"), new Xor());
        await max.InitializeAsync(Now, default);
        var clock = new FixedTimeProvider(Now.AddHours(2));
        var provider = new StoredLicenseStateProvider(new MemoryActivation(State(Token())), max,
            LicenseStateMachineTests.Keys(), clock);
        Assert.True((await provider.GetAsync()).IsCheckoutAllowed);
        clock.Now = Now.AddMinutes(54);
        var state = await provider.GetAsync();
        Assert.True(state.IsClockRollback);
        Assert.False(state.IsCheckoutAllowed);
        Assert.False(state.IsNewBusinessWriteAllowed);
        Assert.Equal("Fix the PC date/time", state.ClockMessage);
    }

    [Fact(DisplayName = "LIC-10: revoked device heartbeat is refused and the offline app reaches locked")]
    public async Task LIC10_RevokedHeartbeat_AppReachesLocked()
    {
        var token = Token();
        var store = new MemoryActivation(State(token));
        var client = new HeartbeatClient(new HttpClient(new StubHandler("", HttpStatusCode.Unauthorized))
        { BaseAddress = new Uri("http://localhost/") }, store, LicenseStateMachineTests.Keys(),
            new FixedTimeProvider(Now), "1.2.3");
        var error = await Assert.ThrowsAsync<HeartbeatException>(() =>
            client.SendAsync(new HeartbeatHealth(0, 0, 1, null, null), default));
        Assert.Equal(0, store.SaveCount);
        Assert.DoesNotContain(token, error.ToString());
        var max = new DpapiMaxSeenUtcStore(Path.Combine(Dir("revoked"), "clock.dpapi"), new Xor());
        await max.InitializeAsync(Now, default);
        var provider = new StoredLicenseStateProvider(store, max, LicenseStateMachineTests.Keys(),
            new FixedTimeProvider(Now.AddDays(44)));
        var state = await provider.GetAsync();
        Assert.Equal(LicenseState.Locked, state.EffectiveState);
        Assert.False(state.IsCheckoutAllowed);
    }

    [Fact(DisplayName = "SEC-03: consumed refresh token plus kill before save asks password once without a loop")]
    public async Task SEC03_ConsumedRefreshThenKill_PasswordOnceNoLoop()
    {
        var dir = Dir("refresh");
        var hook = new FaultHook();
        var store = new DpapiRefreshTokenStore(dir, new Xor(), hook);
        var handler = new AuthStub();
        var actor = Guid.NewGuid();
        var first = Provider(handler, store);
        await first.SignInAsync(actor, "a@b.test", "pw", default);
        handler.RefreshResponder = (number, _) => number == 1
            ? AuthStub.Json("access-2", "refresh-2")
            : new HttpResponseMessage(HttpStatusCode.BadRequest);
        hook.Step = RefreshSaveStep.Rename;
        Assert.Null(await first.RefreshSessionAsync(actor, default));
        hook.Step = null;
        Assert.Equal("password-refresh-1", await store.LoadAsync(actor, default));
        var restarted = Provider(handler, store); // app killed: new process memory, same durable file
        Assert.Null(await restarted.GetSessionAsync(actor, default));
        Assert.True(restarted.NeedsPasswordSignIn(actor));
        Assert.Null(await restarted.GetSessionAsync(actor, default));
        Assert.Equal(2, handler.RefreshCalls);
        Assert.NotNull(await restarted.SignInAsync(actor, "a@b.test", "new pw", default));
        Assert.False(restarted.NeedsPasswordSignIn(actor));
    }

    [Fact(DisplayName = "D10: restore onto a new PC registers a new device/prefix and keeps restored outbox device_id")]
    public async Task D10_RestoreNewPc_NewDevicePrefix_OutboxKeepsOriginalDeviceId()
    {
        var oldDir = Dir("old-pc");
        var newDir = Dir("new-pc");
        var oldDb = Path.Combine(oldDir, "salon.db");
        var oldKey = Path.Combine(oldDir, "salon.key");
        var branch = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var oldDevice = Guid.NewGuid();
        var customer = new Customer(Guid.NewGuid(), "03001234567", "Restored", null, null, null,
            true, null, true, oldDevice, actor, Now, Now);
        using (var db = LocalDatabase.Open(oldDb, oldKey, new Xor()))
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            context.Branches.Add(new Branch(branch, "Main", null, null, true, Now, Now));
            context.Staff.Add(new Staff(actor, null, "Owner", "owner", null, null,
                new DateOnly(2026, 1, 1), null, true, Now, Now));
            context.Devices.Add(new Device(oldDevice, branch, "Old PC", "D1", "windows", true, false, Now, Now));
            context.Customers.Add(customer);
            context.Outbox.Add(OutboxMessage.Create("customers", "insert", customer.Id,
                OutboxPayload.Serialize(customer), actor));
            context.SaveChanges();
        }
        var restoredDb = Path.Combine(newDir, "salon.db");
        var restoredKey = Path.Combine(newDir, "salon.key");
        File.Copy(oldDb, restoredDb);
        File.Copy(oldKey, restoredKey);
        using var restored = LocalDatabase.Open(restoredDb, restoredKey, new Xor());
        var central = Guid.NewGuid();
        var service = new FinishSetupService(restored, new FakeActivation(central), actor, new FixedTimeProvider(Now));
        Assert.Equal("D2", await service.SuggestPrefixAsync(branch, default));
        var result = await service.CompleteAsync(branch, "New PC", false, default);
        Assert.Equal(central, result.DeviceId);
        Assert.Equal("D2", result.BillPrefix);
        Assert.NotEqual(oldDevice, result.DeviceId);
        using var check = new SalonDbContext(restored.CreateContextOptions<SalonDbContext>());
        Assert.Contains($"\"device_id\":\"{oldDevice}\"",
            check.Outbox.Single(row => row.RecordId == customer.Id).Payload);
        Assert.Equal(oldDevice, check.Devices.Single(device => device.Id == oldDevice).Id);
        Assert.Equal(central, check.Devices.Single(device => device.Id == central).Id);
        Assert.Equal(new DeviceIdentity(central, branch, "D2"), DeviceIdentityStore.GetRequired(restored));
    }

    [Fact(DisplayName = "LIC-06 SEC-03: deleted max_seen fails closed through the stored license provider")]
    public async Task LIC06_MaxSeenDeleted_FailsClosed()
    {
        var path = Path.Combine(Dir("max-seen"), "clock.dpapi");
        var max = new DpapiMaxSeenUtcStore(path, new Xor());
        await max.InitializeAsync(Now, default);
        File.Delete(path);
        var provider = new StoredLicenseStateProvider(new MemoryActivation(State(Token())), max,
            LicenseStateMachineTests.Keys(), new FixedTimeProvider(Now));
        var error = await Assert.ThrowsAsync<LicenseStateException>(() => provider.GetAsync());
        Assert.DoesNotContain(path, error.ToString());
        Assert.DoesNotContain("max_seen", error.ToString());
    }

    [Fact(DisplayName = "LIC-03 R5-2: a freshly activated PC evaluates licence without throwing")]
    public async Task LIC03_R5_2_FreshActivation_FirstEvaluationRepairsMaxSeen()
    {
        var path = Path.Combine(Dir("fresh-max"), "clock.dpapi");
        var max = new DpapiMaxSeenUtcStore(path, new Xor());
        var provider = new StoredLicenseStateProvider(new MemoryActivation(State(Token())), max,
            LicenseStateMachineTests.Keys(), new FixedTimeProvider(Now));
        var state = await provider.GetAsync();
        Assert.Equal(LicenseState.Active, state.EffectiveState);
        Assert.True(File.Exists(path));
    }

    [Fact(DisplayName = "LIC-06 R5-2: deleting max_seen after the first evaluation still fails closed")]
    public async Task LIC06_R5_2_MaxSeenDeletedAfterFirstEvaluation_FailsClosed()
    {
        var path = Path.Combine(Dir("fresh-max-delete"), "clock.dpapi");
        var max = new DpapiMaxSeenUtcStore(path, new Xor());
        var provider = new StoredLicenseStateProvider(new MemoryActivation(State(Token())), max,
            LicenseStateMachineTests.Keys(), new FixedTimeProvider(Now));
        await provider.GetAsync();
        File.Delete(path);
        await Assert.ThrowsAsync<LicenseStateException>(() => provider.GetAsync());
    }

    [Fact(DisplayName = "SEC-03 SEC-04: two PCs keep two actors' sessions isolated")]
    public async Task SEC03_TwoPcsTwoActors_SessionsIsolated()
    {
        var pc1 = Dir("pc1");
        var pc2 = Dir("pc2");
        var store1 = new DpapiRefreshTokenStore(pc1, new Xor());
        var store2 = new DpapiRefreshTokenStore(pc2, new Xor());
        var handler1 = new AuthStub();
        var handler2 = new AuthStub();
        var first = Provider(handler1, store1);
        var second = Provider(handler2, store2);
        var owner = Guid.NewGuid();
        var helper = Guid.NewGuid();
        await first.SignInAsync(owner, "owner@example.test", "pw1", default);
        await second.SignInAsync(helper, "helper@example.test", "pw2", default);
        Assert.Null(await store1.LoadAsync(helper, default));
        Assert.Null(await store2.LoadAsync(owner, default));
        Assert.Null(await second.GetSessionAsync(owner, default));
        var sync1 = new SyncDownSessionProvider(first, [new SyncDownActor(owner, "owner")]);
        var sync2 = new SyncDownSessionProvider(second, [new SyncDownActor(helper, "helper")]);
        Assert.Equal(owner, (await sync1.GetSyncDownSessionAsync(default))!.ActorStaffId);
        Assert.Equal(helper, (await sync2.GetSyncDownSessionAsync(default))!.ActorStaffId);
        var before = await store2.LoadAsync(helper, default);
        Assert.NotNull(await first.RefreshSessionAsync(owner, default));
        Assert.Equal(before, await store2.LoadAsync(helper, default));
    }

    [Fact(DisplayName = "SEC-01 SEC-03: no token, key, PIN, password or fingerprint in captured logs or stored errors")]
    public async Task SEC01_NoSecretsInCapturedLogsOrStoredErrors()
    {
        using var capture = new ConsoleCapture();
        var token = Token();
        var raw = "raw-machine-guid-56";
        var code = "ABCDE-12345";
        var email = "secret@example.test";
        var password = "never-log-this";
        var pin = "246810";
        var durableValue = "refresh-secret-56";
        var activation = new MemoryActivation(State(token));
        var activationClient = new ActivationClient(new HttpClient(new StubHandler("{}", HttpStatusCode.Unauthorized))
        { BaseAddress = new Uri("http://localhost/") }, activation, new FakeIdentifier(raw),
            LicenseStateMachineTests.Keys(), new FixedTimeProvider(Now));
        var activationError = await Assert.ThrowsAsync<ActivationException>(() =>
            activationClient.ActivateAsync(code, "PC", default));
        var heartbeat = new HeartbeatClient(new HttpClient(new StubHandler("", HttpStatusCode.Unauthorized))
        { BaseAddress = new Uri("http://localhost/") }, new MemoryActivation(State(token)),
            LicenseStateMachineTests.Keys(), new FixedTimeProvider(Now), "1.2.3");
        var heartbeatError = await Assert.ThrowsAsync<HeartbeatException>(() =>
            heartbeat.SendAsync(new HeartbeatHealth(0, 0, 1, null, null), default));
        var authHandler = new AuthStub { FailPasswords = true };
        var auth = Provider(authHandler, new DpapiRefreshTokenStore(Dir("sec-auth"), new Xor()));
        var signInError = await Assert.ThrowsAsync<ActorSessionException>(() =>
            auth.SignInAsync(Guid.NewGuid(), email, password, default));
        var decision = StaffPinPolicy.Evaluate(Guid.NewGuid(), "helper", true, Guid.NewGuid(), "helper", pin);
        var refreshStore = new DpapiRefreshTokenStore(Dir("sec-store"), new Xor());
        var actor = Guid.NewGuid();
        await refreshStore.SaveAsync(actor, durableValue, default);
        var secrets = new[] { token, raw, code, email, password, pin, durableValue, "test-anon" };
        var rendered = string.Join("|", capture.Text, activationError.ToString(), heartbeatError.ToString(),
            signInError.ToString(), decision.ToString(), activation.Current!.ToString());
        AssertNoSecrets(rendered, secrets);
        AssertNoSecretBytes(Path.Combine(Dir("sec-store"), actor.ToString("N") + ".refresh"), secrets);
    }

    private string Dir(string name)
    {
        var path = Path.Combine(_dir, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static SalonAuthSessionProvider Provider(AuthStub handler, IRefreshTokenStore store) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://localhost:3001/") }, store, "test-anon",
            new FixedStaffAuthBinding());

    private static ActivationState State(string token) => new("https://salon.example", "test-anon",
        "Test Salon", null, new Dictionary<string, bool> { ["barcode"] = true }, token, "device-1");

    private static string Token() => LicenseStateMachineTests.ValidToken(
        issuedAt: Now.AddDays(-1), paidUntil: Now.AddDays(400),
        readOnlyAfter: Now.AddDays(410), lockAfter: Now.AddDays(420));

    private static void AssertNoSecrets(string text, IEnumerable<string> secrets)
    {
        foreach (var secret in secrets) Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
    }

    private static void AssertNoSecretBytes(string path, IEnumerable<string> secrets)
    {
        var bytes = File.ReadAllBytes(path);
        foreach (var secret in secrets)
            Assert.False(bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(secret)) >= 0, "secret found in " + path);
    }

    private sealed class MemoryActivation(ActivationState state) : IActivationStore
    {
        public ActivationState? Current { get; private set; } = state;
        public int SaveCount { get; private set; }
        public ValueTask SaveAsync(ActivationState state, CancellationToken ct) { Current = state; SaveCount++; return ValueTask.CompletedTask; }
        public ValueTask<ActivationState?> LoadAsync(CancellationToken ct) => ValueTask.FromResult(Current);
    }

    private sealed class FakeActivation(Guid deviceId) : IActivationStore
    {
        public ValueTask SaveAsync(ActivationState state, CancellationToken ct) => ValueTask.CompletedTask;
        public ValueTask<ActivationState?> LoadAsync(CancellationToken ct) => ValueTask.FromResult<ActivationState?>(
            new ActivationState("https://salon.example", "anon", "Salon", null,
                new Dictionary<string, bool>(), "token", deviceId.ToString()));
    }

    private sealed class StubHandler(string body, HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(status)
            { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }

    private sealed class AuthStub : HttpMessageHandler
    {
        private int _refresh;
        public Func<int, string, HttpResponseMessage> RefreshResponder { get; set; } = (_, _) => Json("refresh-access", "refresh-refresh");
        public bool FailPasswords { get; set; }
        public int RefreshCalls => _refresh;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            if (body.Contains("refresh_token"))
                return RefreshResponder(Interlocked.Increment(ref _refresh), body);
            return FailPasswords ? new HttpResponseMessage(HttpStatusCode.Unauthorized) : Json("password-access-1", "password-refresh-1");
        }
        public static HttpResponseMessage Json(string access, string refresh) => new(HttpStatusCode.OK)
        {
            Content = new StringContent($"{{\"access_token\":\"{TestJwt.For(access)}\",\"refresh_token\":\"{refresh}\"}}",
                Encoding.UTF8, "application/json")
        };
    }

    private sealed class FaultHook : IRefreshSaveHook
    {
        public RefreshSaveStep? Step { get; set; }
        public void Before(RefreshSaveStep step)
        {
            if (Step == step) throw new IOException("injected save fault");
        }
    }

    private sealed class FakeIdentifier(string raw) : IMachineIdentifierSource
    {
        public string Raw => raw;
        public string ReadRawIdentifier() => raw;
    }

    private sealed class ConsoleCapture : IDisposable
    {
        private readonly StringWriter _writer = new();
        private readonly TextWriter _out = Console.Out;
        private readonly TextWriter _error = Console.Error;
        public ConsoleCapture() { Console.SetOut(_writer); Console.SetError(_writer); }
        public string Text => _writer.ToString();
        public void Dispose() { Console.SetOut(_out); Console.SetError(_error); }
    }

    private sealed class Xor : ILocalKeyProtector
    {
        public byte[] Protect(byte[] plaintext) => plaintext.Select(value => (byte)(value ^ 0xa5)).ToArray();
        public byte[] Unprotect(byte[] protectedBytes) => protectedBytes.Select(value => (byte)(value ^ 0xa5)).ToArray();
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }
}
