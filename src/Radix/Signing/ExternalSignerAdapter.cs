using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MiPdf.Signatures;

namespace Radix.Signing;

/// <summary>Adapts a Radix signing callback to miPDFlib.</summary>
internal sealed class ExternalSignerAdapter : IExternalSigner
{
    private readonly IRadixSigner _signer;

    internal ExternalSignerAdapter(IRadixSigner signer)
    {
        _signer = signer;
    }

    public X509Certificate2 Certificate => _signer.Certificate;

    public IReadOnlyList<X509Certificate2> CertificateChain => _signer.CertificateChain;

    public byte[] SignHash(byte[] hash, HashAlgorithmName hashAlgorithm) => _signer.SignHash(hash, hashAlgorithm);
}
