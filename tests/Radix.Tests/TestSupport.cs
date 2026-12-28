using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Radix.Tests;

internal static class TestSupport
{
    internal static string NewDirectory(string prefix) =>
        Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));

    internal static void Delete(string directory)
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    internal static RadixTemplate Template() => RadixTemplate.FromText("""
        \documentclass{article}
        \usepackage{fontspec}
        \setmainfont{DejaVu Serif}
        \begin{document}
        \radix{title}
        \end{document}
        """);

    internal static X509Certificate2 CreateCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=Radix Test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    }
}

internal sealed class TestSigner(X509Certificate2 certificate) : IRadixSigner
{
    public X509Certificate2 Certificate { get; } = certificate;

    public IReadOnlyList<X509Certificate2> CertificateChain { get; } = [];

    public byte[] SignHash(byte[] hash, HashAlgorithmName hashAlgorithm)
    {
        using var key = Certificate.GetRSAPrivateKey()!;
        return key.SignHash(hash, hashAlgorithm, RSASignaturePadding.Pkcs1);
    }
}
