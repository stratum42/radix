using System.Data;
using System.Globalization;
using System.Text.Json;

namespace Radix;

/// <summary>Converts external data sources into Radix field values.</summary>
public static class ValueAdapters
{
    /// <summary>Reads a JSON object of field values.</summary>
    public static IReadOnlyDictionary<string, RadixValue> FromJson(ReadOnlySpan<byte> utf8Json, RadixConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var limits = configuration.Limits;
        if (utf8Json.Length > limits.MaxValuesBytes)
        {
            throw new RadixFailureException(RadixErrorCode.ResourceLimit, "The field values exceed the maximum size.");
        }

        try
        {
            using var document = JsonDocument.Parse(utf8Json.ToArray(), new JsonDocumentOptions { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new RadixFailureException(RadixErrorCode.InvalidValue, "Field values must be a JSON object.");
            }

            var values = new Dictionary<string, RadixValue>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!values.TryAdd(property.Name, Convert(property.Value)))
                {
                    throw new RadixFailureException(RadixErrorCode.InvalidValue, $"The field '{property.Name}' is duplicated.", property.Name);
                }
            }

            if (values.Count > limits.MaxFields)
            {
                throw new RadixFailureException(RadixErrorCode.ResourceLimit, "The request contains too many fields.");
            }

            return values;
        }
        catch (JsonException exception)
        {
            throw new RadixFailureException(RadixErrorCode.InvalidValue, "The field values are not valid JSON: " + exception.Message);
        }
    }

    /// <summary>Reads field values from a data record.</summary>
    public static IReadOnlyDictionary<string, RadixValue> FromDataRecord(IDataRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var values = new Dictionary<string, RadixValue>(StringComparer.Ordinal);
        for (var index = 0; index < record.FieldCount; index++)
        {
            var name = record.GetName(index);
            values[name] = record.IsDBNull(index) ? RadixValue.Null : FromClr(record.GetValue(index));
        }

        return values;
    }

    private static RadixValue Convert(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null => RadixValue.Null,
        JsonValueKind.String => RadixValue.FromText(element.GetString() ?? string.Empty),
        JsonValueKind.Number => RadixValue.FromNumber(element.GetDecimal()),
        JsonValueKind.True => RadixValue.FromBoolean(true),
        JsonValueKind.False => RadixValue.FromBoolean(false),
        JsonValueKind.Array => RadixValue.FromList(element.EnumerateArray().Select(Convert)),
        JsonValueKind.Object => ConvertObject(element),
        _ => throw new RadixFailureException(RadixErrorCode.InvalidValue, "A JSON value has an unsupported kind.")
    };

    private static RadixValue ConvertObject(JsonElement element)
    {
        if (element.TryGetProperty("$date", out var date) && date.ValueKind == JsonValueKind.String &&
            DateOnly.TryParseExact(date.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return RadixValue.FromDate(parsed);
        }

        return RadixValue.FromRecord(element.EnumerateObject().Select(property => KeyValuePair.Create(property.Name, Convert(property.Value))));
    }

    private static RadixValue FromClr(object value) => value switch
    {
        string text => RadixValue.FromText(text),
        byte[] bytes => RadixValue.FromUtf8(bytes),
        bool boolean => RadixValue.FromBoolean(boolean),
        byte or sbyte or short or ushort or int or uint or long or ulong or float or double or decimal =>
            RadixValue.FromNumber(System.Convert.ToDecimal(value, CultureInfo.InvariantCulture)),
        DateOnly date => RadixValue.FromDate(date),
        DateTime dateTime => RadixValue.FromDate(DateOnly.FromDateTime(dateTime)),
        DateTimeOffset dateTime => RadixValue.FromDate(DateOnly.FromDateTime(dateTime.DateTime)),
        _ => RadixValue.FromText(System.Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty)
    };
}
