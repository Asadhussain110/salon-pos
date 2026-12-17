using System.Globalization;

namespace Salon.Sync;

/// <summary>
/// D4/SYN-07: drift = server time − local time taken from the HTTP <c>Date</c> header, corrected
/// by half the round trip. Pure and platform-neutral: callers pass explicit clock readings
/// (a <see cref="TimeProvider"/> in production, fakes in tests). A missing or malformed header
/// yields <c>null</c>: no crash and no drift update.
/// </summary>
public static class ClockDrift
{
    public static TimeSpan? FromServerTime(DateTimeOffset? serverTime, DateTimeOffset requestSentUtc, DateTimeOffset responseReceivedUtc)
    {
        if (serverTime is not { } time) return null;
        var midpoint = requestSentUtc + (responseReceivedUtc - requestSentUtc) / 2;
        return time - midpoint;
    }

    /// <summary>Strict RFC 1123 (HTTP Date) parsing: partial or garbage headers are rejected, never guessed.</summary>
    public static TimeSpan? FromHttpDate(string? dateHeader, DateTimeOffset requestSentUtc, DateTimeOffset responseReceivedUtc)
    {
        if (string.IsNullOrWhiteSpace(dateHeader)) return null;
        if (!DateTimeOffset.TryParseExact(dateHeader.Trim(), "R", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var serverTime)) return null;
        return FromServerTime(serverTime, requestSentUtc, responseReceivedUtc);
    }
}

// Event time only. Licence, rollback and retry decisions must keep using the raw clock.
public sealed class TransactionClock(TimeProvider raw, Func<TimeSpan?> serverMinusLocal) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => raw.GetUtcNow() + (serverMinusLocal() ?? TimeSpan.Zero);
}
