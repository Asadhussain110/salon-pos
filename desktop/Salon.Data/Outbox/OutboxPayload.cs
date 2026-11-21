using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Salon.Data;

/// <summary>D1/D4 outbox payload: snake_case column names and money as invariant strings.</summary>
public static class OutboxPayload
{
    private static readonly HashSet<string> ServerSetColumns = new(StringComparer.Ordinal)
    {
        "SyncedAt", "UnitCost", "CommissionRatePct", "CommissionAmount",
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
                    for (var index = typeInfo.Properties.Count - 1; index >= 0; index--)
                    {
                        if (typeInfo.Properties[index].AttributeProvider is MemberInfo member &&
                            ServerSetColumns.Contains(member.Name))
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
