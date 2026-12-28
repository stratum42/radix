using System.Security.Cryptography.X509Certificates;

namespace Radix;

/// <summary>Configures signature verification.</summary>
public sealed class VerificationOptions
{
    /// <summary>Whether to validate the certificate chain.</summary>
    public bool CheckCertificateChain { get; init; } = true;

    /// <summary>Whether to use the operating system trust store when no custom roots are supplied.</summary>
    public bool UseSystemTrustStore { get; init; } = true;

    /// <summary>Custom trust anchors.</summary>
    public IReadOnlyList<X509Certificate2>? TrustedRoots { get; init; }

    /// <summary>Detached signature bytes, when verifying a detached signature.</summary>
    public ReadOnlyMemory<byte>? DetachedSignature { get; init; }
}
