namespace Radix;

/// <summary>Identifies the kind of a field value.</summary>
public enum RadixValueKind
{
    /// <summary>An absent value.</summary>
    Null,

    /// <summary>UTF-8 text.</summary>
    Text,

    /// <summary>A decimal number.</summary>
    Number,

    /// <summary>A calendar date.</summary>
    Date,

    /// <summary>A Boolean value.</summary>
    Boolean,

    /// <summary>An ordered collection of values.</summary>
    List,

    /// <summary>A collection of named values.</summary>
    Record
}
