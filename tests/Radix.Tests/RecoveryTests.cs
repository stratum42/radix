using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Radix.Tests;

public sealed class RecoveryTests
{
    [Fact]
    public async Task CompletedJobSurvivesRestart()
    {
        var directory = Path.Combine(Path.GetTempPath(), "radix-recover-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var certificate = CreateCertificate();
            string jobId;
            await using (var processor = await RadixProcessor.OpenAsync(new RadixOptions { DataDirectory = directory }))
            {
                processor.RegisterSigner("main", new TestSigner(certificate));
                var submitted = await processor.SubmitAsync(Request(certificate, "main"));
                Assert.True(submitted.IsSuccess, submitted.Error?.Message);
                jobId = submitted.Value;
                var completed = await processor.WaitAsync(jobId);
                Assert.True(completed.IsSuccess, completed.Error?.Message);
            }

            await using var recovered = await RadixProcessor.OpenAsync(new RadixOptions { DataDirectory = directory });
            var snapshot = recovered.GetJob(jobId);
            Assert.True(snapshot.IsSuccess);
            Assert.Equal(JobState.Completed, snapshot.Value.State);
            var result = await recovered.WaitAsync(jobId);
            Assert.True(result.IsSuccess, result.Error?.Message);
            var verified = recovered.Verify(result.Value.Pdf, new VerificationOptions { CheckCertificateChain = false });
            Assert.True(verified.Value.IsValid);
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
    public async Task ConcurrentJobsCompleteIndependently()
    {
        var directory = Path.Combine(Path.GetTempPath(), "radix-batch-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var processor = await RadixProcessor.OpenAsync(new RadixOptions { DataDirectory = directory });
            using var certificate = CreateCertificate();
            var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(index => processor.ProduceAsync(new DocumentRequest
            {
                Template = Template(),
                Values = new Dictionary<string, RadixValue> { ["title"] = RadixValue.FromText("Batch " + index) },
                Signing = new SigningOptions { Certificate = certificate }
            })));

            Assert.All(results, result => Assert.True(result.IsSuccess, result.Error?.Message));
            Assert.Equal(4, results.Select(result => result.Value.JobId).Distinct().Count());
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static DocumentRequest Request(X509Certificate2 certificate, string signerName) => new()
    {
        Template = Template(),
        Values = new Dictionary<string, RadixValue> { ["title"] = RadixValue.FromText("Recovered") },
        Signing = new SigningOptions { SignerName = signerName, Certificate = certificate }
    };

    private static RadixTemplate Template() => RadixTemplate.FromText("""
        \documentclass{article}
        \usepackage{fontspec}
        \setmainfont{DejaVu Serif}
        \begin{document}
        \radix{title}
        \end{document}
        """);

    private static X509Certificate2 CreateCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=Radix Test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
    }

    private sealed class TestSigner(X509Certificate2 certificate) : IRadixSigner
    {
        public X509Certificate2 Certificate { get; } = certificate;

        public IReadOnlyList<X509Certificate2> CertificateChain { get; } = [];

        public byte[] SignHash(byte[] hash, HashAlgorithmName hashAlgorithm)
        {
            using var key = Certificate.GetRSAPrivateKey()!;
            return key.SignHash(hash, hashAlgorithm, RSASignaturePadding.Pkcs1);
        }
    }
}
