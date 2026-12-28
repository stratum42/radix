using System.Diagnostics.CodeAnalysis;

namespace Radix;

/// <summary>Represents either a successful value or a typed failure.</summary>
/// <typeparam name="T">The successful result type.</typeparam>
public readonly struct RadixResult<T>
{
    private readonly T? _value;

    private RadixResult(T value)
    {
        _value = value;
        Error = null;
    }

    private RadixResult(RadixError error)
    {
        _value = default;
        Error = error;
    }

    /// <summary>Gets whether the operation succeeded.</summary>
    [MemberNotNullWhen(true, nameof(Value))]
    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsSuccess => Error is null;

    /// <summary>Gets the successful value.</summary>
    /// <exception cref="InvalidOperationException">The result is a failure.</exception>
    public T Value => IsSuccess ? _value! : throw new InvalidOperationException("The result is a failure.");

    /// <summary>Gets the failure, or <see langword="null"/> when the operation succeeded.</summary>
    public RadixError? Error { get; }

    /// <summary>Creates a successful result.</summary>
    public static RadixResult<T> Success(T value) => new(value);

    /// <summary>Creates a failed result.</summary>
    public static RadixResult<T> Failure(RadixError error) => new(error);

    /// <summary>Creates a failed result from an error code and message.</summary>
    public static RadixResult<T> Failure(RadixErrorCode code, string message) => new(new RadixError(code, message));
}
