using System.IO.Compression;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Radix.Tests;

public sealed class CacheTests
{
    [Fact]
    public async Task RepeatedFillReusesCachedPdf()
    {
        var directory = TestSupport.NewDirectory("radix-cache-");
        try
        {
            await using var processor = await RadixProcessor.OpenAsync(new RadixConfiguration { DataDirectory = directory });
            using var certificate = TestSupport.CreateCertificate();
            var request = Request(certificate, "Cached");
            var first = await processor.ProduceAsync(request);
            var second = await processor.ProduceAsync(request);
            Assert.True(first.IsSuccess, first.Error?.Message);
            Assert.True(second.IsSuccess, second.Error?.Message);
            Assert.Equal(1, processor.PdfCacheHits);
        }
        finally
        {
            TestSupport.Delete(directory);
        }
    }

    [Fact]
    public async Task ChangedAssetMissesPdfCache()
    {
        var directory = TestSupport.NewDirectory("radix-cache-");
        try
        {
            await using var processor = await RadixProcessor.OpenAsync(new RadixConfiguration { DataDirectory = directory });
            using var certificate = TestSupport.CreateCertificate();
            var first = await processor.ProduceAsync(ArchiveRequest(certificate, "one"));
            var second = await processor.ProduceAsync(ArchiveRequest(certificate, "two"));
            Assert.True(first.IsSuccess, first.Error?.Message);
            Assert.True(second.IsSuccess, second.Error?.Message);
            Assert.Equal(0, processor.PdfCacheHits);
        }
        finally
        {
            TestSupport.Delete(directory);
        }
    }

    [Fact]
    public async Task ConcurrentParseMissesShareOneFlight()
    {
        var directory = TestSupport.NewDirectory("radix-cache-");
        try
        {
            await using var processor = await RadixProcessor.OpenAsync(new RadixConfiguration { DataDirectory = directory });
            var template = TestSupport.Template();
            var inspections = Enumerable.Range(0, 8).Select(_ => processor.InspectAsync(template)).ToArray();
            var results = await Task.WhenAll(inspections);
            Assert.All(results, result => Assert.True(result.IsSuccess, result.Error?.Message));
            var again = await processor.InspectAsync(template);
            Assert.True(again.IsSuccess, again.Error?.Message);
            Assert.True(processor.ParseCacheHits >= 1);
        }
        finally
        {
            TestSupport.Delete(directory);
        }
    }

    [Fact]
    public async Task ParsedTemplateCacheIsReused()
    {
        var directory = TestSupport.NewDirectory("radix-cache-");
        try
        {
            await using (var processor = await RadixProcessor.OpenAsync(new RadixConfiguration { DataDirectory = directory }))
            {
                var template = TestSupport.Template();
                var first = await processor.InspectAsync(template);
                var second = await processor.InspectAsync(template);
                Assert.True(first.IsSuccess, first.Error?.Message);
                Assert.True(second.IsSuccess, second.Error?.Message);
                Assert.True(processor.ParseCacheHits >= 1);
            }

            await using var reopened = await RadixProcessor.OpenAsync(new RadixConfiguration { DataDirectory = directory });
            var third = await reopened.InspectAsync(TestSupport.Template());
            Assert.True(third.IsSuccess, third.Error?.Message);
            Assert.True(reopened.ParseCacheHits >= 1);
        }
        finally
        {
            TestSupport.Delete(directory);
        }
    }

    private static DocumentRequest Request(X509Certificate2 certificate, string title) => new()
    {
        Template = TestSupport.Template(),
        Values = new Dictionary<string, RadixValue> { ["title"] = RadixValue.FromText(title) },
        Signing = new SigningOptions { Certificate = certificate }
    };

    private static DocumentRequest ArchiveRequest(X509Certificate2 certificate, string assetText)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(zip, "main.tex", """
                \documentclass{article}
                \usepackage{fontspec}
                \setmainfont{DejaVu Serif}
                \begin{document}
                \radix{title}
                \input{note.tex}
                \end{document}
                """);
            Write(zip, "note.tex", assetText);
        }

        return new DocumentRequest
        {
            Template = RadixTemplate.FromZip(stream.ToArray(), new RadixConfiguration()),
            Values = new Dictionary<string, RadixValue> { ["title"] = RadixValue.FromText("Archive") },
            Signing = new SigningOptions { Certificate = certificate }
        };
    }

    private static void Write(ZipArchive zip, string name, string text)
    {
        var entry = zip.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write(text);
    }
}
