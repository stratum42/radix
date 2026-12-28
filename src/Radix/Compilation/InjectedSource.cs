namespace Radix.Compilation;

/// <summary>Filled LaTeX after language setup has been inserted.</summary>
/// <param name="Source">The generated UTF-8 source.</param>
/// <param name="LineMap">The template location of each generated line.</param>
internal sealed record InjectedSource(byte[] Source, SourceLocation[] LineMap);
