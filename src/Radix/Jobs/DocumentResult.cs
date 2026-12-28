namespace Radix;

/// <summary>A completed signed document.</summary>
/// <param name="JobId">The job that produced the document.</param>
/// <param name="Pdf">The signed PDF bytes.</param>
/// <param name="DetachedSignature">The detached signature, when requested.</param>
public sealed record DocumentResult(string JobId, byte[] Pdf, byte[]? DetachedSignature);
