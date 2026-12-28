using System.Security.Cryptography.X509Certificates;
using MiPdf.Signatures;

namespace Radix;

/// <summary>Configures PDF signing for one request.</summary>
public sealed class SigningOptions
{
    /// <summary>Named signer registered with the processor. When set, the inline certificate, PKCS#12 payload, and signer callback are ignored.</summary>
    public string? SignerName { get; init; }

    /// <summary>Certificate with a private key.</summary>
    public X509Certificate2? Certificate { get; init; }

    /// <summary>PKCS#12 file contents.</summary>
    public ReadOnlyMemory<byte>? Pkcs12 { get; init; }

    /// <summary>Password for <see cref="Pkcs12"/>.</summary>
    public string? Pkcs12Password { get; init; }

    /// <summary>Custom signing callback.</summary>
    public IRadixSigner? Signer { get; init; }

    /// <summary>Requested PAdES profile.</summary>
    public PadesProfile Profile { get; init; } = PadesProfile.BaselineB;

    /// <summary>Optional visible signature placement.</summary>
    public SignatureAppearance? Appearance { get; init; }

    /// <summary>Timestamp authority used for B-T, B-LT, and B-LTA profiles.</summary>
    public ITimestampClient? TimestampClient { get; init; }

    /// <summary>Named timestamp client registered with the processor.</summary>
    public string? TimestampClientName { get; init; }

    /// <summary>Revocation source used for B-LT and B-LTA profiles.</summary>
    public IRevocationSource? RevocationSource { get; init; }

    /// <summary>Named revocation source registered with the processor.</summary>
    public string? RevocationSourceName { get; init; }

    /// <summary>Whether to return a detached signature in addition to the signed PDF.</summary>
    public bool Detached { get; init; }

    /// <summary>Optional signature reason.</summary>
    public string? Reason { get; init; }

    /// <summary>Optional signature location.</summary>
    public string? Location { get; init; }
}
