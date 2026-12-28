namespace Radix;

/// <summary>A type hint declared for a template field.</summary>
public enum FieldType
{
    /// <summary>Arbitrary text.</summary>
    Text,

    /// <summary>A decimal number.</summary>
    Number,

    /// <summary>A calendar date.</summary>
    Date,

    /// <summary>A Boolean value.</summary>
    Boolean,

    /// <summary>An ordered collection.</summary>
    List,

    /// <summary>A collection of named values.</summary>
    Record
}
