using System.Collections.Immutable;

namespace Radix;

/// <summary>A location in a template or generated source file.</summary>
/// <param name="Line">The one-based line number.</param>
/// <param name="Column">The one-based column number.</param>
/// <param name="Offset">The zero-based UTF-8 byte offset.</param>
public readonly record struct SourceLocation(int Line, int Column, int Offset);

/// <summary>A diagnostic produced while parsing, compiling, or verifying a document.</summary>
/// <param name="Code">A stable diagnostic identifier.</param>
/// <param name="Message">The diagnostic text.</param>
/// <param name="Location">The location in the original template, when known.</param>
/// <param name="GeneratedLocation">The location in the generated source, when known.</param>
public sealed record RadixDiagnostic(
    string Code,
    string Message,
    SourceLocation? Location = null,
    SourceLocation? GeneratedLocation = null);

/// <summary>Describes why a Radix operation failed.</summary>
/// <param name="Code">The error category.</param>
/// <param name="Message">A description of the failure.</param>
/// <param name="Field">The related field name, when applicable.</param>
/// <param name="Location">The related template location, when applicable.</param>
/// <param name="Diagnostics">Additional diagnostics collected during the operation.</param>
/// <param name="IsTransient">Whether retrying the operation may succeed.</param>
public sealed record RadixError(
    RadixErrorCode Code,
    string Message,
    string? Field = null,
    SourceLocation? Location = null,
    ImmutableArray<RadixDiagnostic> Diagnostics = default,
    bool IsTransient = false)
{
    /// <summary>Gets the diagnostics, or an empty collection when none were supplied.</summary>
    public ImmutableArray<RadixDiagnostic> Diagnostics { get; init; } =
        Diagnostics.IsDefault ? ImmutableArray<RadixDiagnostic>.Empty : Diagnostics;
}
