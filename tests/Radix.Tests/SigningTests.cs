using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using Radix.Signing;

namespace Radix.Tests;

public sealed class SigningTests
{
    [Fact]
    public void Pkcs12LoaderKeepsCertificateChain()
    {
        using var authorityKey = RSA.Create(2048);
        var authorityRequest = new CertificateRequest("CN=Radix Test CA", authorityKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        authorityRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var authority = authorityRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));

        using var leafKey = RSA.Create(2048);
        var leafRequest = new CertificateRequest("CN=Radix Test Leaf", leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var serial = new byte[8];
        RandomNumberGenerator.Fill(serial);
        using var issued = leafRequest.Create(authority, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30), serial);
        using var leaf = issued.CopyWithPrivateKey(leafKey);

        var payload = new X509Certificate2Collection { leaf, authority }.Export(X509ContentType.Pkcs12, "secret");
        Assert.NotNull(payload);
        var signer = DocumentSigner.LoadSigner(new SigningOptions { Pkcs12 = payload, Pkcs12Password = "secret" });
        Assert.True(signer.Certificate.HasPrivateKey);
        Assert.Contains(signer.CertificateChain, certificate => certificate.Thumbprint == authority.Thumbprint);
    }

    [Fact]
    public void DetachedSignatureHonorsTrustSettings()
    {
        using var certificate = TestSupport.CreateCertificate();
        using var other = TestSupport.CreateCertificate();
        var content = "%PDF-1.4 detached-content"u8.ToArray();
        var cms = new SignedCms(new ContentInfo(content), detached: true);
        cms.ComputeSignature(new CmsSigner(certificate)
        {
            DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1")
        });
        var detached = cms.Encode();

        var accepted = DocumentSigner.Verify(content, new VerificationOptions
        {
            CheckCertificateChain = true,
            UseSystemTrustStore = false,
            TrustedRoots = [certificate],
            DetachedSignature = detached
        });
        Assert.True(accepted.IsValid, accepted.Message);
        Assert.True(accepted.CertificateTrusted);

        var denied = DocumentSigner.Verify(content, new VerificationOptions
        {
            CheckCertificateChain = true,
            UseSystemTrustStore = false,
            TrustedRoots = [other],
            DetachedSignature = detached
        });
        Assert.False(denied.IsValid);
        Assert.False(denied.CertificateTrusted);

        var uncheckedSignature = DocumentSigner.Verify(content, new VerificationOptions
        {
            CheckCertificateChain = false,
            DetachedSignature = detached
        });
        Assert.True(uncheckedSignature.IsValid, uncheckedSignature.Message);
    }

    [Fact]
    public void BaselineTRequiresTimestampClient()
    {
        using var certificate = TestSupport.CreateCertificate();
        var error = Assert.Throws<RadixFailureException>(() => DocumentSigner.Sign(
            "%PDF-1.4\n"u8.ToArray(),
            new SigningOptions { Profile = PadesProfile.BaselineT, Certificate = certificate },
            new TestSigner(certificate)));
        Assert.Equal(RadixErrorCode.Signing, error.Error.Code);
    }
}
