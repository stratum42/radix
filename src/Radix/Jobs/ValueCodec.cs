using System.Text.Json;

namespace Radix.Jobs;

/// <summary>Serializes field values for durable storage.</summary>
internal static class ValueCodec
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false };

    internal static byte[] Encode(IReadOnlyDictionary<string, RadixValue> values)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var pair in values.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                writer.WritePropertyName(pair.Key);
                Write(writer, pair.Value);
            }

            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    internal static Dictionary<string, RadixValue> Decode(ReadOnlySpan<byte> data)
    {
        return new Dictionary<string, RadixValue>(
            ValueAdapters.FromJson(
                data,
                new RadixConfiguration
                {
                    Limits = new RadixLimits { MaxValuesBytes = Math.Max(data.Length, 1), MaxFields = int.MaxValue }
                }),
            StringComparer.Ordinal);
    }

    private static void Write(Utf8JsonWriter writer, RadixValue value)
    {
        switch (value.Kind)
        {
            case RadixValueKind.Null:
                writer.WriteNullValue();
                break;
            case RadixValueKind.Text:
                writer.WriteStringValue(value.GetText());
                break;
            case RadixValueKind.Number:
                writer.WriteNumberValue(value.GetNumber());
                break;
            case RadixValueKind.Date:
                writer.WriteStartObject();
                writer.WriteString("$date", value.GetDate().ToString("yyyy-MM-dd"));
                writer.WriteEndObject();
                break;
            case RadixValueKind.Boolean:
                writer.WriteBooleanValue(value.GetBoolean());
                break;
            case RadixValueKind.List:
                writer.WriteStartArray();
                foreach (var item in value.GetList())
                {
                    Write(writer, item);
                }

                writer.WriteEndArray();
                break;
            case RadixValueKind.Record:
                writer.WriteStartObject();
                foreach (var field in value.GetRecord().OrderBy(field => field.Key, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(field.Key);
                    Write(writer, field.Value);
                }

                writer.WriteEndObject();
                break;
            default:
                throw new RadixFailureException(RadixErrorCode.InvalidValue, "A field value has an unknown kind.");
        }
    }
}
