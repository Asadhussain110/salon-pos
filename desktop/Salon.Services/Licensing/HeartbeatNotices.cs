using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text.Json;

namespace Salon.Services.Licensing;

/// <summary>
/// LIC-09/UXX-04: one sanitized announcement addressed to every salon or this salon.
/// Immutable, platform-neutral data; raw fields are never rendered — use the escaped output.
/// </summary>
public sealed record SalonAnnouncement(Guid Id, string Title, string Body, DateTimeOffset StartsAt, DateTimeOffset? EndsAt)
{
    /// <summary>HTML-escaped display output (never executable).</summary>
    public string TitleHtml => WebUtility.HtmlEncode(Title);
    /// <summary>HTML-escaped display output (never executable).</summary>
    public string BodyHtml => WebUtility.HtmlEncode(Body);
}

/// <summary>
/// LIC-09: newest release notice. Sha256/Signature pass through UNVERIFIED; signature
/// verification and the update itself belong to slice 11.
/// </summary>
public sealed record UpdateNotice(string Version, string Channel, bool MinRequired, string? Sha256, string? Signature);

/// <summary>LIC-09/UXX-04: immutable banner data parsed from one heartbeat response.</summary>
public sealed record HeartbeatNotices(IReadOnlyList<SalonAnnouncement> Announcements, UpdateNotice? Release)
{
    /// <summary>Bound mirrors of the server-side limits (R4S-14) plus client display bounds.</summary>
    public const int MaxAnnouncements = 50, MaxTitleLength = 200, MaxBodyLength = 4000, MaxVersionLength = 32, MaxSha256Length = 128, MaxSignatureLength = 1024;
    public static HeartbeatNotices Empty { get; } = new([], null);

    /// <summary>
    /// True when the newest release sets min_required: the app must update at the next idle
    /// moment (LIC-05 pattern — never interrupt an open checkout). Data only; 5.5/11 apply it.
    /// </summary>
    public bool MustUpdateAtNextIdle => Release is { MinRequired: true };

    /// <summary>
    /// Pure parse from the heartbeat response. Malformed containers, entries and release are
    /// dropped, never fatal. Expired/future announcements are filtered by the injected clock;
    /// every text is stripped of control/format characters and length-bounded.
    /// </summary>
    public static HeartbeatNotices Parse(JsonElement root, string salonId, TimeProvider clock)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("announcements", out var announcementsElement) ||
            announcementsElement.ValueKind != JsonValueKind.Array || !root.TryGetProperty("release", out var releaseElement)) return Empty;
        var now = clock.GetUtcNow();
        var announcements = new List<SalonAnnouncement>();
        foreach (var entry in announcementsElement.EnumerateArray())
        {
            if (announcements.Count == MaxAnnouncements || entry.ValueKind != JsonValueKind.Object) continue;
            if (!Guid.TryParse(Text(entry, "id"), out var id) ||
                !TryText(entry, "title", MaxTitleLength, out var title) ||
                !TryText(entry, "body", MaxBodyLength, out var body) ||
                !TryTimestamp(entry, "starts_at", allowNull: false, out var startsAt) ||
                !TryTimestamp(entry, "ends_at", allowNull: true, out var endsAt) ||
                !AllowedSalon(entry, salonId)) continue; // malformed entries are dropped, not fatal
            if (startsAt!.Value > now || endsAt <= now) continue; // future or expired (injected clock)
            announcements.Add(new SalonAnnouncement(id, title, body, startsAt!.Value, endsAt));
        }
        return new HeartbeatNotices(announcements, ParseRelease(releaseElement));
    }

    private static UpdateNotice? ParseRelease(JsonElement release)
    {
        if (release.ValueKind != JsonValueKind.Object) return null;
        var channel = Text(release, "channel");
        var version = Strip(Text(release, "version"));
        // An over-length version/sha256/signature is dropped, never truncated into a different value.
        if (version is null || version.Length > MaxVersionLength || channel is not ("stable" or "beta") ||
            !release.TryGetProperty("min_required", out var required) ||
            required.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            !char.IsAsciiLetterOrDigit(version[0]) || version.Skip(1).Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))) return null;
        return new UpdateNotice(version, channel, required.GetBoolean(),
            Bounded(release, "sha256", MaxSha256Length), Bounded(release, "signature", MaxSignatureLength));
    }

    private static bool AllowedSalon(JsonElement entry, string salonId)
    {
        // D14 does not require target_salon_id: an omitted target is a global
        // announcement, exactly like an explicit null. Only a different salon id
        // (or a malformed non-string/non-null value) is excluded.
        if (!entry.TryGetProperty("target_salon_id", out var target)) return true;
        return target.ValueKind == JsonValueKind.Null ||
            (target.ValueKind == JsonValueKind.String && string.Equals(target.GetString(), salonId, StringComparison.OrdinalIgnoreCase));
    }

    private static string? Text(JsonElement entry, string name) =>
        entry.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool TryText(JsonElement entry, string name, int limit, [NotNullWhen(true)] out string? value)
    {
        value = null;
        var text = Strip(Text(entry, name));
        if (text is null || text.Length == 0) return false;
        if (text.Length <= limit) { value = text; return true; }
        // Truncate without splitting a UTF-16 surrogate pair.
        value = text[..(char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit)];
        return true;
    }

    private static bool TryTimestamp(JsonElement entry, string name, bool allowNull, out DateTimeOffset? value)
    {
        value = null;
        if (!entry.TryGetProperty(name, out var element)) return false;
        if (element.ValueKind == JsonValueKind.Null) return allowNull;
        return element.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(element.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) &&
            (value = parsed.ToUniversalTime()) is not null;
    }

    private static string? Bounded(JsonElement entry, string name, int limit)
    {
        var text = Strip(Text(entry, name));
        return text is not null && text.Length <= limit ? text : null; // over-length passthrough data is dropped, never corrupted
    }

    /// <summary>Strips control (Cc) and format (Cf) characters — bidi overrides and zero-width spoofs cannot survive.</summary>
    private static string? Strip(string? text) =>
        text is null ? null : new string(text.Where(c => char.GetUnicodeCategory(c) is not (UnicodeCategory.Control or UnicodeCategory.Format)).ToArray());
}
