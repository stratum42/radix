namespace Radix.Compilation;

/// <summary>The PDF and reusable auxiliary files produced by one compilation.</summary>
/// <param name="Pdf">The compiled PDF bytes.</param>
/// <param name="Auxiliary">Reusable auxiliary files keyed by file name.</param>
internal sealed record CompilationOutput(byte[] Pdf, IReadOnlyDictionary<string, byte[]> Auxiliary);
