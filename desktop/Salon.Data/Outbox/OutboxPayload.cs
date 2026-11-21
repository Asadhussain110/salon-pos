using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Salon.Data;

/// <summary>D1/D4 outbox payload: snake_case column names and money as invariant strings.</summary>
public static class OutboxPayload
{
    /// <summary>Always server-set on every replicated table (default now(), driven by sync).</summary>
    private static readonly HashSet<string> ServerSetColumns = new(StringComparer.Ordinal)
    {
        "SyncedAt",
    };

    /// <summary>
    /// Server-set ONLY on bill_items (bill_items_before_insert fills unit_cost from product_costs
    /// and commission_* from the rules; /sql/02 lines 651-654 + 1251-1256). purchase_items.unit_cost
    /// is CLIENT-supplied, NOT NULL with no default - stripping it would dead-letter every offline
    /// purchase (F32). Do not widen this set without a matching sql/02 trigger.
    /// </summary>
    private static readonly HashSet<string> BillItemServerSetColumns = new(StringComparer.Ordinal)
    {
        "UnitCost", "CommissionRatePct", "CommissionAmount",
    };

    private static readonly JsonSerializerOptions Options = CreateOptions();

    public static string Serialize<T>(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return JsonSerializer.Serialize(value, Options);
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            DictionaryKeyPolicy = JsonNamingPolicy.SnakeCaseLower,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        };
        options.Converters.Add(new DecimalStringConverter());
        options.TypeInfoResolver = new DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                static typeInfo =>
                {
                    if (typeInfo.Kind != JsonTypeInfoKind.Object) return;
                    var isBillItem = typeInfo.Type == typeof(BillItem);
                    for (var index = typeInfo.Properties.Count - 1; index >= 0; index--)
                    {
                        if (typeInfo.Properties[index].AttributeProvider is not MemberInfo member) continue;
                        if (ServerSetColumns.Contains(member.Name) ||
                            (isBillItem && BillItemServerSetColumns.Contains(member.Name)))
                        {
                            typeInfo.Properties.RemoveAt(index);
                        }
                    }
                },
            },
        };
        return options;
    }
}

public sealed class DecimalStringConverter : JsonConverter<decimal>
{
    public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            var text = reader.GetString();
            if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)) return parsed;
            throw new JsonException($"Invalid decimal string: {text}");
        }

        if (reader.TokenType == JsonTokenType.Number) return reader.GetDecimal();
        throw new JsonException("Expected a decimal string or number.");
    }

    public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));
}
