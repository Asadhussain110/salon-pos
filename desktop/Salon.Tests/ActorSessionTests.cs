using System.Net;
using System.Text;
using System.Text.Json;
using Salon.Data;
using Salon.Services.Auth;
using Salon.Sync;

namespace Salon.Tests;

public sealed class ActorSessionTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SalonActorTests", Guid.NewGuid().ToString("N"));

    [Fact(DisplayName = "SEC-03 SEC-04: first online password sign-in stores only a per-staff protected refresh token")]
    public async Task SEC03_SEC04_FirstPasswordSignIn_PersistsPerStaffRefreshOnly()
    {
        var handler = new AuthHandler(); var store = Store(); var provider = Create(handler, store); var actor = Guid.NewGuid();
        var session = await provider.SignInAsync(actor, "staff@example.test", "correct horse", CancellationToken.None);
        Assert.Equal(TestJwt.For("password-access-1"), session.AccessToken);
        Assert.Equal("password-refresh-1", await store.LoadAsync(actor, CancellationToken.None));
        Assert.Equal("auth/v1/token?grant_type=password", handler.Uris.Single());
        Assert.Contains("staff@example.test", handler.Bodies.Single()); Assert.Contains("correct horse", handler.Bodies.Single());
        Assert.Same(session, await provider.GetSessionAsync(actor, CancellationToken.None)); Assert.Equal(1, handler.Count);
        var disk = string.Join("", Directory.GetFiles(_directory).Select(File.ReadAllText));
        Assert.DoesNotContain("password-refresh-1", disk); Assert.DoesNotContain("password-access-1", disk);
        Assert.DoesNotContain("staff@example.test", disk); Assert.DoesNotContain("correct horse", disk);
        Assert.DoesNotContain(session.AccessToken, session.ToString());
    }

    [Theory(DisplayName = "SEC-03: a thrown fault at every rotation save step preserves the previous token")]
    [InlineData(RefreshSaveStep.Protect)] [InlineData(RefreshSaveStep.Write)]
    [InlineData(RefreshSaveStep.Flush)] [InlineData(RefreshSaveStep.Rename)]
    public async Task SEC03_CrashBeforeSave_KeepsPreviousRefreshToken(RefreshSaveStep step)
    {
        var hook = new FaultHook(); var store = Store(hook); var handler = new AuthHandler(); var provider = Create(handler, store);
        var actor = Guid.NewGuid(); await provider.SignInAsync(actor, "a@b.test", "pw", CancellationToken.None);
        var previous = await store.LoadAsync(actor, CancellationToken.None); hook.Step = step;
        Assert.Null(await provider.RefreshSessionAsync(actor, CancellationToken.None)); hook.Step = null;
        Assert.Equal(previous, await store.LoadAsync(actor, CancellationToken.None));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact(DisplayName = "SYN-05 SEC-04: invalid refresh requires password once while another actor and highest-role sync-down continue")]
    public async Task SYN05_SEC04_InvalidRefresh_PasswordRecoveryTwoActorsAndHighestRole()
    {
        var handler = new AuthHandler(); var store = Store(); var provider = Create(handler, store);
        var owner = Guid.NewGuid(); var helper = Guid.NewGuid();
        await provider.SignInAsync(helper, "helper@example.test", "pw1", CancellationToken.None);
        await provider.SignInAsync(owner, "owner@example.test", "pw2", CancellationToken.None);
        var syncDown = new SyncDownSessionProvider(provider, [new SyncDownActor(helper, "helper"), new SyncDownActor(owner, "owner")]);
        Assert.Equal(owner, (await syncDown.GetSyncDownSessionAsync(CancellationToken.None))!.ActorStaffId);
        handler.Responder = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
        Assert.Null(await provider.RefreshSessionAsync(owner, CancellationToken.None));
        Assert.Null(await provider.RefreshSessionAsync(owner, CancellationToken.None));
        Assert.Null(await provider.GetSessionAsync(owner, CancellationToken.None));
        Assert.True(provider.NeedsPasswordSignIn(owner)); Assert.False(provider.NeedsPasswordSignIn(helper));
        Assert.Equal(TestJwt.For("password-access-1"), (await provider.GetSessionAsync(helper, CancellationToken.None))!.AccessToken);
        Assert.Equal(3, handler.Count); Assert.Equal(1, handler.RefreshCount);
        handler.Responder = AuthHandler.Default;
        Assert.NotNull(await provider.SignInAsync(owner, "owner@example.test", "new pw", CancellationToken.None));
        Assert.False(provider.NeedsPasswordSignIn(owner));
        Assert.NotNull(await provider.GetSessionAsync(owner, CancellationToken.None));
    }

    [Fact(DisplayName = "SYN-05 SEC-03: concurrent refresh is single-flight and durably rotates the actor token")]
    public async Task SYN05_SEC03_ConcurrentRefresh_OneRequestAndRotation()
    {
        var handler = new AuthHandler(); var store = Store(); var provider = Create(handler, store); var actor = Guid.NewGuid();
        await provider.SignInAsync(actor, "a@b.test", "pw", CancellationToken.None);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.Responder = async (_, _) => { started.SetResult(); await release.Task; return AuthHandler.Json(TestJwt.For("rotated-access"), "rotated-refresh"); };
        var first = provider.RefreshSessionAsync(actor, CancellationToken.None).AsTask(); await started.Task;
        var second = provider.RefreshSessionAsync(actor, CancellationToken.None).AsTask(); release.SetResult();
        var sessions = await Task.WhenAll(first, second);
        Assert.Same(sessions[0], sessions[1]); Assert.Equal(1, handler.RefreshCount);
        Assert.Equal(TestJwt.For("rotated-access"), sessions[0]!.AccessToken);
        Assert.Equal("rotated-refresh", await store.LoadAsync(actor, CancellationToken.None));
    }

    [Fact(DisplayName = "SEC-01 SEC-04: sign-in errors never render credentials or tokens")]
    public async Task SEC01_SEC04_SignInError_RedactsSensitiveValues()
    {
        var handler = new AuthHandler { Responder = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)) };
        var error = await Assert.ThrowsAsync<ActorSessionException>(() => Create(handler, Store()).SignInAsync(
            Guid.NewGuid(), "secret@example.test", "never-log-this", CancellationToken.None));
        Assert.DoesNotContain("secret@example.test", error.ToString()); Assert.DoesNotContain("never-log-this", error.ToString());
        Assert.DoesNotContain("Bearer", error.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact(DisplayName = "SEC-03: real Windows DPAPI protects a staff refresh token")]
    public async Task SEC03_RealDpapi_RefreshRoundTrip()
    {
        if (!OperatingSystem.IsWindows()) return;
        var store = new DpapiRefreshTokenStore(_directory, new DpapiProtector()); var actor = Guid.NewGuid();
        await store.SaveAsync(actor, "real-dpapi-test-token", CancellationToken.None);
        Assert.Equal("real-dpapi-test-token", await store.LoadAsync(actor, CancellationToken.None));
        Assert.DoesNotContain("real-dpapi-test-token", Directory.GetFiles(_directory).Select(File.ReadAllText).Single());
    }

    [Fact(DisplayName = "SEC-03 R5-6: an access token issued to a different auth user cannot be paired with the staff id")]
    public async Task SEC03_R5_6_SignInRejectsTokenForDifferentStaff()
    {
        var handler = new AuthHandler
        {
            Responder = (_, _) => Task.FromResult(AuthHandler.Json(TestJwt.ForSubject(Guid.NewGuid(), "intruder"), "refresh"))
        };
        var store = Store();
        var provider = Create(handler, store);
        await Assert.ThrowsAsync<ActorSessionException>(() =>
            provider.SignInAsync(Guid.NewGuid(), "a@b.test", "pw", CancellationToken.None));
        Assert.False(Directory.Exists(_directory) && Directory.GetFiles(_directory).Length > 0);
    }

    [Fact(DisplayName = "SEC-03 R5-6: an opaque non-JWT access token is refused")]
    public async Task SEC03_R5_6_OpaqueAccessToken_IsRejected()
    {
        var handler = new AuthHandler
        {
            Responder = (_, _) => Task.FromResult(AuthHandler.Json("access-for-any-user", "refresh"))
        };
        var provider = Create(handler, Store());
        await Assert.ThrowsAsync<ActorSessionException>(() =>
            provider.SignInAsync(Guid.NewGuid(), "a@b.test", "pw", CancellationToken.None));
    }

    [Fact(DisplayName = "SEC-03 R5-6: a refreshed token for another auth user is refused and the old refresh token survives")]
    public async Task SEC03_R5_6_RefreshRejectsTokenForDifferentStaff()
    {
        var handler = new AuthHandler();
        var store = Store();
        var provider = Create(handler, store);
        var actor = Guid.NewGuid();
        await provider.SignInAsync(actor, "a@b.test", "pw", CancellationToken.None);
        handler.Responder = (_, _) => Task.FromResult(
            AuthHandler.Json(TestJwt.ForSubject(Guid.NewGuid(), "intruder"), "intruder-refresh"));
        Assert.Null(await provider.RefreshSessionAsync(actor, CancellationToken.None));
        Assert.Equal("password-refresh-1", await store.LoadAsync(actor, CancellationToken.None));
    }

    [Fact(DisplayName = "SEC-03 R5-6: the production binding requires an active linked staff row")]
    public void SEC03_R5_6_LocalBinding_RequiresActiveLinkedStaff()
    {
        var dbPath = Path.Combine(_directory, "binding.db");
        var keyPath = Path.Combine(_directory, "binding.key");
        using var db = LocalDatabase.Open(dbPath, keyPath, new XorProtector());
        var auth = Guid.NewGuid();
        var staff = Guid.NewGuid();
        var inactive = Guid.NewGuid();
        using (var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>()))
        {
            context.Staff.Add(new Staff(staff, auth, "Helper", "helper", null, null,
                new DateOnly(2026, 1, 1), null, true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
            context.Staff.Add(new Staff(inactive, Guid.NewGuid(), "Gone", "helper", null, null,
                new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 1), false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
            context.SaveChanges();
        }
        var binding = new LocalStaffAuthBinding(db);
        Assert.Equal(auth, binding.AuthUserIdFor(staff));
        Assert.Null(binding.AuthUserIdFor(inactive));
        Assert.Null(binding.AuthUserIdFor(Guid.NewGuid()));
    }

    private DpapiRefreshTokenStore Store(IRefreshSaveHook? hook = null) => new(_directory, new XorProtector(), hook);
    private static SalonAuthSessionProvider Create(AuthHandler handler, IRefreshTokenStore store) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("http://localhost:3001/") }, store, "test-anon-key",
            new FixedStaffAuthBinding());
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }

    private sealed class XorProtector : ILocalKeyProtector
    {
        public byte[] Protect(byte[] plaintext) => plaintext.Select(value => (byte)(value ^ 0xa5)).ToArray();
        public byte[] Unprotect(byte[] protectedBytes) => protectedBytes.Select(value => (byte)(value ^ 0xa5)).ToArray();
    }
    private sealed class FaultHook : IRefreshSaveHook
    {
        public RefreshSaveStep? Step { get; set; }
        public void Before(RefreshSaveStep step) { if (Step == step) throw new IOException("injected save fault"); }
    }
    private sealed class AuthHandler : HttpMessageHandler
    {
        public static readonly Func<int, string, Task<HttpResponseMessage>> Default = (number, body) => Task.FromResult(
            body.Contains("refresh_token") ? Json(TestJwt.For($"refresh-access-{number}"), $"refresh-refresh-{number}") :
            Json(TestJwt.For($"password-access-{number}"), $"password-refresh-{number}"));
        private int _count;
        public Func<int, string, Task<HttpResponseMessage>> Responder { get; set; } = Default;
        public List<string> Bodies { get; } = []; public List<string> Uris { get; } = [];
        public int Count => _count; public int RefreshCount { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            var number = Interlocked.Increment(ref _count);
            lock (Bodies) { Bodies.Add(body); Uris.Add(request.RequestUri!.PathAndQuery.TrimStart('/')); }
            if (body.Contains("refresh_token")) RefreshCount++;
            Assert.Equal("test-anon-key", request.Headers.GetValues("apikey").Single());
            return await Responder(number, body);
        }
        public static HttpResponseMessage Json(string access, string refresh) => new(HttpStatusCode.OK)
        { Content = new StringContent($"{{\"access_token\":\"{access}\",\"refresh_token\":\"{refresh}\"}}", Encoding.UTF8, "application/json") };
    }
}

/// <summary>Test-only JWT shape: the provider must read the subject but never validate a signature (TLS endpoint).</summary>
internal static class TestJwt
{
    public static readonly Guid AuthUserId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    public static string For(string label) => ForSubject(AuthUserId, label);

    public static string ForSubject(Guid subject, string label)
    {
        var header = Base64Url(Encoding.UTF8.GetBytes("{\"alg\":\"none\",\"typ\":\"JWT\"}"));
        var payload = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new { sub = subject, label }));
        return $"{header}.{payload}.signature";
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

internal sealed class FixedStaffAuthBinding : IStaffAuthBinding
{
    public Guid? AuthUserIdFor(Guid staffId) => TestJwt.AuthUserId;
}
