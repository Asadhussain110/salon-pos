using System.Text.Json;
using System.Text.Json.Serialization;
using NSec.Cryptography;

namespace Salon.Core;

/// <summary>LIC-03 license states, ordered by severity (max = most restrictive).</summary>
public enum LicenseState
{
    Active = 0,
    DueSoon = 1,
    Grace = 2,
    ReadOnly = 3,
    Locked = 4,
}

/// <summary>Every token/format/verification problem surfaces as this one exception (no crypto internals).</summary>
public class InvalidLicenseTokenException
    : InvalidOperationException
{
    public InvalidLicenseTokenException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>LIC-02 verified token payload. All timestamps are absolute UTC (D2, offline-capable).</summary>
public sealed record LicensePayload(
    string Salon, string Device, string Plan,
    IReadOnlyDictionary<string, bool> Features,
    string DisplayName, DateTimeOffset PaidUntil, DateTimeOffset ReadOnlyAfter,
    DateTimeOffset LockAfter, bool Suspended, DateTimeOffset IssuedAt,
    DateTimeOffset ValidUntil, string KeyId);

/// <summary>
/// Inputs for one pure evaluation. <paramref name="PreviousEffectiveState"/> is the currently
/// displayed state (null on first run); LastSuccessfulHeartbeatUtc is sync metadata for the
/// later heartbeat client. The signed token's valid_until governs D2 offline restrictions.
/// </summary>
public sealed record LicenseStateContext(
    DateTimeOffset NowUtc,
    string Token,
    IReadOnlyDictionary<string, byte[]> PublicKeysByKid,
    DateTimeOffset? LastSuccessfulHeartbeatUtc,
    LicenseState? PreviousEffectiveState,
    bool HasOpenBill,
    bool IsIdle,
    DateTimeOffset? MaxSeenUtc);

public sealed record LicenseStateResult(
    LicenseState ComputedState,
    LicenseState EffectiveState,
    bool ConnectToInternetBanner,
    bool IsClockRollback,
    bool IsCheckoutAllowed,
    bool IsNewBusinessWriteAllowed,
    string? ClockMessage);

public sealed record ClockDriftResult(
    bool ClockDriftBanner,
    bool ManagerDriftAcknowledgementRequired);

/// <summary>
/// D2 / LIC-02,03,05,06. Pure: no IO apart from in-memory token decoding and Ed25519
/// verification. Persisted max_seen_utc (DPAPI) is supplied by the caller (slice 5).
/// </summary>
public static class LicenseStateMachine
{
    private static readonly TimeSpan TokenValidity = TimeSpan.FromDays(14);
    private static readonly TimeSpan OfflineReadOnlyAfter = TimeSpan.FromDays(14); // valid_until + 14d
    private static readonly TimeSpan OfflineLockAfter = TimeSpan.FromDays(30);     // valid_until + 30d
    private static readonly TimeSpan RollbackAllowance = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan DriftBannerThreshold = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan DriftAckThreshold = TimeSpan.FromMinutes(30);

    /// <summary>
    /// R5R-1: activation and heartbeat reject a signed token whose issued_at is more than
    /// this far in the future. Five minutes matches D2's existing clock-skew/rollback scale
    /// (RollbackAllowance) and absorbs ordinary server/client clock error without accepting
    /// a token that could extend valid_until by days.
    /// </summary>
    public static readonly TimeSpan IssuedAtSkewTolerance = TimeSpan.FromMinutes(5);

    /// <summary>R5R-1: throws InvalidLicenseTokenException when issued_at exceeds now + skew.</summary>
    public static void EnsureIssuedAtNotInFuture(LicensePayload payload, DateTimeOffset nowUtc)
    {
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.IssuedAt > nowUtc + IssuedAtSkewTolerance)
            throw new InvalidLicenseTokenException("License token issued_at is in the future.");
    }

    /// <summary>
    /// LIC-02: verifies base64url(JSON) + "." + base64url(64-byte Ed25519 signature).
    /// publicKeysByKid: kid -> raw 32-byte NSec Ed25519 public key. Throws InvalidLicenseTokenException
    /// for malformed input, unknown kid, bad signature/chronology - never crypto internals.
    /// </summary>
    public static LicensePayload VerifyToken(string token, IReadOnlyDictionary<string, byte[]> publicKeysByKid)
    {
        if (string.IsNullOrEmpty(token))
            throw new InvalidLicenseTokenException("License token is empty.");
        if (publicKeysByKid is null)
            throw new ArgumentNullException(nameof(publicKeysByKid));
        var parts = token.Split('.');
        if (parts.Length != 2)
            throw new InvalidLicenseTokenException("License token must be payload.signature.");
        try
        {
            var payloadBytes = Base64UrlDecode(parts[0]);
            var signature = Base64UrlDecode(parts[1]);
            if (signature.Length != 64)
                throw new InvalidLicenseTokenException("License signature must be 64 bytes.");
            var json = JsonDocument.Parse(payloadBytes);
            if (json.RootElement.ValueKind != JsonValueKind.Object)
                throw new InvalidLicenseTokenException("License payload must be a JSON object");
            var present = json.RootElement.EnumerateObject().Select(property => property.Name).ToHashSet();
            var required = new[] {"salon", "device", "plan", "features", "display_name", "paid_until",
                "read_only_after", "lock_after", "suspended", "issued_at", "valid_until", "kid"};
            if (required.Any(name => !present.Contains(name)))
                throw new InvalidLicenseTokenException("License token required fields are missing.");
            var payload = json.Deserialize<TokenDto>()
                          ?? throw new InvalidLicenseTokenException("License payload is empty.");
            if (string.IsNullOrWhiteSpace(payload.KeyId) || !publicKeysByKid.TryGetValue(payload.KeyId, out var rawKey))
                throw new InvalidLicenseTokenException("License token key id is unknown.");
            var key = PublicKey.Import(SignatureAlgorithm.Ed25519, rawKey, KeyBlobFormat.RawPublicKey);
            if (!SignatureAlgorithm.Ed25519.Verify(key, payloadBytes, signature))
                throw new InvalidLicenseTokenException("License signature verification failed.");
            return Validate(payload);
        }
        catch (InvalidLicenseTokenException) { throw; }
        catch (Exception ex)
        {
            throw new InvalidLicenseTokenException("License token is malformed or failed verification.", ex);
        }
    }

    /// <summary>
    /// Heartbeat absence follows the signed token's absolute validity deadlines, never an
    /// extension based on a prior heartbeat. Fresh activation's issued token has its own 14 days.
    /// </summary>
    private static LicenseState OfflineStateFromHeartbeat(DateTimeOffset now, DateTimeOffset validUntil)
    {
        if (DateTimeOffset.Compare(now, validUntil.Add(OfflineLockAfter)) > 0) return LicenseState.Locked;
        if (DateTimeOffset.Compare(now, validUntil.Add(OfflineReadOnlyAfter)) > 0) return LicenseState.ReadOnly;
        return LicenseState.Active;
    }

    /// <summary>Offline subscription state; mirrors sql/01 v_license_state exactly (inclusive boundaries).</summary>
    public static LicenseState StateFromTokenDates(LicensePayload p, DateTimeOffset now)
    {
        if (p.Suspended) return LicenseState.Locked;
        if (DateTimeOffset.Compare(now, p.PaidUntil.AddDays(-7)) <= 0) return LicenseState.Active;
        if (DateTimeOffset.Compare(now, p.PaidUntil) <= 0) return LicenseState.DueSoon;
        if (DateTimeOffset.Compare(now, p.ReadOnlyAfter) <= 0) return LicenseState.Grace;
        if (DateTimeOffset.Compare(now, p.LockAfter) <= 0) return LicenseState.ReadOnly;
        return LicenseState.Locked;
    }

    public static LicenseStateResult Compute(LicenseStateContext context)
    {
        if (context is null) throw new ArgumentNullException(nameof(context));
        var payload = VerifyToken(context.Token, context.PublicKeysByKid);
        var dateState = StateFromTokenDates(payload, context.NowUtc);
        var offlineState = OfflineStateFromHeartbeat(context.NowUtc, payload.ValidUntil);
        var connectBanner = DateTimeOffset.Compare(context.NowUtc, payload.ValidUntil) > 0;
        var computed = (LicenseState)Math.Max((int)dateState, (int)offlineState);

        // LIC-05: restrictions wait for the next idle moment while a bill is open; recovery is instant.
        var deferring = context.HasOpenBill && !context.IsIdle && context.PreviousEffectiveState is { } previous
            && computed > previous;
        var effective = deferring ? context.PreviousEffectiveState!.Value : computed;

        // LIC-05 protects ONLY the existing open bill; computed (not deferred) state gates new work.
        var rollback = context.MaxSeenUtc is { } maxSeen && context.NowUtc < maxSeen - RollbackAllowance;
        return new LicenseStateResult(computed, effective, connectBanner, rollback,
            IsCheckoutAllowed: !rollback && (deferring || effective < LicenseState.ReadOnly),
            IsNewBusinessWriteAllowed: !rollback && computed < LicenseState.ReadOnly,
            ClockMessage: rollback ? "Fix the PC date/time" : null);
    }

    /// <summary>
    /// D2/SYN-07 drift: absolute server-local difference; &gt;2 min banner, &gt;30 min manager ack.
    /// <paramref name="karachiToday"/> is the Asia/Karachi local date "yyyy-MM-dd" (UXX-02);
    /// <paramref name="lastAcknowledgedKarachiDay"/> is the persisted ack (same format) or null.
    /// Exactly 30 min: banner only. Exactly 5/2 min tolerances are inclusive.
    /// </summary>
    public static ClockDriftResult EvaluateClockDrift(TimeSpan serverMinusLocal,
        string karachiToday, string? lastAcknowledgedKarachiDay)
    {
        if (string.IsNullOrWhiteSpace(karachiToday))
            throw new ArgumentException("Karachi day is required", nameof(karachiToday));
        var abs = serverMinusLocal.Duration();
        return new ClockDriftResult(
            abs > DriftBannerThreshold,
            abs > DriftAckThreshold && karachiToday != lastAcknowledgedKarachiDay);
    }

    private static LicensePayload Validate(TokenDto p)
    {
        if (string.IsNullOrWhiteSpace(p.Salon) || string.IsNullOrWhiteSpace(p.Device) ||
            string.IsNullOrWhiteSpace(p.Plan) || string.IsNullOrWhiteSpace(p.DisplayName))
            throw new InvalidLicenseTokenException("License token required fields are missing.");
        if (p.Features is null)
            throw new InvalidLicenseTokenException("License token required fields are missing.");
        if (new[] { p.PaidUntil, p.ReadOnlyAfter, p.LockAfter, p.IssuedAt, p.ValidUntil }.Any(IsDefault))
            throw new InvalidLicenseTokenException("License token required fields are missing.");
        if (new[] { p.PaidUntil, p.ReadOnlyAfter, p.LockAfter, p.IssuedAt, p.ValidUntil }.Any(HasSubMicrosecondPrecision))
            throw new InvalidLicenseTokenException("License timestamps must have at most microsecond precision, as in SQL.");
        if (p.ValidUntil != p.IssuedAt + TokenValidity)
            throw new InvalidLicenseTokenException("License valid_until must equal issued_at + 14 days.");
        if (p.ReadOnlyAfter < p.PaidUntil || p.LockAfter < p.ReadOnlyAfter)
            throw new InvalidLicenseTokenException("License chronology must be paid_until <= read_only_after <= lock_after.");
        return new LicensePayload(p.Salon!, p.Device!, p.Plan!, p.Features ?? new Dictionary<string, bool>(),
            p.DisplayName!, p.PaidUntil, p.ReadOnlyAfter, p.LockAfter, p.Suspended, p.IssuedAt, p.ValidUntil, p.KeyId!);
    }

    private static bool IsDefault(DateTimeOffset value) => value == default;

    private static bool HasSubMicrosecondPrecision(DateTimeOffset value) =>
        value.Ticks % TimeSpan.TicksPerMicrosecond != 0;

    private static byte[] Base64UrlDecode(string value)
    {
        if (value.Length == 0 || value.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
            throw new InvalidLicenseTokenException("Token is not base64url.");
        var decoded = Convert.FromBase64String(value.Replace('-', '+').Replace('_', '/')
            + new string('=', (4 - value.Length % 4) % 4));
        var canonical = Convert.ToBase64String(decoded).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        if (!string.Equals(value, canonical, StringComparison.Ordinal))
            throw new InvalidLicenseTokenException("Token is not canonical base64url.");
        return decoded;
    }

    private sealed class TokenDto
    {
        [JsonPropertyName("salon")] public string? Salon { get; set; }
        [JsonPropertyName("device")] public string? Device { get; set; }
        [JsonPropertyName("plan")] public string? Plan { get; set; }
        [JsonPropertyName("features")] public Dictionary<string, bool>? Features { get; set; }
        [JsonPropertyName("display_name")] public string? DisplayName { get; set; }
        [JsonPropertyName("paid_until")] public DateTimeOffset PaidUntil { get; set; }
        [JsonPropertyName("read_only_after")] public DateTimeOffset ReadOnlyAfter { get; set; }
        [JsonPropertyName("lock_after")] public DateTimeOffset LockAfter { get; set; }
        [JsonPropertyName("suspended")] public bool Suspended { get; set; }
        [JsonPropertyName("issued_at")] public DateTimeOffset IssuedAt { get; set; }
        [JsonPropertyName("valid_until")] public DateTimeOffset ValidUntil { get; set; }
        [JsonPropertyName("kid")] public string? KeyId { get; set; }
    }
}
