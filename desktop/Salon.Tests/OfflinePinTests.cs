using System.Net;
using System.Text;
using Salon.Data;
using Salon.Services.Auth;

namespace Salon.Tests;

public sealed class OfflinePinTests : IDisposable
{
    private const string Pin = "2468";
    private const string Hash = "$2a$06$enjSUyF6UZYl9dd/PoLkOuDwUFSF8ST59y6Qt3ID3QVbaPIqJtU62"; // local pgcrypto vector
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "SalonPinTests", Guid.NewGuid().ToString("N"));

    [Fact(DisplayName = "SEC-04 SEC-06: pgcrypto bcrypt PIN unlock has durable 4th/5th/6th and exact-five-minute boundaries")]
    public void SEC04_SEC06_BcryptLockoutBoundariesRestartAndReset()
    {
        var id = Guid.NewGuid(); var clock = new FixedTimeProvider(Now); DateTimeOffset until;
        using (var db = Open())
        {
            Seed(db, id, "helper"); var pins = new OfflinePinService(db, clock);
            for (var attempt = 1; attempt <= 4; attempt++)
            {
                var result = pins.Unlock(id, "0000");
                Assert.Equal(PinUnlockStatus.Invalid, result.Status); Assert.Null(result.LockedUntil);
                Assert.Equal(attempt, FailedCount(db, id));
            }
            var fifth = pins.Unlock(id, "0000"); until = Now.AddMinutes(5);
            Assert.Equal(PinUnlockStatus.Locked, fifth.Status); Assert.Equal(until, fifth.LockedUntil);
            Assert.Equal(PinUnlockStatus.Locked, pins.Unlock(id, Pin).Status); // sixth cannot verify early
            Assert.Equal(5, FailedCount(db, id));
            Assert.DoesNotContain(Pin, fifth.ToString()); Assert.DoesNotContain(Hash, fifth.ToString());
        }

        clock.Now = Now.AddMinutes(2);
        using (var reopened = Open())
        {
            var pins = new OfflinePinService(reopened, clock);
            Assert.Equal(PinUnlockStatus.Locked, pins.Unlock(id, Pin).Status);
            clock.Now = until;
            var unlocked = pins.Unlock(id, Pin);
            Assert.Equal(PinUnlockStatus.Unlocked, unlocked.Status); Assert.Equal(id, unlocked.Actor!.StaffId);
            Assert.Equal(0, FailedCount(reopened, id));
            Assert.Equal(PinUnlockStatus.Invalid, pins.Unlock(id, "0000").Status);
            Assert.Equal(1, FailedCount(reopened, id));
        }
    }

    [Fact(DisplayName = "SEC-04: inactive staff never unlock or mutate their local lock counter")]
    public void SEC04_InactiveStaff_WrongAndCorrectPinsRefused()
    {
        var id = Guid.NewGuid(); using var db = Open(); Seed(db, id, "helper", false);
        var pins = new OfflinePinService(db, new FixedTimeProvider(Now));
        Assert.Equal(PinUnlockStatus.Invalid, pins.Unlock(id, "0000").Status);
        Assert.Equal(PinUnlockStatus.Invalid, pins.Unlock(id, Pin).Status);
        Assert.Equal(0, FailedCount(db, id));
    }

    [Fact(DisplayName = "SEC-06: a malformed cached hash fails closed without PIN or hash rendering")]
    public void SEC06_MalformedCachedHash_RedactedFailure()
    {
        var id = Guid.NewGuid(); using var db = Open(); Seed(db, id, "helper", true, "not-a-bcrypt-hash");
        var pins = new OfflinePinService(db, new FixedTimeProvider(Now));
        var error = Assert.Throws<InvalidOperationException>(() => pins.Unlock(id, Pin));
        Assert.DoesNotContain(Pin, error.ToString()); Assert.DoesNotContain("not-a-bcrypt-hash", error.ToString());
        Assert.Equal(0, FailedCount(db, id));
    }

    [Theory(DisplayName = "D9 SEC-04 SEC-06 SEC-07: manager elevation is named, attributed, single-use and lockout-counted")]
    [InlineData("manager")] [InlineData("owner")]
    public async Task D9_SEC07_ElevationAttributionSingleUseAndHelperRefusal(string role)
    {
        var helper = Guid.NewGuid(); var manager = Guid.NewGuid(); using var db = Open();
        Seed(db, helper, "helper"); Seed(db, manager, role);
        var service = new PinElevationService(new OfflinePinService(db, new FixedTimeProvider(Now)), PasswordSessions());
        ElevatedActor? attributed = null; var calls = 0;
        Task<int> Action(ElevatedActor actor) { attributed = actor; calls++; return Task.FromResult(calls); }

        var denied = await Assert.ThrowsAsync<PinElevationException>(() => service.RunElevatedAsync(
            helper, ElevatedAction.Void, manager, "0000", Action));
        Assert.DoesNotContain("0000", denied.ToString()); Assert.DoesNotContain(Hash, denied.ToString());
        Assert.Equal(1, FailedCount(db, manager));
        await Assert.ThrowsAsync<PinElevationException>(() => service.RunElevatedAsync(
            helper, ElevatedAction.Void, helper, Pin, Action));
        Assert.Equal(0, calls);
        Assert.Equal(1, await service.RunElevatedAsync(helper, ElevatedAction.Void, manager, Pin, Action));
        Assert.Equal(manager, attributed!.StaffId); Assert.Equal("Manager Name", attributed.FullName);
        Assert.Equal(ElevatedAction.Void, attributed.Action);
        await Assert.ThrowsAsync<PinElevationException>(() => service.RunElevatedAsync(
            helper, ElevatedAction.ManualDrawerOpen, manager, "", Action));
        Assert.Equal(1, calls); // no persisted elevation can execute a second action without a PIN
        Assert.DoesNotContain(Pin, attributed.ToString()); Assert.DoesNotContain(Hash, attributed.ToString());
    }

    [Theory(DisplayName = "ATT-06 D9: add-fingerprint and PIN reset use manager/owner PASSWORD re-authentication, never PIN")]
    [InlineData(SensitiveStaffOperation.AddFingerprint, "manager")]
    [InlineData(SensitiveStaffOperation.AddFingerprint, "owner")]
    [InlineData(SensitiveStaffOperation.PinReset, "manager")]
    [InlineData(SensitiveStaffOperation.PinReset, "owner")]
    public async Task ATT06_D9_SensitiveOperationsRequirePassword(SensitiveStaffOperation operation, string role)
    {
        var manager = Guid.NewGuid(); var helper = Guid.NewGuid(); using var db = Open();
        Seed(db, manager, role); Seed(db, helper, "helper");
        var handler = new AuthHandler();
        var sessions = new SalonAuthSessionProvider(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") },
            new DpapiRefreshTokenStore(_directory, new XorProtector()), "test-anon-key", new FixedStaffAuthBinding());
        var service = new PinElevationService(new OfflinePinService(db, new FixedTimeProvider(Now)), sessions);
        await service.ReauthenticateAsync(manager, operation, "manager@example.test", "correct horse",
            CancellationToken.None, "fingerprint", true);
        Assert.Equal(1, handler.Count); Assert.Contains("grant_type=password", handler.Uri);
        Assert.Contains("correct horse", handler.Body); Assert.DoesNotContain("grant_type=refresh_token", handler.Uri);
        await Assert.ThrowsAsync<PinElevationException>(() => service.ReauthenticateAsync(
            helper, operation, Pin, Pin, CancellationToken.None, "fingerprint", true));
        Assert.Equal(1, handler.Count);
    }

    [Fact(DisplayName = "ATT-06 D9: add-fingerprint needs fingerprint mode plus vendor enablement before any password call")]
    public async Task ATT06_AddFingerprint_ModeAndVendorGate()
    {
        var manager = Guid.NewGuid(); using var db = Open(); Seed(db, manager, "manager");
        var handler = new AuthHandler();
        var sessions = new SalonAuthSessionProvider(new HttpClient(handler) { BaseAddress = new Uri("http://localhost/") },
            new DpapiRefreshTokenStore(_directory, new XorProtector()), "test-anon-key", new FixedStaffAuthBinding());
        var service = new PinElevationService(new OfflinePinService(db, new FixedTimeProvider(Now)), sessions);
        await Assert.ThrowsAsync<PinElevationException>(() => service.ReauthenticateAsync(
            manager, SensitiveStaffOperation.AddFingerprint, "manager@example.test", "correct horse",
            CancellationToken.None, "pin", true));
        await Assert.ThrowsAsync<PinElevationException>(() => service.ReauthenticateAsync(
            manager, SensitiveStaffOperation.AddFingerprint, "manager@example.test", "correct horse",
            CancellationToken.None, "fingerprint", false));
        Assert.Equal(0, handler.Count);
        await service.ReauthenticateAsync(manager, SensitiveStaffOperation.PinReset,
            "manager@example.test", "correct horse", CancellationToken.None, "pin", false);
        Assert.Equal(1, handler.Count);
    }

    private SalonAuthSessionProvider PasswordSessions() => new(new HttpClient(new AuthHandler()) { BaseAddress = new Uri("http://localhost/") },
        new DpapiRefreshTokenStore(_directory, new XorProtector()), "test-anon-key", new FixedStaffAuthBinding());
    private LocalDatabase Open() => LocalDatabase.Open(Path.Combine(_directory, "salon.db"), Path.Combine(_directory, "salon.key"), new XorProtector());
    private static void Seed(LocalDatabase db, Guid id, string role, bool active = true, string? hash = Hash)
    {
        using var context = new SalonDbContext(db.CreateContextOptions<SalonDbContext>());
        context.Staff.Add(new Staff(id, null, role is "manager" or "owner" ? "Manager Name" : "Helper Name", role, null, null,
            new DateOnly(2026, 1, 1), null, active, Now, Now));
        context.StaffPrivate.Add(new StaffPrivate(id, role == "helper" ? "4210100000003" : role == "owner" ? "4210100000001" : "4210100000002", hash, 0, null, null, null, Now));
        context.SaveChanges();
    }
    private static int FailedCount(LocalDatabase db, Guid id)
    {
        using var command = db.Connection.CreateCommand();
        command.CommandText = "select coalesce((select failed_count from pin_unlock_states where staff_id=$id),0);";
        command.Parameters.AddWithValue("$id", id.ToString().ToUpperInvariant()); return Convert.ToInt32(command.ExecuteScalar());
    }
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
    private sealed class XorProtector : ILocalKeyProtector
    {
        public byte[] Protect(byte[] value) => value.Select(b => (byte)(b ^ 0xa5)).ToArray();
        public byte[] Unprotect(byte[] value) => value.Select(b => (byte)(b ^ 0xa5)).ToArray();
    }
    private sealed class AuthHandler : HttpMessageHandler
    {
        public int Count { get; private set; } public string Uri { get; private set; } = ""; public string Body { get; private set; } = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Count++; Uri = request.RequestUri!.PathAndQuery; Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(
                $"{{\"access_token\":\"{TestJwt.For("access")}\",\"refresh_token\":\"refresh\"}}", Encoding.UTF8, "application/json") };
        }
    }
}
