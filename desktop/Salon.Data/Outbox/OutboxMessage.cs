using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace Salon.Data;

[Table("outbox")]
[PrimaryKey(nameof(Seq))]
[Index(nameof(Id), IsUnique = true)]
public sealed record OutboxMessage(
    [property: DatabaseGenerated(DatabaseGeneratedOption.Identity)] long Seq,
    Guid Id,
    string Table,
    string Op,
    Guid RecordId,
    string Payload,
    Guid ActorStaffId,
    Guid? DependsOn,
    string Status,
    int Attempts,
    DateTimeOffset? NextAttemptAt,
    string? ErrorClass,
    string? ErrorMessage,
    DateTimeOffset CreatedAt)
{
    public static OutboxMessage Create(
        string table,
        string op,
        Guid recordId,
        string payload,
        Guid actorStaffId,
        Guid? dependsOn = null,
        DateTimeOffset? createdAt = null)
    {
        if (string.IsNullOrWhiteSpace(table)) throw new ArgumentException("Outbox table is required.", nameof(table));
        if (table == "ledger_accounts")
        {
            if (op != "insert" || !IsExpenseCategory(payload, recordId))
                throw new ArgumentException("Only custom expense category inserts may enter the outbox.");
        }
        else if (!OutboxTables.Replicated.Contains(table) && table != OutboxTables.BillShares && table != OutboxTables.Suppliers)
            throw new ArgumentException($"Table is not in the D4 replicate list: {table}", nameof(table));
        if (op is not ("insert" or "update" or "rpc")) throw new ArgumentException("Outbox op must be insert, update or rpc.", nameof(op));
        if (op == "update" && OutboxTables.InsertOnly.Contains(table))
            throw new ArgumentException($"SYN-10: {table} is append-only and cannot be updated.", nameof(op));
        if (op == "rpc" && (table != StaffPinRpc.Table ||
            !StaffPinRpc.TryRead(payload, out var rpcTarget, out var pin) || pin is null || rpcTarget != recordId))
            throw new ArgumentException("RPC outbox rows must be a matching set_staff_pin envelope for staff_private.", nameof(op));
        if (recordId == Guid.Empty) throw new ArgumentException("Outbox record id is required.", nameof(recordId));
        if (string.IsNullOrWhiteSpace(payload)) throw new ArgumentException("Outbox payload is required.", nameof(payload));
        if (actorStaffId == Guid.Empty) throw new ArgumentException("Outbox actor staff id is required.", nameof(actorStaffId));

        return new OutboxMessage(
            0, UuidV7.NewGuid(), table, op, recordId, payload, actorStaffId, dependsOn,
            "pending", 0, null, null, null, createdAt ?? DateTimeOffset.UtcNow);
    }

    private static bool IsExpenseCategory(string payload, Guid id)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(payload);
            var row = document.RootElement;
            var code = row.GetProperty("code").GetString();
            return row.EnumerateObject().Count() == 6 && row.GetProperty("id").GetGuid() == id
                && row.GetProperty("type").GetString() == "expense" && !row.GetProperty("is_system").GetBoolean()
                && code is { Length: 4 } && code[0] == '5' && code.All(char.IsAsciiDigit)
                && !string.IsNullOrWhiteSpace(row.GetProperty("name").GetString())
                && row.GetProperty("created_at").TryGetDateTimeOffset(out _);
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentNullException)
        { return false; }
    }

    /// <summary>Never render the payload or server error text: both may contain business or personal data.</summary>
    public override string ToString() =>
        $"OutboxMessage {{ Seq = {Seq}, Table = {Table}, Op = {Op}, RecordId = {RecordId}, Status = {Status}, Attempts = {Attempts} }}";
}
