using System.Text.Json;

namespace Radix.Jobs;

/// <summary>Serializes field values for durable storage.</summary>
internal static class ValueCodec
{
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

    private static readonly Action<Utf8JsonWriter, RadixValue>[] Writers =
    [
        static (writer, _) => writer.WriteNullValue(),
        static (writer, value) => writer.WriteStringValue(value.GetText()),
        static (writer, value) => writer.WriteNumberValue(value.GetNumber()),
        static (writer, value) =>
        {
            writer.WriteStartObject();
            writer.WriteString("$date", value.GetDate().ToString("yyyy-MM-dd"));
            writer.WriteEndObject();
        },
        static (writer, value) => writer.WriteBooleanValue(value.GetBoolean()),
        static (writer, value) =>
        {
            writer.WriteStartArray();
            foreach (var item in value.GetList())
            {
                Write(writer, item);
            }

            writer.WriteEndArray();
        },
        static (writer, value) =>
        {
            writer.WriteStartObject();
            foreach (var field in value.GetRecord().OrderBy(field => field.Key, StringComparer.Ordinal))
            {
                writer.WritePropertyName(field.Key);
                Write(writer, field.Value);
            }

            writer.WriteEndObject();
        }
    ];

    private static void Write(Utf8JsonWriter writer, RadixValue value)
    {
        var kind = (int)value.Kind;
        if ((uint)kind >= (uint)Writers.Length)
        {
            throw new RadixFailureException(RadixErrorCode.InvalidValue, "A field value has an unknown kind.");
        }

        Writers[kind](writer, value);
    }
}
