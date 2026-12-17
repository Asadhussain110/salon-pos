using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;

namespace Salon.Sync;

// SQL locks the scalar close fields, but permits edits to approval and denominations.
// Conditional PATCH prevents a stale PC from replacing either, even across a retry race.
internal static class TillPatch
{
    private static SalonRestException Conflict() =>
        new("till_sessions", HttpStatusCode.Conflict, serverMessage: "Till update conflicts with the saved session.");

    public static string Guard(string payload)
    {
        var patch = JsonNode.Parse(payload)!.AsObject();
        bool ValidActorAndTime(string who, string when) =>
            Guid.TryParse(patch[who]?.ToString(), out var id) && id != Guid.Empty &&
            DateTimeOffset.TryParse(patch[when]?.ToString(), CultureInfo.InvariantCulture,
                DateTimeStyles.None, out _);
        if (patch.ContainsKey("closed_at"))
        {
            if (!ValidActorAndTime("closed_by", "closed_at") ||
                patch["approved_at"] != null || patch["approved_by"] != null ||
                !decimal.TryParse(patch["closing_cash_counted"]?.ToString(), NumberStyles.Number,
                    CultureInfo.InvariantCulture, out var amount)) throw Conflict();
            // A different count must reach guard_till_session for its original P0001 message.
            return "&or=(closed_at.is.null,closing_cash_counted.neq." + amount.ToString(CultureInfo.InvariantCulture) + ")";
        }
        if (patch.Any(p => p.Key.StartsWith("clos", StringComparison.Ordinal))) throw Conflict();
        if (ValidActorAndTime("approved_by", "approved_at"))
            return "&closed_at=not.is.null&approved_at=is.null&approved_by=is.null";
        throw Conflict();
    }

    // Let PostgreSQL apply its own timestamptz precision, including legacy seven-digit fractions.
    public static string ReplayTime(string payload)
    {
        var patch = JsonNode.Parse(payload)!.AsObject();
        var time = patch["closed_at"] != null ? "closed_at" : "approved_at";
        return $"&{time}=eq." + Uri.EscapeDataString(patch[time]!.GetValue<string>());
    }

    public static void CheckReplay(string payload, string saved)
    {
        var patch = JsonNode.Parse(payload)!.AsObject();
        var rows = JsonNode.Parse(saved)?.AsArray();
        if (rows?.Count != 1) throw Conflict();
        var row = rows[0]!.AsObject();
        var closing = patch["closed_at"] != null;
        var actor = closing ? "closed_by" : "approved_by";
        if (row["closed_at"] == null || row[actor] == null ||
            row[actor]!.GetValue<Guid>() != patch[actor]!.GetValue<Guid>())
            throw Conflict();
        if (closing && (!JsonNode.DeepEquals(row["closing_denominations"], patch["closing_denominations"]) ||
            row["closing_cash_counted"]!.GetValue<decimal>() !=
                decimal.Parse(patch["closing_cash_counted"]!.ToString(), CultureInfo.InvariantCulture)))
            throw Conflict();
    }
}
