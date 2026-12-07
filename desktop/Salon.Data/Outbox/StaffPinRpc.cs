using System.Text.Json;
using System.Text.Json.Nodes;
namespace Salon.Data;
/// <summary>STF-05 queued set_staff_pin envelope. The raw PIN exists only while the row is retryable.</summary>
public static class StaffPinRpc
{
    public const string Table = "staff_private";
    public const string Function = "set_staff_pin";
    private const string EmptyScrub = "{\"rpc\":\"set_staff_pin\",\"params\":{}}";
    public static string Envelope(Guid staffId, string pin) =>
        JsonSerializer.Serialize(new { rpc = Function, @params = new { p_staff = staffId.ToString("D"), p_pin = pin } });
    public static string Scrubbed(Guid staffId) =>
        JsonSerializer.Serialize(new { rpc = Function, @params = new { p_staff = staffId.ToString("D") } });
    /// <summary>Reads a pending envelope. A scrubbed envelope has no p_pin and is still readable.</summary>
    public static bool TryRead(string? payload, out Guid staffId, out string? pin)
    {
        staffId = Guid.Empty;
        pin = null;
        try
        {
            if (JsonNode.Parse(payload ?? "") is not JsonObject envelope) return false;
            if (envelope["rpc"]?.GetValue<string>() != Function) return false;
            if (envelope["params"] is not JsonObject parameters) return false;
            if (!Guid.TryParse(parameters["p_staff"]?.GetValue<string>(), out staffId)) return false;
            pin = parameters["p_pin"]?.GetValue<string>();
            return pin is null || (pin.Length is >= 4 and <= 8 && pin.All(char.IsAsciiDigit));
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException)
        {
            staffId = Guid.Empty;
            pin = null;
            return false;
        }
    }
    public static string Params(string payload) =>
        JsonNode.Parse(payload) is JsonObject envelope && envelope["params"] is JsonObject parameters
            ? parameters.ToJsonString()
            : throw new InvalidOperationException("The set_staff_pin envelope is invalid.");
    public static string Scrub(string payload) =>
        TryRead(payload, out var staffId, out _) && staffId != Guid.Empty ? Scrubbed(staffId) : EmptyScrub;
}
