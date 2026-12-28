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

    private static readonly Func<JsonElement, RadixValue>?[] JsonConverters = CreateJsonConverters();

    private static Func<JsonElement, RadixValue>?[] CreateJsonConverters()
    {
        var converters = new Func<JsonElement, RadixValue>?[(int)JsonValueKind.Null + 1];
        converters[(int)JsonValueKind.Null] = static _ => RadixValue.Null;
        converters[(int)JsonValueKind.String] = static element => RadixValue.FromText(element.GetString() ?? string.Empty);
        converters[(int)JsonValueKind.Number] = static element => RadixValue.FromNumber(element.GetDecimal());
        converters[(int)JsonValueKind.True] = static _ => RadixValue.FromBoolean(true);
        converters[(int)JsonValueKind.False] = static _ => RadixValue.FromBoolean(false);
        converters[(int)JsonValueKind.Array] = static element => RadixValue.FromList(element.EnumerateArray().Select(Convert));
        converters[(int)JsonValueKind.Object] = ConvertObject;
        return converters;
    }

    private static RadixValue Convert(JsonElement element)
    {
        var kind = (int)element.ValueKind;
        if ((uint)kind >= (uint)JsonConverters.Length || JsonConverters[kind] is not { } converter)
        {
            throw new RadixFailureException(RadixErrorCode.InvalidValue, "A JSON value has an unsupported kind.");
        }

        return converter(element);
    }

    private static RadixValue ConvertObject(JsonElement element)
    {
        if (element.TryGetProperty("$date", out var date) && date.ValueKind == JsonValueKind.String &&
            DateOnly.TryParseExact(date.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            return RadixValue.FromDate(parsed);
        }

        return RadixValue.FromRecord(element.EnumerateObject().Select(property => KeyValuePair.Create(property.Name, Convert(property.Value))));
    }

    private static readonly Dictionary<Type, Func<object, RadixValue>> ClrConverters = new()
    {
        [typeof(string)] = static value => RadixValue.FromText((string)value),
        [typeof(byte[])] = static value => RadixValue.FromUtf8((byte[])value),
        [typeof(bool)] = static value => RadixValue.FromBoolean((bool)value),
        [typeof(byte)] = ConvertNumber,
        [typeof(sbyte)] = ConvertNumber,
        [typeof(short)] = ConvertNumber,
        [typeof(ushort)] = ConvertNumber,
        [typeof(int)] = ConvertNumber,
        [typeof(uint)] = ConvertNumber,
        [typeof(long)] = ConvertNumber,
        [typeof(ulong)] = ConvertNumber,
        [typeof(float)] = ConvertNumber,
        [typeof(double)] = ConvertNumber,
        [typeof(decimal)] = ConvertNumber,
        [typeof(DateOnly)] = static value => RadixValue.FromDate((DateOnly)value),
        [typeof(DateTime)] = static value => RadixValue.FromDate(DateOnly.FromDateTime((DateTime)value)),
        [typeof(DateTimeOffset)] = static value => RadixValue.FromDate(DateOnly.FromDateTime(((DateTimeOffset)value).DateTime))
    };

    private static RadixValue ConvertNumber(object value) =>
        RadixValue.FromNumber(System.Convert.ToDecimal(value, CultureInfo.InvariantCulture));

    private static RadixValue FromClr(object value) =>
        ClrConverters.TryGetValue(value.GetType(), out var converter)
            ? converter(value)
            : RadixValue.FromText(System.Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty);
}
