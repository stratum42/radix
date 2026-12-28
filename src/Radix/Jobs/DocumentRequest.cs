namespace Radix;

/// <summary>A request to fill, compile, and sign one document.</summary>
public sealed class DocumentRequest
{
    /// <summary>The template to fill.</summary>
    public required RadixTemplate Template { get; init; }

    /// <summary>The field values.</summary>
    public required IReadOnlyDictionary<string, RadixValue> Values { get; init; }

    /// <summary>Optional compilation overrides.</summary>
    public CompilationOptions? Compilation { get; init; }

    /// <summary>Signing configuration.</summary>
    public required SigningOptions Signing { get; init; }
}
