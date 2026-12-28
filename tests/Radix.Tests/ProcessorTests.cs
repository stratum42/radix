using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
namespace Radix.Tests;

public sealed class ProcessorTests
{
    [Fact]
    public async Task ProduceSignAndVerifyDocument()
    {
        var directory = Path.Combine(Path.GetTempPath(), "radix-proc-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var processor = await RadixProcessor.OpenAsync(new RadixOptions { DataDirectory = directory });
            var template = RadixTemplate.FromText("""
                \documentclass{article}
                \usepackage{fontspec}
                \setmainfont{DejaVu Serif}
                \begin{document}
                \radix{title}
                \end{document}
                """);
            using var certificate = CreateCertificate();
            var result = await processor.ProduceAsync(new DocumentRequest
            {
                Template = template,
                Values = new Dictionary<string, RadixValue> { ["title"] = RadixValue.FromText("Signed report") },
                Signing = new SigningOptions { Certificate = certificate }
            });
            Assert.True(result.IsSuccess, result.Error?.Message);
            var verified = processor.Verify(result.Value.Pdf, new VerificationOptions { CheckCertificateChain = false });
            Assert.True(verified.IsSuccess);
            Assert.True(verified.Value.IsValid);

            var tampered = result.Value.Pdf.ToArray();
            tampered[^20] ^= 0xFF;
            var tamperedResult = processor.Verify(tampered, new VerificationOptions { CheckCertificateChain = false });
            Assert.True(tamperedResult.IsSuccess);
            Assert.False(tamperedResult.Value.IsValid);

            var acknowledged = await processor.AcknowledgeAsync(result.Value.JobId);
            Assert.True(acknowledged.IsSuccess);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task JsonAdapterRejectsInvalidJson()
    {
        var error = Assert.Throws<RadixFailureException>(() => ValueAdapters.FromJson("{"u8, new RadixLimits()));
        Assert.Equal(RadixErrorCode.InvalidValue, error.Error.Code);
        await Task.CompletedTask;
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=Radix Test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    }
}
