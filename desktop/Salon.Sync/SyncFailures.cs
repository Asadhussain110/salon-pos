using System.Net;
using System.Text.RegularExpressions;
namespace Salon.Sync;
public enum SyncFailureKind { Network, Auth, License, Dependency, Conflict, Validation, Protocol }
public static class SyncFailureClassifier
{
    public static SyncFailureKind Classify(SalonRestException error, string table, bool licenseLocked)
    {
        if (error.StatusCode == HttpStatusCode.TooManyRequests || error.StatusCode == HttpStatusCode.RequestTimeout ||
            error.PostgresCode is "40001" or "PGRST204" || (int)error.StatusCode >= 500) return SyncFailureKind.Network;
        if (error.PostgresCode == "23503") return SyncFailureKind.Dependency;
        if (error.PostgresCode == "23505") return SyncFailureKind.Conflict;
        if (error.PostgresCode == "P0001") return SyncFailureKind.Validation;
        if (error.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            return licenseLocked && error.StatusCode == HttpStatusCode.Forbidden ? SyncFailureKind.License : SyncFailureKind.Auth;
        return SyncFailureKind.Validation;
    }
    public static bool CanRemap(string table) => table is "customers" or "products" or "service_categories";
}
public static class SyncBackoff
{
    public static TimeSpan Calculate(int attempts, double sample) => TimeSpan.FromSeconds(Math.Min(300,
        Math.Min(300, 2d * Math.Pow(2, Math.Clamp(attempts, 1, 20) - 1)) * (1 + Math.Clamp(sample, 0, 1) / 2)));
}
internal static class SyncErrorText
{
    private static readonly Regex Jwt = new(@"[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+", RegexOptions.Compiled);
    private static readonly Regex Pin = new(@"\$2[aby]\$\d{2}\$[./A-Za-z0-9]{20,}", RegexOptions.Compiled);
    private static readonly Regex AssignedSecret = new(@"(?i)\b(refresh_token|pin|password|token|bearer|phone|cnic)\b\s*[:=]?\s*(?:\+?\d[\d\s()+-]{4,}\d|[A-Za-z0-9_./+-]{4,})", RegexOptions.Compiled);
    private static readonly Regex Digits = new(@"(?<!\d)\+?\d[\d\s()+-]{8,}\d(?!\d)", RegexOptions.Compiled);
    public static string Redact(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "Server rejected the row.";
        var safe = Digits.Replace(AssignedSecret.Replace(Pin.Replace(Jwt.Replace(text.Trim(), "<redacted>"), "<redacted>"), "$1 <redacted>"), "<redacted>");
        return safe.Length <= 500 ? safe : safe[..500];
    }

    /// <summary>STF-05: exact dynamic secrets (a raw PIN) are removed before general redaction.</summary>
    public static string? RedactExact(string? text, string? secret) =>
        string.IsNullOrEmpty(text) || string.IsNullOrEmpty(secret)
            ? text
            : text.Replace(secret, "<redacted>", StringComparison.Ordinal);
}
