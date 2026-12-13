using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Salon.Core;
using Salon.Data;
using Salon.Services.Activation;
using Salon.Services.Licensing;

namespace Salon.Tests;

public sealed class ActivationClientTests : IDisposable
{
    private static readonly JsonDocument Vector = JsonDocument.Parse(File.ReadAllText(
        Path.Combine(AppContext.BaseDirectory, "TestVectors", "deno_license_token.json")));
    private static readonly string Device = "22222222-2222-2222-2222-222222222222";
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 0, 0, 0, TimeSpan.Zero);
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SalonPosTests", Guid.NewGuid().ToString("N"));

    [Fact(DisplayName = "LIC-01 LIC-02 SEC-01: activation sends only hash and persists verified Deno response")]
    public async Task LIC01_Activation_PersistsVerifiedDenoResponse()
    {
        var store = new DpapiActivationStore(Path.Combine(_directory, "activation.dpapi"), new XorProtector());
        var (client, handler, source) = Client(store, Token());
        var state = await client.ActivateAsync("ABCDE-12345", " Front PC ", CancellationToken.None);
        var request = JsonDocument.Parse(handler.Body!);
        Assert.Equal("ABCDE-12345", request.RootElement.GetProperty("code").GetString());
        Assert.Equal("Front PC", request.RootElement.GetProperty("device_name").GetString());
        Assert.Equal("windows", request.RootElement.GetProperty("platform").GetString());
        var expectedHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            "SalonPOS-machine-fingerprint-v1\0" + source.Raw))).ToLowerInvariant();
        Assert.Equal(expectedHash, request.RootElement.GetProperty("machine_fingerprint_hash").GetString());
        Assert.DoesNotContain(source.Raw, handler.Body);
        Assert.Equal(Device, state.DeviceId);
        Assert.Equal("Handler Salon", state.DisplayName);
        Assert.Equal(state.Features, (await store.LoadAsync(CancellationToken.None))!.Features);
        Assert.DoesNotContain(Token(), state.ToString());
        var protectedBytes = File.ReadAllBytes(Path.Combine(_directory, "activation.dpapi"));
        foreach (var sensitive in new[] { Token(), "test-public-anon", expectedHash, source.Raw, "ABCDE-12345" })
            Assert.False(protectedBytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(sensitive)) >= 0);
    }

    [Theory(DisplayName = "LIC-02 SEC-01: forged activation tokens fail closed without storage or secret errors")]
    [InlineData("tamper")]
    [InlineData("wrong-kid")]
    [InlineData("wrong-algorithm")]
    [InlineData("expired")]
    [InlineData("wrong-device")]
    [InlineData("noncanonical-payload")]
    [InlineData("noncanonical-signature")]
    public async Task LIC02_InvalidTokens_FailClosed(string kind)
    {
        var store = new MemoryStore();
        var token = kind switch
        {
            "tamper" => ChangePayload("plan", "forged"),
            "wrong-kid" => ChangePayload("kid", "unknown"),
            "wrong-algorithm" => WrongAlgorithm(),
            "wrong-device" => Token(),
            "noncanonical-payload" => NonCanonical(Token().Split('.')[0]) + "." + Token().Split('.')[1],
            "noncanonical-signature" => Token().Split('.')[0] + "." + NonCanonical(Token().Split('.')[1]),
            _ => Token()
        };
        var device = kind == "wrong-device" ? Guid.NewGuid().ToString() : Device;
        var now = kind == "expired" ? Now.AddDays(20) : Now;
        var (client, _, source) = Client(store, token, now, device);
        var error = await Assert.ThrowsAsync<ActivationException>(() =>
            client.ActivateAsync("ABCDE-12345", "Front PC", CancellationToken.None));
        Assert.Equal(0, store.SaveCount);
        foreach (var sensitive in new[] { token, "test-public-anon", source.Raw, "ABCDE-12345" })
            Assert.DoesNotContain(sensitive, error.ToString());
    }

    [Fact(DisplayName = "LIC-02 R5-4: activation rejects a signed token issued for a different salon")]
    public async Task LIC02_R5_4_ActivationRejectsTokenForDifferentSalon()
    {
        var salonA = "11111111-1111-1111-1111-111111111111";
        var salonB = "33333333-3333-3333-3333-333333333333";
        var token = LicenseStateMachineTests.ValidToken(issuedAt: Now.AddDays(-1),
            salon: salonB, device: Device, displayName: "Test Salon");
        var body = JsonSerializer.Serialize(new
        {
            salon_id = salonA,
            salon_url = "http://127.0.0.1:3001",
            anon_key = "test-public-anon",
            branding = new { display_name = "Test Salon", logo_url = (string?)null },
            features = new Dictionary<string, bool> { ["barcode"] = true },
            token,
            device_id = Device
        });
        var store = new MemoryStore();
        var handler = new StubHandler(body, System.Net.HttpStatusCode.OK, false);
        var client = new ActivationClient(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") },
            store, new FakeIdentifier("test-only-raw-machine-guid"),
            LicenseStateMachineTests.Keys(), new FixedClock(Now));
        await Assert.ThrowsAsync<ActivationException>(() =>
            client.ActivateAsync("ABCDE-12345", "Front PC", CancellationToken.None));
        Assert.Equal(0, store.SaveCount);
    }

    [Theory(DisplayName = "LIC-02 R5R-1: activation rejects issued_at beyond skew and accepts the boundary")]
    [InlineData(5, true)]
    [InlineData(6, false)]
    public async Task LIC02_R5R_1_FutureIssuedAt_SkewBoundary(int minutes, bool accepted)
    {
        var token = LicenseStateMachineTests.ValidToken(issuedAt: Now.AddMinutes(minutes),
            salon: "11111111-1111-1111-1111-111111111111", device: Device, displayName: "Test Salon");
        var body = JsonSerializer.Serialize(new
        {
            salon_id = "11111111-1111-1111-1111-111111111111",
            salon_url = "http://127.0.0.1:3001",
            anon_key = "test-public-anon",
            branding = new { display_name = "Test Salon", logo_url = (string?)null },
            features = new Dictionary<string, bool> { ["barcode"] = true },
            token,
            device_id = Device
        });
        var store = new MemoryStore();
        var handler = new StubHandler(body, System.Net.HttpStatusCode.OK, false);
        var client = new ActivationClient(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") },
            store, new FakeIdentifier("test-only-raw-machine-guid"),
            LicenseStateMachineTests.Keys(), new FixedClock(Now));
        if (accepted)
        {
            await client.ActivateAsync("ABCDE-12345", "Front PC", CancellationToken.None);
            Assert.Equal(1, store.SaveCount);
        }
        else
        {
            await Assert.ThrowsAsync<ActivationException>(() =>
                client.ActivateAsync("ABCDE-12345", "Front PC", CancellationToken.None));
            Assert.Equal(0, store.SaveCount);
        }
    }

    [Fact(DisplayName = "LIC-03 R5-2: activation initializes the max_seen baseline and marks the activation record")]
    public async Task LIC03_R5_2_ActivationInitializesMaxSeen()
    {
        var store = new MemoryStore();
        var max = new RecordingMaxSeen();
        var (client, _, _) = Client(store, Token(), maxSeen: max);
        var state = await client.ActivateAsync("ABCDE-12345", "Front PC", CancellationToken.None);
        Assert.Equal(1, max.InitializeCalls);
        Assert.True(state.MaxSeenInitialized);
        Assert.True((await store.LoadAsync(CancellationToken.None))!.MaxSeenInitialized);
    }

    [Fact(DisplayName = "SEC-03: real Windows DPAPI protects activation token and anon key at rest")]
    public async Task SEC03_RealDpapi_ActivationRoundTrip()
    {
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Real DPAPI verification requires Windows.");
        var path = Path.Combine(_directory, "real.dpapi");
#pragma warning disable CA1416
        var store = new DpapiActivationStore(path, new DpapiProtector());
#pragma warning restore CA1416
        await store.SaveAsync(State(Token()), CancellationToken.None);
        Assert.Equal(Device, (await store.LoadAsync(CancellationToken.None))!.DeviceId);
        var bytes = File.ReadAllBytes(path);
        Assert.False(bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(Token())) >= 0);
        Assert.False(bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes("test-public-anon")) >= 0);
    }

    [Fact(DisplayName = "SEC-03 F36: simultaneous first key creation reads the atomic winner")]
    public async Task SEC03_F36_FirstKeyRace_FailsClosedNoMore()
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "salon.key");
        var protector = new BarrierProtector();
        var keys = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() =>
            LocalDatabase.LoadOrCreateKey(path, protector, databaseExists: false))));
        Assert.Equal(keys[0], keys[1]);
        Assert.Equal(32, keys[0].Length);
        Assert.Equal(new[] { path }, Directory.GetFiles(_directory));
    }

    [Fact(DisplayName = "LIC-01: a second app instance cannot race activation or local key creation")]
    public void LIC01_SingleInstanceGuard_SecondOwnerFails()
    {
        using var first = SingleInstanceGuard.Acquire("SalonPosTests-" + Guid.NewGuid().ToString("N"));
        var name = first.Name;
        Assert.Throws<InvalidOperationException>(() => SingleInstanceGuard.Acquire(name));
    }

    [Theory(DisplayName = "LIC-01 SEC-01: malformed and hostile transport responses fail closed")]
    [InlineData("malformed")]
    [InlineData("null")]
    [InlineData("array")]
    [InlineData("missing")]
    [InlineData("wrong-type")]
    [InlineData("http-400")]
    [InlineData("http-500")]
    [InlineData("transport")]
    [InlineData("oversized")]
    public async Task LIC01_HostileResponses_FailClosed(string kind)
    {
        var valid = Response(Token(), Device);
        var body = kind switch
        {
            "malformed" => "{", "null" => "null", "array" => "[]", "missing" => "{}",
            "wrong-type" => valid.Replace("\"barcode\":true", "\"barcode\":1"),
            "oversized" => new string(' ', 65537) + valid, _ => valid
        };
        var status = kind == "http-400" ? System.Net.HttpStatusCode.BadRequest :
            kind == "http-500" ? System.Net.HttpStatusCode.InternalServerError : System.Net.HttpStatusCode.OK;
        var store = new MemoryStore();
        var (client, _, source) = Client(store, Token(), body: body, status: status, transportFailure: kind == "transport");
        var error = await Assert.ThrowsAsync<ActivationException>(() => client.ActivateAsync("ABCDE-12345", "Front PC", CancellationToken.None));
        Assert.Equal(0, store.SaveCount);
        foreach (var sensitive in new[] { Token(), "test-public-anon", source.Raw, "ABCDE-12345" })
            Assert.DoesNotContain(sensitive, error.ToString());
    }

    [Fact(DisplayName = "SEC-03: cancelled and failed atomic replacement preserves the previous activation")]
    public async Task SEC03_StoreFailures_PreservePreviousState()
    {
        var path = Path.Combine(_directory, "atomic.dpapi");
        var store = new DpapiActivationStore(path, new XorProtector());
        var original = State(Token());
        await store.SaveAsync(original, CancellationToken.None);
        using var cancel = new CancellationTokenSource();
        var cancelled = new DpapiActivationStore(path, new CancelProtector(cancel));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled.SaveAsync(original with { DisplayName = "Replacement" }, cancel.Token).AsTask());
        Assert.Equal("Handler Salon", (await store.LoadAsync(CancellationToken.None))!.DisplayName);
        if (!OperatingSystem.IsWindows()) throw new InvalidOperationException("Rename sharing violation requires Windows.");
        using (var destination = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var error = await Record.ExceptionAsync(() => store.SaveAsync(original with { DisplayName = "Replacement" }, CancellationToken.None).AsTask());
            Assert.True(error is IOException or UnauthorizedAccessException);
        }
        Assert.Equal("Handler Salon", (await store.LoadAsync(CancellationToken.None))!.DisplayName);
        Assert.DoesNotContain(Directory.GetFiles(_directory), path => path.Contains(".tmp", StringComparison.Ordinal));
    }

    private static (ActivationClient Client, StubHandler Handler, FakeIdentifier Source) Client(
        IActivationStore store, string token, DateTimeOffset? now = null, string? device = null,
        string? body = null, System.Net.HttpStatusCode status = System.Net.HttpStatusCode.OK,
        bool transportFailure = false, IMaxSeenUtcStore? maxSeen = null)
    {
        var handler = new StubHandler(body ?? Response(token, device ?? Device), status, transportFailure);
        var source = new FakeIdentifier("test-only-raw-machine-guid");
        var keys = new Dictionary<string, byte[]> { [Vector.RootElement.GetProperty("handler_kid").GetString()!] =
            Base64Url(Vector.RootElement.GetProperty("handler_public_key").GetString()!) };
        return (new ActivationClient(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") },
            store, source, keys, new FixedClock(now ?? Now), maxSeen), handler, source);
    }

    private static ActivationState State(string token) => new("http://127.0.0.1:3001", "test-public-anon",
        "Handler Salon", null, new Dictionary<string, bool> { ["barcode"] = true, ["inventory"] = false }, token, Device);
    private static string Response(string token, string device) => JsonSerializer.Serialize(new {
        salon_id = "11111111-1111-1111-1111-111111111111",
        salon_url = "http://127.0.0.1:3001", anon_key = "test-public-anon",
        branding = new { display_name = "Handler Salon", logo_url = (string?)null },
        features = new Dictionary<string, bool> { ["barcode"] = true, ["inventory"] = false }, token, device_id = device });
    private static string Token() => Vector.RootElement.GetProperty("handler_token").GetString()!;
    private static string ChangePayload(string field, string value)
    {
        var parts = Token().Split('.');
        var body = JsonSerializer.Deserialize<Dictionary<string, object?>>(Base64Url(parts[0]))!;
        body[field] = value;
        return Base64Url(JsonSerializer.SerializeToUtf8Bytes(body)) + "." + parts[1];
    }
    private static string WrongAlgorithm()
    {
        var parts = Token().Split('.');
        using var hmac = new HMACSHA512(Encoding.UTF8.GetBytes("test-only-wrong-algorithm"));
        return parts[0] + "." + Base64Url(hmac.ComputeHash(Base64Url(parts[0])));
    }
    private static string NonCanonical(string part)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
        var changed = part[..^1] + alphabet[alphabet.IndexOf(part[^1]) + 1];
        Assert.Equal(Base64Url(part), Base64Url(changed));
        return changed;
    }
    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static byte[] Base64Url(string value) => Convert.FromBase64String(value.Replace('-', '+').Replace('_', '/') + new string('=', (4 - value.Length % 4) % 4));

    private sealed class StubHandler(string body, System.Net.HttpStatusCode status, bool transportFailure) : HttpMessageHandler
    {
        public string? Body { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            if (transportFailure) throw new HttpRequestException("test-only transport failure");
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
    private sealed class FakeIdentifier(string raw) : IMachineIdentifierSource { public string Raw => raw; public string ReadRawIdentifier() => raw; }
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider { public override DateTimeOffset GetUtcNow() => now; }
    private sealed class XorProtector : ILocalKeyProtector
    {
        public byte[] Protect(byte[] plaintext) => plaintext.Select(b => (byte)(b ^ 0xa5)).ToArray();
        public byte[] Unprotect(byte[] protectedBytes) => protectedBytes.Select(b => (byte)(b ^ 0xa5)).ToArray();
    }
    private sealed class CancelProtector(CancellationTokenSource cancel) : ILocalKeyProtector
    {
        public byte[] Protect(byte[] plaintext) { cancel.Cancel(); return plaintext.ToArray(); }
        public byte[] Unprotect(byte[] protectedBytes) => protectedBytes.ToArray();
    }
    private sealed class BarrierProtector : ILocalKeyProtector
    {
        private readonly Barrier _barrier = new(2);
        public byte[] Protect(byte[] plaintext) { _barrier.SignalAndWait(); return plaintext.ToArray(); }
        public byte[] Unprotect(byte[] protectedBytes) => protectedBytes.ToArray();
    }
    private sealed class MemoryStore : IActivationStore
    {
        public int SaveCount { get; private set; }
        public ActivationState? Current { get; private set; }
        public ValueTask SaveAsync(ActivationState state, CancellationToken cancellationToken)
        {
            SaveCount++;
            Current = state;
            return ValueTask.CompletedTask;
        }
        public ValueTask<ActivationState?> LoadAsync(CancellationToken cancellationToken) => ValueTask.FromResult(Current);
    }

    private sealed class RecordingMaxSeen : IMaxSeenUtcStore
    {
        public int InitializeCalls { get; private set; }
        public bool Initialized { get; private set; }
        public ValueTask InitializeAsync(DateTimeOffset now, CancellationToken cancellationToken)
        {
            InitializeCalls++;
            Initialized = true;
            return ValueTask.CompletedTask;
        }
        public ValueTask<DateTimeOffset> ObserveAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
            ValueTask.FromResult(now);
        public ValueTask<bool> HasBeenInitializedAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(Initialized);
    }
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
}
