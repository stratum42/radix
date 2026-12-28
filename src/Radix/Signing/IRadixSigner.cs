using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Radix;

/// <summary>Signs a document digest without exposing the private key to Radix.</summary>
public interface IRadixSigner
{
    /// <summary>Gets the signer certificate.</summary>
    X509Certificate2 Certificate { get; }

    /// <summary>Gets intermediate certificates to embed with the signature.</summary>
    IReadOnlyList<X509Certificate2> CertificateChain { get; }

    /// <summary>Signs a digest.</summary>
    /// <param name="hash">The digest to sign.</param>
    /// <param name="hashAlgorithm">The digest algorithm.</param>
    /// <returns>The signature bytes.</returns>
    byte[] SignHash(byte[] hash, HashAlgorithmName hashAlgorithm);
}
