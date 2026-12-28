namespace Radix;

/// <summary>A signed PDF and an optional detached signature.</summary>
/// <param name="Pdf">The signed PDF bytes.</param>
/// <param name="DetachedSignature">The detached CMS signature, when requested.</param>
public sealed record SignedDocument(byte[] Pdf, byte[]? DetachedSignature);
