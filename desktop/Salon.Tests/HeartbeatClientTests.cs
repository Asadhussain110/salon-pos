using System.Text;
using System.Text.Json;
using Salon.Core;
using Salon.Data;
using Salon.Services.Activation;
using Salon.Services.Licensing;

namespace Salon.Tests;

public sealed class HeartbeatClientTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 12, 0, 2, TimeSpan.Zero);
    private static readonly JsonDocument Vector = JsonDocument.Parse(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "TestVectors", "deno_license_token.json")));
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SalonPosTests", Guid.NewGuid().ToString("N"));

    [Fact(DisplayName = "LIC-06 D14 SEC-01: heartbeat sends counts only and persists verified Deno token")]
    public async Task LIC06_Heartbeat_PersistsVerifiedDenoResponse()
    {
        var original = DenoSalonToken(Now.AddDays(-1));
        var store = new MemoryStore(State(original, "Heartbeat Salon"));
        var handler = new StubHandler(Response(Token()));
        var client = Client(handler, store);
        var result = await client.SendAsync(new HeartbeatHealth(4, 3, 42.5, Now.AddHours(-11), "success"), CancellationToken.None);
        using var request = JsonDocument.Parse(handler.Body!);
        var root = request.RootElement;
        Assert.Equal(9, root.EnumerateObject().Count());
        Assert.Equal(original, root.GetProperty("token").GetString());
        Assert.Equal("1.2.3", root.GetProperty("app_version").GetString());
        Assert.Equal("windows", root.GetProperty("platform").GetString());
        Assert.Equal(4, root.GetProperty("pending_sync_count").GetInt32());
        Assert.Equal("2026-11-25T12:00:02.000000Z", root.GetProperty("local_clock").GetString());
        Assert.Equal(3, root.GetProperty("error_count_24h").GetInt32());
        Assert.Equal(42.5, root.GetProperty("local_db_size_mb").GetDouble());
        Assert.Equal("success", root.GetProperty("last_backup_status").GetString());
        Assert.Equal(Now.AddHours(-11), root.GetProperty("last_backup_at").GetDateTimeOffset());
        Assert.Equal(TimeSpan.FromSeconds(-2), result.ServerMinusLocal);
        Assert.Equal(1, store.SaveCount);
        Assert.NotEqual(original, store.Current!.Token);
        Assert.Equal(Token(), store.Current.Token);
        Assert.Equal("Heartbeat Salon", store.Current.DisplayName);
        Assert.DoesNotContain(Token(), result.ToString());
    }

    [Theory(DisplayName = "LIC-02 LIC-06 SEC-01: invalid heartbeat never replaces a good token")]
    [InlineData("forged")]
    [InlineData("wrong-device")]
    [InlineData("branding")]
    [InlineData("features")]
    [InlineData("state")]
    [InlineData("malformed")]
    [InlineData("http-401")]
    [InlineData("transport")]
    [InlineData("oversized")]
    public async Task LIC06_InvalidResponse_PreservesGoodActivation(string kind)
    {
        var original = State(Token(), "Heartbeat Salon");
        var store = new MemoryStore(original);
        var body = kind switch
        {
            "forged" => Response(ChangePlan(Token())),
            "wrong-device" => Response(LicenseStateMachineTests.ValidToken(), "Test Salon").Replace("\"state\":\"active\"", "\"state\":\"due_soon\""),
            "branding" => Response(Token(), "Other Salon"),
            "features" => Response(Token()).Replace("true", "false"),
            "state" => Response(Token()).Replace("active", "locked"),
            "malformed" => "{",
            "oversized" => new string(' ', 262145) + Response(Token()),
            _ => Response(Token())
        };
        var handler = new StubHandler(body, kind == "http-401" ? System.Net.HttpStatusCode.Unauthorized : System.Net.HttpStatusCode.OK, kind == "transport");
        var error = await Assert.ThrowsAsync<HeartbeatException>(() => Client(handler, store).SendAsync(Health(), CancellationToken.None));
        Assert.Same(original, store.Current);
        Assert.Equal(0, store.SaveCount);
        Assert.DoesNotContain(Token(), error.ToString());
        Assert.DoesNotContain("test-public-anon", error.ToString());
    }

    [Fact(DisplayName = "LIC-02 A52-1: a signed token for another salon cannot replace activation")]
    public async Task LIC02_WrongSalon_PreservesGoodActivation() => await ReplayRefused(
        LicenseStateMachineTests.ValidToken(issuedAt: Now.AddDays(-1)),
        LicenseStateMachineTests.ValidToken(issuedAt: Now, salon: "salon-B"));

    [Theory(DisplayName = "LIC-03 A52-2: older or equal-time active token cannot replay over suspension")]
    [InlineData(-2)]
    [InlineData(-1)]
    public async Task LIC03_OlderTokenReplay_PreservesSuspension(int issuedDays) => await ReplayRefused(
        LicenseStateMachineTests.ValidToken(issuedAt: Now.AddDays(-1), suspended: true),
        LicenseStateMachineTests.ValidToken(issuedAt: Now.AddDays(issuedDays)));

    [Fact(DisplayName = "LIC-02 R5R-1: heartbeat rejects a token future relative to the PC clock even when server time is fast")]
    public async Task LIC02_R5R_1_HeartbeatFutureRelativeToPcClock_Rejected()
    {
        var serverTime = Now.AddHours(1);
        var current = LicenseStateMachineTests.ValidToken(issuedAt: Now.AddDays(-1));
        var refreshed = LicenseStateMachineTests.ValidToken(issuedAt: Now.AddMinutes(6));
        var original = State(current, "Test Salon", "device-1");
        var store = new MemoryStore(original);
        var body = Response(refreshed, "Test Salon")
            .Replace("\"state\":\"active\"", "\"state\":\"due_soon\"")
            .Replace("2026-11-25T12:00:00.000Z",
                serverTime.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'"));
        var handler = new StubHandler(body);
        await Assert.ThrowsAsync<HeartbeatException>(() =>
            Client(handler, store).SendAsync(Health(), CancellationToken.None));
        Assert.Same(original, store.Current);
        Assert.Equal(0, store.SaveCount);
    }

    private async Task ReplayRefused(string current, string refreshed)
    {
        var original = State(current, "Test Salon", "device-1");
        var store = new MemoryStore(original);
        var handler = new StubHandler(Response(refreshed, "Test Salon").Replace("\"state\":\"active\"", "\"state\":\"due_soon\""));
        await Assert.ThrowsAsync<HeartbeatException>(() => Client(handler, store).SendAsync(Health(), CancellationToken.None));
        Assert.Same(original, store.Current);
        Assert.Equal(0, store.SaveCount);
    }

    [Theory(DisplayName = "LIC-02 R5R-1: heartbeat rejects issued_at beyond server-time skew and accepts the boundary")]
    [InlineData(5, true)]
    [InlineData(6, false)]
    public async Task LIC02_R5R_1_HeartbeatFutureIssuedAt_SkewBoundary(int minutes, bool accepted)
    {
        var serverTime = new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);
        var current = LicenseStateMachineTests.ValidToken(issuedAt: Now.AddDays(-1));
        var refreshed = LicenseStateMachineTests.ValidToken(issuedAt: serverTime.AddMinutes(minutes));
        var original = State(current, "Test Salon", "device-1");
        var store = new MemoryStore(original);
        var handler = new StubHandler(Response(refreshed, "Test Salon").Replace("\"state\":\"active\"", "\"state\":\"due_soon\""));
        if (accepted)
        {
            await Client(handler, store).SendAsync(Health(), CancellationToken.None);
            Assert.Equal(1, store.SaveCount);
        }
        else
        {
            await Assert.ThrowsAsync<HeartbeatException>(() =>
                Client(handler, store).SendAsync(Health(), CancellationToken.None));
            Assert.Same(original, store.Current);
            Assert.Equal(0, store.SaveCount);
        }
    }

    [Theory(DisplayName = "LIC-06 D14 A52-4: backup clock may not exceed server allowance")]
    [InlineData(-1440, true)]
    [InlineData(5, true)]
    [InlineData(6, false)]
    public async Task LIC06_BackupTimestamp_ValidatesFutureAllowance(int minutes, bool accepted)
    {
        var handler = new StubHandler(Response(Token()));
        var store = new MemoryStore(State(Token(), "Heartbeat Salon"));
        var send = Client(handler, store).SendAsync(new HeartbeatHealth(0, 0, 1, Now.AddMinutes(minutes), "success"), CancellationToken.None);
        if (accepted) await send;
        else await Assert.ThrowsAsync<HeartbeatException>(() => send);
        Assert.Equal(accepted ? 1 : 0, store.SaveCount);
        Assert.Equal(accepted, handler.Body is not null);
    }

    [Fact(DisplayName = "LIC-06 SEC-03 A52-3: concurrent observations cannot decrease max_seen")]
    public async Task LIC06_ConcurrentObservations_RemainMonotonic()
    {
        var path = Path.Combine(_directory, "clock.dpapi");
        var blocking = new BlockingProtector();
        var low = new DpapiMaxSeenUtcStore(path, blocking);
        await low.InitializeAsync(Now, CancellationToken.None);
        var lowTask = low.ObserveAsync(Now.AddMinutes(4), CancellationToken.None).AsTask();
        await blocking.Started.Task;
        var high = new DpapiMaxSeenUtcStore(path, new XorProtector());
        var highTask = high.ObserveAsync(Now.AddHours(2), CancellationToken.None).AsTask();
        await Task.Delay(100);
        blocking.Release.SetResult();
        await Task.WhenAll(lowTask, highTask);
        var observed = await new DpapiMaxSeenUtcStore(path, new XorProtector()).ObserveAsync(Now, CancellationToken.None);
        Assert.Equal(Now.AddHours(2), observed);
    }

    [Fact(DisplayName = "LIC-06 SEC-03 A52R-1: persistent lock failure is bounded and fails closed")]
    public async Task LIC06_PersistentLockFailure_DoesNotHang()
    {
        var path = Path.Combine(_directory, "clock.dpapi");
        var store = new DpapiMaxSeenUtcStore(path, new XorProtector());
        await store.InitializeAsync(Now, CancellationToken.None);
        using var held = new FileStream(path + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await Assert.ThrowsAsync<ClockStateException>(() => store.ObserveAsync(Now.AddMinutes(1), cancel.Token).AsTask());
    }

    [Theory(DisplayName = "LIC-06 D14: invalid health counts fail before transport")]
    [InlineData(-1, 0, 1.0, true)]
    [InlineData(0, -1, 1.0, true)]
    [InlineData(0, 0, -1.0, true)]
    [InlineData(0, 0, 1.0, false)]
    public async Task LIC06_InvalidHealth_FailsBeforeSend(int pending, int errors, double size, bool backupPair)
    {
        var handler = new StubHandler(Response(Token()));
        var store = new MemoryStore(State(Token(), "Heartbeat Salon"));
        await Assert.ThrowsAsync<HeartbeatException>(() => Client(handler, store).SendAsync(
            new HeartbeatHealth(pending, errors, size, backupPair ? Now : null, backupPair ? "success" : "failed"), CancellationToken.None));
        Assert.Null(handler.Body);
        Assert.Equal(0, store.SaveCount);
    }

    [Theory(DisplayName = "LIC-03: stored token drives every offline license state")]
    [InlineData(20, 30, 40, false, LicenseState.Active)]
    [InlineData(1, 10, 20, false, LicenseState.DueSoon)]
    [InlineData(-1, 1, 20, false, LicenseState.Grace)]
    [InlineData(-10, -1, 20, false, LicenseState.ReadOnly)]
    [InlineData(-20, -10, -1, false, LicenseState.Locked)]
    [InlineData(20, 30, 40, true, LicenseState.Locked)]
    public async Task LIC03_StoredToken_ComputesOffline(int paid, int readOnly, int locked, bool suspended, LicenseState expected)
    {
        var token = LicenseStateMachineTests.ValidToken(Now.AddDays(paid), Now.AddDays(readOnly), Now.AddDays(locked), Now.AddDays(-1), suspended);
        var provider = await Provider(State(token, "Test Salon", "device-1"), Now);
        var state = await provider.GetAsync(cancellationToken: CancellationToken.None);
        Assert.Equal(expected, state.EffectiveState);
    }

    [Theory(DisplayName = "LIC-06 D2: stored token enforces stale-token deadlines offline")]
    [InlineData(14, LicenseState.ReadOnly)]
    [InlineData(30, LicenseState.Locked)]
    public async Task LIC06_StoredToken_StaleDeadlines(int days, LicenseState expected)
    {
        var validUntil = Now.AddDays(14);
        var provider = await Provider(State(Token(), "Heartbeat Salon"), Now, validUntil.AddDays(days).AddTicks(1));
        var state = await provider.GetAsync(cancellationToken: CancellationToken.None);
        Assert.Equal(expected, state.EffectiveState);
        Assert.True(state.ConnectToInternetBanner);
    }

    [Fact(DisplayName = "LIC-06 SEC-03: DPAPI max_seen rollback blocks checkout and never decreases")]
    public async Task LIC06_MaxSeen_RollbackFailsClosed()
    {
        var path = Path.Combine(_directory, "clock.dpapi");
#pragma warning disable CA1416
        var store = new DpapiMaxSeenUtcStore(path, new DpapiProtector());
#pragma warning restore CA1416
        await store.InitializeAsync(Now, CancellationToken.None);
        var activation = new MemoryStore(State(Token(), "Heartbeat Salon"));
        var clock = new FixedTimeProvider(Now.AddHours(1));
        var provider = new StoredLicenseStateProvider(activation, store, Keys(), clock);
        Assert.False((await provider.GetAsync(cancellationToken: CancellationToken.None)).IsClockRollback);
        clock.Now = Now.AddMinutes(54);
        var rolledBack = await provider.GetAsync(cancellationToken: CancellationToken.None);
        Assert.True(rolledBack.IsClockRollback);
        Assert.False(rolledBack.IsCheckoutAllowed);
        Assert.Equal("Fix the PC date/time", rolledBack.ClockMessage);
        clock.Now = Now.AddHours(1);
        Assert.False((await provider.GetAsync(cancellationToken: CancellationToken.None)).IsClockRollback);
        Assert.False(File.ReadAllBytes(path).AsSpan().IndexOf(BitConverter.GetBytes(Now.AddHours(1).UtcTicks)) >= 0);
    }

    [Theory(DisplayName = "LIC-06 SEC-03: tampered or deleted max_seen fails closed")]
    [InlineData("tamper")]
    [InlineData("delete")]
    public async Task LIC06_MaxSeen_TamperOrDeleteFailsClosed(string kind)
    {
        var path = Path.Combine(_directory, "clock.dpapi");
        var store = new DpapiMaxSeenUtcStore(path, new XorProtector());
        await store.InitializeAsync(Now, CancellationToken.None);
        if (kind == "delete") File.Delete(path);
        else await File.WriteAllBytesAsync(path, new byte[] { 1, 2, 3 });
        await Assert.ThrowsAsync<ClockStateException>(() => store.ObserveAsync(Now, CancellationToken.None).AsTask());
    }

    private async Task<StoredLicenseStateProvider> Provider(ActivationState state, DateTimeOffset initializedAt, DateTimeOffset? evaluatedAt = null)
    {
        var store = new DpapiMaxSeenUtcStore(Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".dpapi"), new XorProtector());
        await store.InitializeAsync(initializedAt, CancellationToken.None);
        return new StoredLicenseStateProvider(new MemoryStore(state), store, Keys(), new FixedTimeProvider(evaluatedAt ?? initializedAt));
    }

    private static HeartbeatClient Client(StubHandler handler, MemoryStore store) => new(
        new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") }, store, Keys(), new FixedTimeProvider(Now), "1.2.3");
    private static Dictionary<string, byte[]> Keys() => new()
    {
        [Vector.RootElement.GetProperty("heartbeat_kid").GetString()!] = Base64Url(Vector.RootElement.GetProperty("heartbeat_public_key").GetString()!),
        ["test-key"] = LicenseStateMachineTests.Keys()["test-key"]
    };
    private static HeartbeatHealth Health() => new(0, 0, 1, null, null);
    private static ActivationState State(string token, string display, string? device = null) => new("http://127.0.0.1:3001", "test-public-anon", display, null,
        new Dictionary<string, bool> { ["barcode"] = true }, token, device ?? "22222222-2222-2222-2222-222222222222");
    private static string Token() => Vector.RootElement.GetProperty("heartbeat_token").GetString()!;
    private static string DenoSalonToken(DateTimeOffset issued) => LicenseStateMachineTests.ValidToken(
        Now.AddDays(30), Now.AddDays(40), Now.AddDays(50), issued, salon: "11111111-1111-1111-1111-111111111111",
        device: "22222222-2222-2222-2222-222222222222", displayName: "Heartbeat Salon");
    private static string Response(string token, string? display = null) => JsonSerializer.Serialize(new
    {
        token, server_time = "2026-11-25T12:00:00.000Z", branding = new { display_name = display ?? "Heartbeat Salon", logo_url = (string?)null },
        features = new Dictionary<string, bool> { ["barcode"] = true }, state = "active", announcements = Array.Empty<object>(), release = (object?)null, support_grant_active = false
    });
    private static string ChangePlan(string token)
    {
        var parts = token.Split('.');
        var body = JsonSerializer.Deserialize<Dictionary<string, object?>>(Base64Url(parts[0]))!;
        body["plan"] = "forged";
        return Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(body)).TrimEnd('=').Replace('+', '-').Replace('/', '_') + "." + parts[1];
    }
    private static byte[] Base64Url(string value) => Convert.FromBase64String(value.Replace('-', '+').Replace('_', '/') + new string('=', (4 - value.Length % 4) % 4));

    private sealed class StubHandler(string body, System.Net.HttpStatusCode status = System.Net.HttpStatusCode.OK, bool transportFailure = false) : HttpMessageHandler
    {
        public string? Body { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            if (transportFailure) throw new HttpRequestException("test-only transport failure");
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
    private sealed class MemoryStore(ActivationState state) : IActivationStore
    {
        public ActivationState? Current { get; private set; } = state;
        public int SaveCount { get; private set; }
        public ValueTask SaveAsync(ActivationState state, CancellationToken cancellationToken) { Current = state; SaveCount++; return ValueTask.CompletedTask; }
        public ValueTask<ActivationState?> LoadAsync(CancellationToken cancellationToken) => ValueTask.FromResult(Current);
    }
    private sealed class BlockingProtector : ILocalKeyProtector
    {
        private int _calls;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public byte[] Protect(byte[] plaintext)
        {
            if (Interlocked.Increment(ref _calls) == 2) { Started.SetResult(); Release.Task.GetAwaiter().GetResult(); }
            return plaintext.Select(b => (byte)(b ^ 0xa5)).ToArray();
        }
        public byte[] Unprotect(byte[] protectedBytes) => protectedBytes.Select(b => (byte)(b ^ 0xa5)).ToArray();
    }
    private sealed class XorProtector : ILocalKeyProtector
    {
        public byte[] Protect(byte[] plaintext) => plaintext.Select(b => (byte)(b ^ 0xa5)).ToArray();
        public byte[] Unprotect(byte[] protectedBytes) => protectedBytes.Select(b => (byte)(b ^ 0xa5)).ToArray();
    }
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
}
