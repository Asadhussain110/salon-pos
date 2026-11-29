using System.Text;
using System.Text.Json;
using NSec.Cryptography;
using Salon.Core;

namespace Salon.Tests;

/// <summary>
/// LIC-02 token verification, LIC-03 offline state machine, LIC-05 idle deferral,
/// LIC-06/D2 clock rollback + drift. All times UTC; 2026-11 fixtures. Keys are
/// generated per test run (test-only, never a real secret).
/// </summary>
public class LicenseStateMachineTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 18, 12, 0, 0, TimeSpan.Zero);
    private static readonly PublicKey Pub;
    private static readonly Key Priv;

    static LicenseStateMachineTests()
    {
        Priv = Key.Create(SignatureAlgorithm.Ed25519,
            new KeyCreationParameters { ExportPolicy = KeyExportPolicies.AllowPlaintextExport });
        Pub = Priv.PublicKey;
    }

    internal static Dictionary<string, byte[]> Keys() => new()
    {
        ["test-key"] = Pub.Export(KeyBlobFormat.RawPublicKey)
    };

    private static string Sign(Dictionary<string, object?> payload)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')
               + "." + Convert.ToBase64String(SignatureAlgorithm.Ed25519.Sign(Priv, bytes))
                   .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    internal static string ValidToken(
        DateTimeOffset? paidUntil = null, DateTimeOffset? readOnlyAfter = null,
        DateTimeOffset? lockAfter = null, DateTimeOffset? issuedAt = null,
        bool suspended = false, string salon = "salon-1", string device = "device-1", string displayName = "Test Salon")
    {
        var issued = issuedAt ?? Now.AddDays(-2);
        return Sign(new Dictionary<string, object?>
        {
            ["salon"] = salon, ["device"] = device, ["plan"] = "pro",
            ["features"] = new Dictionary<string, bool> { ["barcode"] = true },
            ["display_name"] = displayName,
            ["paid_until"] = paidUntil ?? Now.AddDays(10),
            ["read_only_after"] = readOnlyAfter ?? Now.AddDays(20),
            ["lock_after"] = lockAfter ?? Now.AddDays(30),
            ["suspended"] = suspended,
            ["issued_at"] = issued, ["valid_until"] = issued.AddDays(14),
            ["kid"] = "test-key"
        });
    }

    private static LicenseStateResult Compute(DateTimeOffset now, string token, DateTimeOffset? lastHeartbeat = null) =>
        LicenseStateMachine.Compute(new LicenseStateContext(now, token, Keys(), lastHeartbeat, null, false, false, null));

    // ---- LIC-03 offline state from absolute token dates (mirrors v_license_state) ----

    [Theory]
    [InlineData(20, 30, 40, LicenseState.Active)]
    [InlineData(7, 17, 27, LicenseState.Active)] // exactly 7 days before expiry: SQL view says active
    [InlineData(0, 10, 20, LicenseState.DueSoon)]
    [InlineData(-1, 9, 19, LicenseState.Grace)]
    [InlineData(-10, 0, 20, LicenseState.Grace)]
    [InlineData(-5, 0, 10, LicenseState.Grace)]   // exactly read_only_after: SQL view says grace
    [InlineData(-20, -10, -5, LicenseState.Locked)] // already 5 days past lock_after
    [InlineData(-40, -30, -20, LicenseState.Locked)]
    public void LIC03_StateFromAbsoluteDates(int paidDays, int readOnlyDays, int lockDays, LicenseState expected)
    {
        var token = ValidToken(paidUntil: Now.AddDays(paidDays),
            readOnlyAfter: Now.AddDays(readOnlyDays), lockAfter: Now.AddDays(lockDays));
        var p = LicenseStateMachine.VerifyToken(token, Keys());
        Assert.Equal(Now.AddDays(paidDays), p.PaidUntil);
        Assert.Equal(Now, Now.AddDays(-7).AddDays(7));
        Assert.Equal(expected, LicenseStateMachine.StateFromTokenDates(p, Now));
        var result = Compute(Now, token, lastHeartbeat: Now);
        Assert.Equal(expected, result.EffectiveState);
    }

    [Fact]
    public void LIC03_StateBoundaries_MatchSqlView()
    {
        // last instant of paid_until is still due_soon; grace/read_only/lock boundaries inclusive.
        var token = ValidToken(paidUntil: Now, readOnlyAfter: Now.AddDays(5), lockAfter: Now.AddDays(15));
        Assert.Equal(LicenseState.DueSoon, Compute(Now, token).EffectiveState);
        Assert.Equal(LicenseState.Grace, Compute(Now.AddTicks(1), token).EffectiveState);
        Assert.Equal(LicenseState.Grace, Compute(Now.AddDays(5), token).EffectiveState);
        Assert.Equal(LicenseState.ReadOnly, Compute(Now.AddDays(5).AddTicks(1), token).EffectiveState);
        Assert.Equal(LicenseState.Locked, Compute(Now.AddDays(15).AddTicks(1), token).EffectiveState);
    }

    [Fact]
    public void LIC03_Suspended_IsLockedNow()
        => Assert.Equal(LicenseState.Locked, Compute(Now, ValidToken(suspended: true)).EffectiveState);

    [Fact]
    public void LIC03_DueSoon_BeginsJustInsideSevenDayBoundary()
    {
        Assert.Equal(LicenseState.Active, Compute(Now, ValidToken(paidUntil: Now.AddDays(7).AddTicks(10))).EffectiveState);
        Assert.Equal(LicenseState.Active, LicenseStateMachine.StateFromTokenDates(
            LicenseStateMachine.VerifyToken(ValidToken(paidUntil: Now.AddDays(7)), Keys()), Now));
        Assert.Equal(LicenseState.DueSoon, LicenseStateMachine.StateFromTokenDates(
            LicenseStateMachine.VerifyToken(ValidToken(paidUntil: Now.AddDays(7).AddTicks(-10)), Keys()), Now));
    }

    // ---- D2 heartbeat stale policy + most-restrictive combination ----

    [Fact]
    public void LIC06_WithinValidUntil_NoBanner()
    {
        var result = Compute(Now, ValidToken(), lastHeartbeat: Now.AddDays(-5));
        Assert.Equal(LicenseState.Active, result.EffectiveState);
        Assert.False(result.ConnectToInternetBanner);
    }

    [Fact]
    public void LIC06_BeyondValidUntil_BannerOnly_DoesNotOverrideDates()
    {
        var heartbeat = Now.AddDays(-15); // token expired yesterday, but not yet +14 days read_only
        var result = Compute(Now, ValidToken(issuedAt: Now.AddDays(-16), paidUntil: Now.AddDays(40),
            readOnlyAfter: Now.AddDays(50), lockAfter: Now.AddDays(60)), lastHeartbeat: Now.AddDays(-15));
        Assert.True(result.ConnectToInternetBanner);
        Assert.Equal(LicenseState.Active, result.EffectiveState);
    }

    [Fact]
    public void LIC06_BeyondValidUntilPlus14_ReadOnly()
    {
        var result = Compute(Now, ValidToken(issuedAt: Now.AddDays(-30), paidUntil: Now.AddDays(40),
            readOnlyAfter: Now.AddDays(50), lockAfter: Now.AddDays(60)), lastHeartbeat: Now.AddDays(-15));
        Assert.True(result.ConnectToInternetBanner);
        Assert.Equal(LicenseState.ReadOnly, result.EffectiveState);
    }

    [Fact]
    public void LIC06_BeyondValidUntilPlus30_Locked()
    {
        var issued = Now.AddDays(-45); // valid_until = 31 days ago; beyond valid_until + 30d
        var result = Compute(Now, ValidToken(issuedAt: issued, paidUntil: Now.AddDays(100),
            readOnlyAfter: Now.AddDays(110), lockAfter: Now.AddDays(120)), lastHeartbeat: issued);
        Assert.Equal(LicenseState.Locked, result.EffectiveState);
    }

    [Fact]
    public void LIC06_NoHeartbeat_UsesIssuedAt()
    {
        var result = Compute(Now, ValidToken(), lastHeartbeat: null); // issued 2 days ago
        Assert.False(result.ConnectToInternetBanner);
        var stale = Compute(Now, ValidToken(issuedAt: Now.AddDays(-45)), lastHeartbeat: null);
        Assert.Equal(LicenseState.Locked, stale.EffectiveState);
    }

    [Fact]
    public void LIC03_PolicyCombination_IsMostRestrictive()
    {
        // Token dates say locked; heartbeat policy cannot make it less restrictive.
        var token = ValidToken(paidUntil: Now.AddDays(-40), readOnlyAfter: Now.AddDays(-35), lockAfter: Now.AddDays(-30));
        var result = Compute(Now, token, lastHeartbeat: Now); // fresh heartbeat
        Assert.Equal(LicenseState.Locked, result.EffectiveState);
        Assert.False(result.ConnectToInternetBanner);
        // A freshly issued renewed token proves contact now and recovers immediately.
        var renewed = Compute(Now, ValidToken(issuedAt: Now, paidUntil: Now.AddDays(60), readOnlyAfter: Now.AddDays(70),
            lockAfter: Now.AddDays(80)), lastHeartbeat: Now.AddDays(-40));
        Assert.Equal(LicenseState.Active, renewed.EffectiveState);
        Assert.False(renewed.ConnectToInternetBanner);
    }

    // ---- LIC-05 never lock mid-checkout ----

    [Fact]
    public void LIC05_SuspendedOpenBill_KeepsPreviousActiveUntilIdle()
    {
        var token = ValidToken(suspended: true);
        var mid = LicenseStateMachine.Compute(new LicenseStateContext(
            Now, token, Keys(), Now, LicenseState.Active, HasOpenBill: true, IsIdle: false, MaxSeenUtc: null));
        Assert.Equal(LicenseState.Locked, mid.ComputedState);
        Assert.Equal(LicenseState.Active, mid.EffectiveState);
        Assert.False(mid.IsNewBusinessWriteAllowed);
        Assert.True(mid.IsCheckoutAllowed); // finishing the existing bill remains permitted until idle

        var done = LicenseStateMachine.Compute(new LicenseStateContext(
            Now, token, Keys(), Now, mid.EffectiveState, HasOpenBill: true, IsIdle: true, MaxSeenUtc: null));
        Assert.Equal(LicenseState.Locked, done.EffectiveState);

        var settled = LicenseStateMachine.Compute(new LicenseStateContext(
            Now, token, Keys(), Now, LicenseState.Active, HasOpenBill: false, IsIdle: false, MaxSeenUtc: null));
        Assert.Equal(LicenseState.Locked, settled.EffectiveState);
    }

    [Fact]
    public void LIC05_RecoveryAppliesImmediately_EvenMidCheckout()
    {
        var mid = LicenseStateMachine.Compute(new LicenseStateContext(
            Now, ValidToken(), Keys(), Now, LicenseState.Locked, HasOpenBill: true, IsIdle: false, MaxSeenUtc: null));
        Assert.Equal(LicenseState.Active, mid.EffectiveState);
    }

    [Fact]
    public void LIC05_ReadOnly_Deferral_Allows_Finish_But_Blocks_New_Business_Writes_Until_Idle()
    {
        var issued = Now.AddDays(-1);
        var token = ValidToken(issuedAt: issued, paidUntil: Now.AddHours(-2),
            readOnlyAfter: Now.AddHours(-1), lockAfter: Now.AddDays(1));
        var mid = LicenseStateMachine.Compute(new LicenseStateContext(
            Now, token, Keys(), Now.AddMinutes(-1), LicenseState.Grace,
            HasOpenBill: true, IsIdle: false, Now));
        Assert.Equal(LicenseState.ReadOnly, mid.ComputedState);
        Assert.Equal(LicenseState.Grace, mid.EffectiveState);
        Assert.True(mid.IsCheckoutAllowed);
        Assert.False(mid.IsNewBusinessWriteAllowed);
        var idle = LicenseStateMachine.Compute(new LicenseStateContext(
            Now, token, Keys(), Now, mid.EffectiveState,
            HasOpenBill: false, IsIdle: true, Now));
        Assert.Equal(LicenseState.ReadOnly, idle.EffectiveState);
        Assert.False(idle.IsCheckoutAllowed);
        Assert.False(idle.IsNewBusinessWriteAllowed);
    }

    // ---- LIC-06 clock rollback ----

    [Fact]
    public void LIC06_RollbackBeyondFiveMinutes_BlocksCheckout()
    {
        var result = LicenseStateMachine.Compute(new LicenseStateContext(
            Now, ValidToken(), Keys(), Now, null, false, false, Now.AddMinutes(6)));
        Assert.True(result.IsClockRollback);
        Assert.Equal("Fix the PC date/time", result.ClockMessage);
        Assert.False(result.IsCheckoutAllowed);
    }

    [Fact]
    public void LIC06_RollbackExactlyFiveMinutes_IsAllowed()
    {
        var result = LicenseStateMachine.Compute(new LicenseStateContext(
            Now, ValidToken(), Keys(), Now, null, false, false, Now.AddMinutes(5)));
        Assert.False(result.IsClockRollback);
        Assert.True(result.IsCheckoutAllowed);
        Assert.True(result.IsNewBusinessWriteAllowed);
    }

    // ---- LIC-06/SYN-07 drift (ack key = Asia/Karachi local calendar day) ----

    [Theory]
    [InlineData(2, false, false)]    // 2 min exactly: no banner
    [InlineData(3, true, false)]     // > 2: banner only
    [InlineData(30, true, false)]    // 30 exactly: banner, no mandatory acknowledgement
    public void LIC06_DriftBannerThresholds(int minutes, bool banner, bool acknowledgement)
    {
        var result = LicenseStateMachine.EvaluateClockDrift(TimeSpan.FromMinutes(minutes), "2026-11-18", null);
        Assert.Equal(banner, result.ClockDriftBanner);
        Assert.Equal(acknowledgement, result.ManagerDriftAcknowledgementRequired);
    }

    [Fact]
    public void LIC06_DriftOver30_AckOncePerKarachiDay()
    {
        var drift = TimeSpan.FromMinutes(-31); // absolute value, either sign
        var needed = LicenseStateMachine.EvaluateClockDrift(drift, "2026-11-19", null);
        Assert.True(needed.ClockDriftBanner);
        Assert.True(needed.ManagerDriftAcknowledgementRequired);
        var ackedToday = LicenseStateMachine.EvaluateClockDrift(drift, "2026-11-19", "2026-11-19");
        Assert.False(ackedToday.ManagerDriftAcknowledgementRequired);
        var ackedYesterday = LicenseStateMachine.EvaluateClockDrift(drift, "2026-11-19", "2026-11-18");
        Assert.True(ackedYesterday.ManagerDriftAcknowledgementRequired);
    }

    // ---- LIC-02 Ed25519 compact token verification ----

    [Fact]
    public void LIC02_ValidToken_VerifiesAndPayloadParsed()
    {
        var license = LicenseStateMachine.VerifyToken(ValidToken(), Keys());
        Assert.Equal("salon-1", license.Salon);
        Assert.Equal("device-1", license.Device);
        Assert.Equal("pro", license.Plan);
        Assert.Equal("Test Salon", license.DisplayName);
        Assert.True(license.Features["barcode"]);
        Assert.Equal("test-key", license.KeyId);
        Assert.False(license.Suspended);
        Assert.Equal(license.IssuedAt.AddDays(14), license.ValidUntil);
    }

    [Fact]
    public void LIC02_ValidUntilNotExactlyIssuedPlus14_Fails()
    {
        var token = Sign(new Dictionary<string, object?>
        {
            ["salon"] = "s", ["device"] = "d", ["plan"] = "pro", ["features"] = new { },
            ["display_name"] = "X", ["paid_until"] = Now, ["read_only_after"] = Now,
            ["lock_after"] = Now, ["suspended"] = false,
            ["issued_at"] = Now, ["valid_until"] = Now.AddDays(13), ["kid"] = "test-key"
        });
        Assert.Throws<InvalidLicenseTokenException>(() => LicenseStateMachine.VerifyToken(token, Keys()));
    }

    [Fact]
    public void LIC02_ChronologyViolations_Fail()
    {
        Assert.Throws<InvalidLicenseTokenException>(() => LicenseStateMachine.VerifyToken(
            ValidToken(readOnlyAfter: Now.AddDays(-1)), Keys())); // read_only < paid_until
        Assert.Throws<InvalidLicenseTokenException>(() => LicenseStateMachine.VerifyToken(
            ValidToken(lockAfter: Now.AddDays(15)), Keys()));     // lock < read_only
    }

    [Fact]
    public void LIC02_UnknownKid_Fails()
    {
        var token = Sign(new Dictionary<string, object?>
        {
            ["salon"] = "s", ["device"] = "d", ["plan"] = "p", ["features"] = new { },
            ["display_name"] = "X", ["paid_until"] = Now, ["read_only_after"] = Now, ["lock_after"] = Now,
            ["suspended"] = false, ["issued_at"] = Now, ["valid_until"] = Now.AddDays(14), ["kid"] = "unknown-key"
        });
        Assert.Throws<InvalidLicenseTokenException>(() => LicenseStateMachine.VerifyToken(token, Keys()));
    }

    [Fact]
    public void LIC02_MissingPublicKey_Fails()
        => Assert.Throws<InvalidLicenseTokenException>(() =>
            LicenseStateMachine.VerifyToken(ValidToken(), new Dictionary<string, byte[]>()));

    [Fact]
    public void LIC02_PayloadTamper_Fails()
    {
        var parts = ValidToken().Split('.');
        var dict = JsonSerializer.Deserialize<Dictionary<string, object?>>(Base64UrlDecode(parts[0]))!;
        dict["plan"] = "enterprise-tampered";
        var forged = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(dict))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_') + "." + parts[1];
        Assert.Throws<InvalidLicenseTokenException>(() => LicenseStateMachine.VerifyToken(forged, Keys()));
    }

    [Fact]
    public void LIC02_SignatureTamper_Fails()
    {
        var parts = ValidToken().Split('.');
        var sig = Base64UrlDecode(parts[1]);
        sig[0] ^= 0xFF;
        var forged = parts[0] + "." + Convert.ToBase64String(sig).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Throws<InvalidLicenseTokenException>(() => LicenseStateMachine.VerifyToken(forged, Keys()));
    }

    [Theory]
    [InlineData("not-a-token")]
    [InlineData("")]
    [InlineData("a.b.c")]
    public void LIC02_MalformedToken_FailsConsistently(string token)
        => Assert.Throws<InvalidLicenseTokenException>(() => LicenseStateMachine.VerifyToken(token, Keys()));

    [Fact]
    public void LIC06_Exact_Offline_Ladder_Boundaries_Are_Unchanged_Until_One_Microsecond_After()
    {
        var token = ValidToken(issuedAt: Now.AddDays(-14), paidUntil: Now.AddYears(1),
            readOnlyAfter: Now.AddYears(2), lockAfter: Now.AddYears(3));
        var validUntil = Now; // issued + 14d
        foreach (var (days, expected) in new[] { (0, LicenseState.Active), (14, LicenseState.Active),
                     (15, LicenseState.ReadOnly), (30, LicenseState.ReadOnly), (31, LicenseState.Locked) })
        {
            var at = Now.AddDays(days);
            Assert.Equal(expected, Compute(at, token, lastHeartbeat: Now).EffectiveState);
        }
        Assert.Equal(LicenseState.Active, Compute(validUntil.AddTicks(10), token, lastHeartbeat: Now).EffectiveState);
        Assert.Equal(LicenseState.ReadOnly, Compute(Now.AddDays(14).AddTicks(10), token, lastHeartbeat: Now).EffectiveState);
        Assert.Equal(LicenseState.Locked, Compute(Now.AddDays(30).AddTicks(10), token, lastHeartbeat: Now).EffectiveState);
        Assert.Equal(Now, LicenseStateMachine.VerifyToken(token, Keys()).ValidUntil);
    }

    [Fact]
    public void LIC06_Offline_Deadlines_Use_SignedValidUntil_Not_Heartbeat_Extensions()
    {
        var locked = Compute(Now, ValidToken(issuedAt: Now.AddDays(-45), paidUntil: Now.AddYears(1),
            readOnlyAfter: Now.AddYears(1).AddDays(1), lockAfter: Now.AddYears(1).AddDays(2)), lastHeartbeat: Now.AddDays(-15));
        Assert.True(locked.ConnectToInternetBanner);
        Assert.Equal(LicenseState.Locked, locked.EffectiveState);
        var readOnly = Compute(Now, ValidToken(issuedAt: Now.AddDays(-30), paidUntil: Now.AddYears(1),
            readOnlyAfter: Now.AddYears(1).AddDays(1), lockAfter: Now.AddYears(1).AddDays(2)), lastHeartbeat: Now.AddDays(-19));
        Assert.Equal(LicenseState.ReadOnly, readOnly.EffectiveState);
    }

    [Fact]
    public void LIC06_Rollback_Blocks_New_Writes_Even_When_Open_Bill_Has_Checkout_Deferral()
    {
        var token = ValidToken(suspended: true);
        var result = LicenseStateMachine.Compute(new LicenseStateContext(
            Now, token, Keys(), Now, LicenseState.Active, HasOpenBill: true, IsIdle: false, Now.AddMinutes(6)));
        Assert.True(result.IsClockRollback);
        Assert.False(result.IsCheckoutAllowed);
        Assert.False(result.IsNewBusinessWriteAllowed);
    }

    [Theory]
    [InlineData("features")]
    [InlineData("paid_until")]
    [InlineData("issued_at")]
    public void LIC02_Omitted_Required_Fields_Fail(string omitted)
    {
        var parsed = JsonSerializer.Deserialize<Dictionary<string, object?>>(Base64UrlDecode(ValidToken().Split('.')[0]))!;
        parsed.Remove(omitted);
        Assert.Throws<InvalidLicenseTokenException>(() => LicenseStateMachine.VerifyToken(Sign(parsed), Keys()));
    }

    [Fact]
    public void LIC02_Seven_Fractional_Digits_Are_Rejected()
    {
        var token = ValidToken(paidUntil: Now.AddTicks(1)); // beyond SQL microsecond precision
        Assert.Throws<InvalidLicenseTokenException>(() => LicenseStateMachine.VerifyToken(token, Keys()));
    }

    [Fact]
    public void LIC02_Known_Kid_With_Wrong_Signing_Key_Fails()
    {
        using var another = Key.Create(SignatureAlgorithm.Ed25519);
        var parts = ValidToken().Split('.');
        var payload = Base64UrlDecode(parts[0]);
        var forgedSignature = Convert.ToBase64String(SignatureAlgorithm.Ed25519.Sign(another, payload))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Throws<InvalidLicenseTokenException>(() => LicenseStateMachine.VerifyToken(parts[0] + "." + forgedSignature, Keys()));
    }

    private static byte[] Base64UrlDecode(string s)
        => Convert.FromBase64String(s.Replace('-', '+').Replace('_', '/') + new string('=', (4 - s.Length % 4) % 4));
}
