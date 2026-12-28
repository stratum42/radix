namespace Radix;

/// <summary>Internal exception used to unwind an operation after a typed failure.</summary>
internal sealed class RadixFailureException : Exception
{
    internal RadixFailureException(RadixError error)
        : base(error.Message)
    {
        Error = error;
    }

    internal RadixFailureException(RadixErrorCode code, string message, string? field = null, SourceLocation? location = null)
        : this(new RadixError(code, message, field, location))
    {
    }

    internal RadixError Error { get; }
}
