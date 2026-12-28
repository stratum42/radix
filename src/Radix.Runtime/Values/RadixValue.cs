using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace Radix;

/// <summary>An immutable field value supplied to a template.</summary>
public sealed class RadixValue
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private readonly byte[]? _text;
    private readonly decimal _number;
    private readonly DateOnly _date;
    private readonly bool _boolean;
    private readonly ImmutableArray<RadixValue> _items;
    private readonly ImmutableDictionary<string, RadixValue> _fields;

    private RadixValue(RadixValueKind kind)
    {
        Kind = kind;
        _items = ImmutableArray<RadixValue>.Empty;
        _fields = ImmutableDictionary<string, RadixValue>.Empty.WithComparers(StringComparer.Ordinal);
    }

    private RadixValue(byte[] text)
        : this(RadixValueKind.Text)
    {
        _text = text;
    }

    private RadixValue(decimal number)
        : this(RadixValueKind.Number)
    {
        _number = number;
    }

    private RadixValue(DateOnly date)
        : this(RadixValueKind.Date)
    {
        _date = date;
    }

    private RadixValue(bool boolean)
        : this(RadixValueKind.Boolean)
    {
        _boolean = boolean;
    }

    private RadixValue(ImmutableArray<RadixValue> items)
        : this(RadixValueKind.List)
    {
        _items = items;
    }

    private RadixValue(ImmutableDictionary<string, RadixValue> fields)
        : this(RadixValueKind.Record)
    {
        _fields = fields;
    }

    /// <summary>Gets the absent value.</summary>
    public static RadixValue Null { get; } = new(RadixValueKind.Null);

    /// <summary>Gets the value kind.</summary>
    public RadixValueKind Kind { get; }

    /// <summary>Creates a text value from a string.</summary>
    /// <exception cref="ArgumentException">The string contains an unpaired surrogate.</exception>
    public static RadixValue FromText(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        try
        {
            return new RadixValue(StrictUtf8.GetBytes(value));
        }
        catch (EncoderFallbackException exception)
        {
            throw new ArgumentException("The text contains an unpaired surrogate.", nameof(value), exception);
        }
    }

    /// <summary>Creates a text value from UTF-8 bytes.</summary>
    /// <exception cref="ArgumentException">The bytes are not valid UTF-8.</exception>
    public static RadixValue FromUtf8(ReadOnlySpan<byte> value)
    {
        if (Runtime.Text.Utf8Scanner.IndexOfInvalidUtf8(value) >= 0)
        {
            throw new ArgumentException("The bytes are not valid UTF-8.", nameof(value));
        }

        return new RadixValue(value.ToArray());
    }

    /// <summary>Creates a numeric value.</summary>
    public static RadixValue FromNumber(decimal value) => new(value);

    /// <summary>Creates a date value.</summary>
    public static RadixValue FromDate(DateOnly value) => new(value);

    /// <summary>Creates a Boolean value.</summary>
    public static RadixValue FromBoolean(bool value) => new(value);

    /// <summary>Creates a list value.</summary>
    public static RadixValue FromList(IEnumerable<RadixValue> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return new RadixValue(values.ToImmutableArray());
    }

    /// <summary>Creates a record value.</summary>
    public static RadixValue FromRecord(IEnumerable<KeyValuePair<string, RadixValue>> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        var builder = ImmutableDictionary.CreateBuilder<string, RadixValue>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            if (string.IsNullOrWhiteSpace(field.Key) || field.Value is null)
            {
                throw new ArgumentException("Record fields require a name and a value.", nameof(fields));
            }

            if (!builder.TryAdd(field.Key, field.Value))
            {
                throw new ArgumentException($"The record contains the duplicate field '{field.Key}'.", nameof(fields));
            }
        }

        return new RadixValue(builder.ToImmutable());
    }

    /// <summary>Gets the text as a string.</summary>
    public string GetText() => Kind == RadixValueKind.Text
        ? StrictUtf8.GetString(_text!)
        : throw new InvalidOperationException("The value is not text.");

    /// <summary>Gets the UTF-8 bytes of a text value.</summary>
    public ReadOnlyMemory<byte> GetUtf8() => Kind == RadixValueKind.Text
        ? _text
        : throw new InvalidOperationException("The value is not text.");

    /// <summary>Gets the numeric value.</summary>
    public decimal GetNumber() => Kind == RadixValueKind.Number
        ? _number
        : throw new InvalidOperationException("The value is not a number.");

    /// <summary>Gets the date value.</summary>
    public DateOnly GetDate() => Kind == RadixValueKind.Date
        ? _date
        : throw new InvalidOperationException("The value is not a date.");

    /// <summary>Gets the Boolean value.</summary>
    public bool GetBoolean() => Kind == RadixValueKind.Boolean
        ? _boolean
        : throw new InvalidOperationException("The value is not Boolean.");

    /// <summary>Gets the list items.</summary>
    public ImmutableArray<RadixValue> GetList() => Kind == RadixValueKind.List
        ? _items
        : throw new InvalidOperationException("The value is not a list.");

    /// <summary>Gets the record fields.</summary>
    public ImmutableDictionary<string, RadixValue> GetRecord() => Kind == RadixValueKind.Record
        ? _fields
        : throw new InvalidOperationException("The value is not a record.");

    private static readonly Func<RadixValue, string>[] Formatters =
    [
        static _ => string.Empty,
        static value => value.GetText(),
        static value => value._number.ToString(CultureInfo.InvariantCulture),
        static value => value._date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        static value => value._boolean ? "true" : "false",
        static value => $"[{string.Join(", ", value._items.Select(item => item.ToString()))}]",
        static value => $"{{{string.Join(", ", value._fields.Select(field => $"{field.Key}: {field.Value}"))}}}"
    ];

    /// <summary>Returns a stable textual representation of the value.</summary>
    public override string ToString()
    {
        var kind = (int)Kind;
        if ((uint)kind >= (uint)Formatters.Length)
        {
            throw new InvalidOperationException("The value kind is unknown.");
        }

        return Formatters[kind](this);
    }
}
