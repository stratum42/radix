using System.Security.Cryptography.X509Certificates;

namespace Radix.Tests;

public sealed class RecoveryTests
{
    [Fact]
    public async Task CompletedJobSurvivesRestart()
    {
        var directory = TestSupport.NewDirectory("radix-recover-");
        try
        {
            using var certificate = TestSupport.CreateCertificate();
            string jobId;
            await using (var processor = await RadixProcessor.OpenAsync(new RadixConfiguration { DataDirectory = directory }))
            {
                processor.RegisterSigner("main", new TestSigner(certificate));
                var submitted = await processor.SubmitAsync(Request(certificate, "main"));
                Assert.True(submitted.IsSuccess, submitted.Error?.Message);
                jobId = submitted.Value;
                var completed = await processor.WaitAsync(jobId);
                Assert.True(completed.IsSuccess, completed.Error?.Message);
            }

            await using var recovered = await RadixProcessor.OpenAsync(new RadixConfiguration
            {
                DataDirectory = directory,
                Verification = new VerificationOptions { CheckCertificateChain = false }
            });
            var snapshot = recovered.GetJob(jobId);
            Assert.True(snapshot.IsSuccess);
            Assert.Equal(JobState.Completed, snapshot.Value.State);
            var result = await recovered.WaitAsync(jobId);
            Assert.True(result.IsSuccess, result.Error?.Message);
            var verified = recovered.Verify(result.Value.Pdf);
            Assert.True(verified.Value.IsValid);
        }
        finally
        {
            TestSupport.Delete(directory);
        }
    }

    [Fact]
    public async Task WaitReturnsWhenSignerIsMissing()
    {
        var directory = TestSupport.NewDirectory("radix-recover-");
        try
        {
            string jobId;
            await using (var processor = await RadixProcessor.OpenAsync(new RadixConfiguration { DataDirectory = directory }))
            {
                using var certificate = TestSupport.CreateCertificate();
                var submitted = await processor.SubmitAsync(new DocumentRequest
                {
                    Template = TestSupport.Template(),
                    Values = new Dictionary<string, RadixValue> { ["title"] = RadixValue.FromText("Waiting") },
                    Signing = new SigningOptions { SignerName = "main", Certificate = certificate }
                });
                Assert.True(submitted.IsSuccess, submitted.Error?.Message);
                jobId = submitted.Value;
                var waiting = await processor.WaitAsync(jobId);
                Assert.False(waiting.IsSuccess);
                Assert.Equal(RadixErrorCode.AwaitingSigner, waiting.Error.Code);
            }

            await using var recovered = await RadixProcessor.OpenAsync(new RadixConfiguration { DataDirectory = directory });
            using var recoveredCertificate = TestSupport.CreateCertificate();
            recovered.RegisterSigner("main", new TestSigner(recoveredCertificate));
            var completed = await recovered.WaitAsync(jobId);
            Assert.True(completed.IsSuccess, completed.Error?.Message);
        }
        finally
        {
            TestSupport.Delete(directory);
        }
    }

    [Fact]
    public async Task ConcurrentJobsCompleteIndependently()
    {
        var directory = TestSupport.NewDirectory("radix-batch-");
        try
        {
            await using var processor = await RadixProcessor.OpenAsync(new RadixConfiguration { DataDirectory = directory });
            using var certificate = TestSupport.CreateCertificate();
            var results = await Task.WhenAll(Enumerable.Range(0, 4).Select(index => processor.ProduceAsync(new DocumentRequest
            {
                Template = TestSupport.Template(),
                Values = new Dictionary<string, RadixValue> { ["title"] = RadixValue.FromText("Batch " + index) },
                Signing = new SigningOptions { Certificate = certificate }
            })));

            Assert.All(results, result => Assert.True(result.IsSuccess, result.Error?.Message));
            Assert.Equal(4, results.Select(result => result.Value.JobId).Distinct().Count());
        }
        finally
        {
            TestSupport.Delete(directory);
        }
    }

    private static DocumentRequest Request(X509Certificate2 certificate, string signerName) => new()
    {
        Template = TestSupport.Template(),
        Values = new Dictionary<string, RadixValue> { ["title"] = RadixValue.FromText("Recovered") },
        Signing = new SigningOptions { SignerName = signerName, Certificate = certificate }
    };
}
