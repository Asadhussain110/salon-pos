using System.Text.Json;
using System.Text.Json.Nodes;
using Salon.Data;

namespace Salon.Sync;

/// <summary>
/// D4/SYN-10 update rules. Updates are PATCH by id, allowed only on tables whose UPDATE grant the
/// server actually gives the client, and money updates are restricted to the void / till close /
/// till approve shapes the append-only SQL allows. Every other shape fails before any HTTP call.
/// </summary>
public static class OutboxUpdates
{
    public static IReadOnlyList<string> MoneyTables { get; } = ["till_sessions", "till_entries", "bills", "bill_payments",
        "bill_items", "expenses", "payable_payments", "receivable_payments", "staff_advances"];

    private static readonly IReadOnlySet<string> BillVoidKeys = new HashSet<string>(StringComparer.Ordinal)
        { "id", "status", "void_reason", "voided_at", "voided_by" };
    private static readonly IReadOnlySet<string> TillSessionKeys = new HashSet<string>(StringComparer.Ordinal)
        { "id", "closed_at", "closed_by", "closing_cash_counted", "closing_denominations", "approved_by", "approved_at", "note" };

    /// <summary>Exactly the replicated tables whose UPDATE is not revoked and that are not server-controlled (app_state).</summary>
    public static bool IsUpdatable(string table) =>
        table == OutboxTables.Suppliers ||
        OutboxTables.Replicated.Contains(table) && !OutboxTables.InsertOnly.Contains(table) && table != "app_state";

    /// <summary>
    /// Strips the primary key (the PATCH URL carries it), server-set columns and every key the
    /// table's update rules do not allow. Throws <see cref="InvalidOperationException"/> (SYN-10
    /// guard) for non-updatable tables, for a bills update that is not a void-with-reason, and for
    /// any update that would send no client-set column at all.
    /// </summary>
    public static string Sanitize(string table, string payload)
    {
        if (!IsUpdatable(table))
            throw new InvalidOperationException($"SYN-10: {table} is not client-updatable; the update cannot be pushed.");
        if (JsonNode.Parse(payload) is not JsonObject row)
            throw new InvalidOperationException("Update payload must be a JSON object.");
        IReadOnlySet<string>? allowed = table switch { "bills" => BillVoidKeys, "till_sessions" => TillSessionKeys, _ => null };
        foreach (var name in row.Select(property => property.Key).ToArray())
        {
            if (name.Equals("id", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("synced_at", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("updated_at", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("commission_", StringComparison.OrdinalIgnoreCase) ||
                (name.Equals("unit_cost", StringComparison.OrdinalIgnoreCase) && table != "purchase_items") ||
                (allowed is not null && !allowed.Contains(name)))
                row.Remove(name);
        }
        if (row.Count == 0)
            throw new InvalidOperationException($"SYN-10: the {table} update carries no client-set column; it cannot be pushed.");
        if (table == "bills")
        {
            var status = (string?)row["status"];
            var reason = (string?)row["void_reason"];
            if (status != "void" || string.IsNullOrWhiteSpace(reason))
                throw new InvalidOperationException("SYN-10: a bills update must be a void with a reason; money rows are never edited.");
        }
        return row.ToJsonString();
    }

    /// <summary>D4 idempotency: the server bill is already void with the same (trimmed) reason.</summary>
    public static bool IsIdempotentVoid(string serverRowJson, string payloadJson)
    {
        try
        {
            var server = JsonNode.Parse(serverRowJson) as JsonObject;
            var payload = JsonNode.Parse(payloadJson) as JsonObject;
            return server is not null && payload is not null &&
                   (string?)server["status"] == "void" &&
                   string.Equals(((string?)server["void_reason"])?.Trim(), ((string?)payload["void_reason"])?.Trim(), StringComparison.Ordinal);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }
}
