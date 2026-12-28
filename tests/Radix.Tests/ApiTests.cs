using System.IO.Compression;
using System.Text;

namespace Radix.Tests;

public sealed class ApiTests
{
    [Fact]
    public async Task MissingRequiredValueFailsFillAndProduce()
    {
        var directory = TestSupport.NewDirectory("radix-api-");
        try
        {
            await using var processor = await RadixProcessor.OpenAsync(new RadixConfiguration { DataDirectory = directory });
            var template = TestSupport.Template();
            var filled = await processor.FillAsync(template, new Dictionary<string, RadixValue>());
            Assert.False(filled.IsSuccess);
            Assert.Equal(RadixErrorCode.MissingValue, filled.Error.Code);
            Assert.Equal("title", filled.Error.Field);

            using var certificate = TestSupport.CreateCertificate();
            var produced = await processor.ProduceAsync(new DocumentRequest
            {
                Template = template,
                Values = new Dictionary<string, RadixValue>(),
                Signing = new SigningOptions { Certificate = certificate }
            });
            Assert.False(produced.IsSuccess);
            Assert.Equal(RadixErrorCode.MissingValue, produced.Error.Code);
        }
        finally
        {
            TestSupport.Delete(directory);
        }
    }

    [Fact]
    public async Task OptionalFieldMayBeOmitted()
    {
        var directory = TestSupport.NewDirectory("radix-api-");
        try
        {
            await using var processor = await RadixProcessor.OpenAsync(new RadixConfiguration { DataDirectory = directory });
            var template = RadixTemplate.FromText("""
                \begin{document}
                \radixdeclare{note}{required=false}
                \radix{note}
                \end{document}
                """);
            var filled = await processor.FillAsync(template, new Dictionary<string, RadixValue>());
            Assert.True(filled.IsSuccess, filled.Error?.Message);
            var source = Encoding.UTF8.GetString(filled.Value);
            Assert.DoesNotContain("\\radix", source);
            Assert.Contains("\\babelprovide", source);
        }
        finally
        {
            TestSupport.Delete(directory);
        }
    }

    [Fact]
    public async Task InvalidConfigurationIsRejected()
    {
        var error = await Assert.ThrowsAsync<RadixFailureException>(() => RadixProcessor.OpenAsync(new RadixConfiguration
        {
            DataDirectory = TestSupport.NewDirectory("radix-api-"),
            MaxTransientAttempts = 0
        }));
        Assert.Equal(RadixErrorCode.Configuration, error.Error.Code);
    }

    [Fact]
    public void UnsafeArchivePathIsRejected()
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry("../main.tex");
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write("\\begin{document}\\end{document}");
        }

        var error = Assert.Throws<RadixFailureException>(() => RadixTemplate.FromZip(stream.ToArray(), new RadixConfiguration()));
        Assert.Equal(RadixErrorCode.TemplateInput, error.Error.Code);
    }

    [Fact]
    public async Task OversizedTemplateIsRejected()
    {
        var directory = TestSupport.NewDirectory("radix-api-");
        try
        {
            await using var processor = await RadixProcessor.OpenAsync(new RadixConfiguration
            {
                DataDirectory = directory,
                Limits = new RadixLimits { MaxTemplateBytes = 16, MaxArchiveExpandedBytes = 32 }
            });
            var result = await processor.InspectAsync(RadixTemplate.FromText("\\begin{document}too large\\end{document}"));
            Assert.False(result.IsSuccess);
            Assert.Equal(RadixErrorCode.ResourceLimit, result.Error.Code);
        }
        finally
        {
            TestSupport.Delete(directory);
        }
    }

    [Fact]
    public async Task FillRejectsOversizedValues()
    {
        var directory = TestSupport.NewDirectory("radix-api-");
        try
        {
            await using var processor = await RadixProcessor.OpenAsync(new RadixConfiguration
            {
                DataDirectory = directory,
                Limits = new RadixLimits { MaxValuesBytes = 16, MaxFieldBytes = 16 }
            });
            var filled = await processor.FillAsync(
                TestSupport.Template(),
                new Dictionary<string, RadixValue> { ["title"] = RadixValue.FromText("This value is too large for the configured limit.") });
            Assert.False(filled.IsSuccess);
            Assert.Equal(RadixErrorCode.ResourceLimit, filled.Error.Code);
        }
        finally
        {
            TestSupport.Delete(directory);
        }
    }

    [Fact]
    public async Task NamedSignerDoesNotFallBackToCertificate()
    {
        var directory = TestSupport.NewDirectory("radix-api-");
        try
        {
            await using var processor = await RadixProcessor.OpenAsync(new RadixConfiguration { DataDirectory = directory });
            using var certificate = TestSupport.CreateCertificate();
            var submitted = await processor.SubmitAsync(new DocumentRequest
            {
                Template = TestSupport.Template(),
                Values = new Dictionary<string, RadixValue> { ["title"] = RadixValue.FromText("Named") },
                Signing = new SigningOptions { SignerName = "missing", Certificate = certificate }
            });
            Assert.True(submitted.IsSuccess, submitted.Error?.Message);
            var waiting = await processor.WaitAsync(submitted.Value);
            Assert.False(waiting.IsSuccess);
            Assert.Equal(RadixErrorCode.AwaitingSigner, waiting.Error.Code);
        }
        finally
        {
            TestSupport.Delete(directory);
        }
    }

    [Fact]
    public void InvalidUtf8TemplateIsRejected()
    {
        var error = Assert.Throws<RadixFailureException>(() => RadixTemplate.FromUtf8([0xC3, 0x28]));
        Assert.Equal(RadixErrorCode.TemplateInput, error.Error.Code);
        Assert.Contains("UTF-8", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AcknowledgmentRemovesCompletedJob()
    {
        var directory = TestSupport.NewDirectory("radix-api-");
        try
        {
            string jobId;
            await using (var processor = await RadixProcessor.OpenAsync(new RadixConfiguration
            {
                DataDirectory = directory,
                Verification = new VerificationOptions { CheckCertificateChain = false }
            }))
            {
                using var certificate = TestSupport.CreateCertificate();
                var produced = await processor.ProduceAsync(new DocumentRequest
                {
                    Template = TestSupport.Template(),
                    Values = new Dictionary<string, RadixValue> { ["title"] = RadixValue.FromText("Ack") },
                    Signing = new SigningOptions { Certificate = certificate }
                });
                Assert.True(produced.IsSuccess, produced.Error?.Message);
                jobId = produced.Value.JobId;
                var verified = processor.Verify(produced.Value.Pdf);
                Assert.True(verified.IsSuccess);
                Assert.True(verified.Value.IsValid);
            }

            await using var recovered = await RadixProcessor.OpenAsync(new RadixConfiguration { DataDirectory = directory });
            Assert.True(recovered.GetJob(jobId).IsSuccess);
            var acknowledged = await recovered.AcknowledgeAsync(jobId);
            Assert.True(acknowledged.IsSuccess);
            var missing = recovered.GetJob(jobId);
            Assert.False(missing.IsSuccess);
            Assert.Equal(RadixErrorCode.JobNotFound, missing.Error.Code);
        }
        finally
        {
            TestSupport.Delete(directory);
        }
    }
}
