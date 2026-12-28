namespace Radix;

/// <summary>Thrown when a Radix operation fails with a typed error.</summary>
public sealed class RadixFailureException : Exception
{
    /// <summary>Creates an exception for the supplied error.</summary>
    /// <param name="error">The typed failure.</param>
    public RadixFailureException(RadixError error)
        : base(error.Message)
    {
        Error = error;
    }

    /// <summary>Creates an exception for the supplied error code and message.</summary>
    /// <param name="code">The error category.</param>
    /// <param name="message">A description of the failure.</param>
    /// <param name="field">The related field name, when applicable.</param>
    /// <param name="location">The related template location, when applicable.</param>
    public RadixFailureException(RadixErrorCode code, string message, string? field = null, SourceLocation? location = null)
        : this(new RadixError(code, message, field, location))
    {
    }

    /// <summary>Gets the typed failure.</summary>
    public RadixError Error { get; }
}
