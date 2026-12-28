namespace Radix.Tests;

public sealed class ProcessorTests
{
    [Fact]
    public async Task ProduceSignAndVerifyDocument()
    {
        var directory = TestSupport.NewDirectory("radix-proc-");
        try
        {
            await using var processor = await RadixProcessor.OpenAsync(new RadixConfiguration
            {
                DataDirectory = directory,
                Verification = new VerificationOptions { CheckCertificateChain = false }
            });
            var template = TestSupport.Template();
            using var certificate = TestSupport.CreateCertificate();
            var result = await processor.ProduceAsync(new DocumentRequest
            {
                Template = template,
                Values = new Dictionary<string, RadixValue> { ["title"] = RadixValue.FromText("Signed report") },
                Signing = new SigningOptions { Certificate = certificate }
            });
            Assert.True(result.IsSuccess, result.Error?.Message);
            var verified = processor.Verify(result.Value.Pdf);
            Assert.True(verified.IsSuccess);
            Assert.True(verified.Value.IsValid);

            var tampered = result.Value.Pdf.ToArray();
            tampered[^20] ^= 0xFF;
            var tamperedResult = processor.Verify(tampered);
            Assert.True(tamperedResult.IsSuccess);
            Assert.False(tamperedResult.Value.IsValid);

            var acknowledged = await processor.AcknowledgeAsync(result.Value.JobId);
            Assert.True(acknowledged.IsSuccess);
        }
        finally
        {
            TestSupport.Delete(directory);
        }
    }

    [Fact]
    public async Task JsonAdapterRejectsInvalidJson()
    {
        var error = Assert.Throws<RadixFailureException>(() => ValueAdapters.FromJson("{"u8, new RadixConfiguration()));
        Assert.Equal(RadixErrorCode.InvalidValue, error.Error.Code);
        await Task.CompletedTask;
    }
}
