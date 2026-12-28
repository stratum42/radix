namespace Radix;

/// <summary>Result of verifying a signed PDF.</summary>
/// <param name="IsValid">Whether the signature is cryptographically valid and covers the document.</param>
/// <param name="CoversWholeDocument">Whether the signature covers the complete file.</param>
/// <param name="CertificateTrusted">Whether the certificate chain was trusted, when checked.</param>
/// <param name="SignerName">The signer name, when available.</param>
/// <param name="Message">A description of the verification outcome.</param>
public sealed record VerificationResult(
    bool IsValid,
    bool CoversWholeDocument,
    bool? CertificateTrusted,
    string? SignerName,
    string Message);
