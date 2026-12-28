using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Radix.Signing;
using Radix.Templates;

namespace Radix.Tests;

public sealed class GapTests
{
    [Fact]
    public async Task CompilationErrorMapsToTemplateLine()
    {
        var directory = NewDirectory();
        try
        {
            await using var processor = await RadixProcessor.OpenAsync(new RadixOptions { DataDirectory = directory });
            using var certificate = CreateCertificate();
            var template = RadixTemplate.FromText("""
                \documentclass{article}
                \usepackage{fontspec}
                \setmainfont{DejaVu Serif}
                \begin{document}
                \radix{title}
                \undefinedradixcommand
                \end{document}
                """);
            var result = await processor.ProduceAsync(new DocumentRequest
            {
                Template = template,
                Values = new Dictionary<string, RadixValue> { ["title"] = RadixValue.FromText("Report") },
                Signing = new SigningOptions { Certificate = certificate }
            });

            Assert.False(result.IsSuccess);
            Assert.Equal(RadixErrorCode.Compilation, result.Error.Code);
            Assert.NotNull(result.Error.Location);
            Assert.Equal(6, result.Error.Location.Value.Line);
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public void FillRecordsTemplateLines()
    {
        var parsed = TemplateEngine.Parse(Encoding.UTF8.GetBytes("\\begin{document}\n\\radix{title}\n\\end{document}\n"), 8);
        var filled = TemplateEngine.Fill(
            parsed,
            new Dictionary<string, RadixValue> { ["title"] = RadixValue.FromText("Hello") },
            "en",
            4096,
            1024,
            10);
        Assert.Contains(2, filled.LineMap);
    }

    [Fact]
    public async Task RepeatedFillReusesCachedPdf()
    {
        var directory = NewDirectory();
        try
        {
            await using var processor = await RadixProcessor.OpenAsync(new RadixOptions { DataDirectory = directory });
            using var certificate = CreateCertificate();
            var request = Request(certificate, "Cached");
            var first = await processor.ProduceAsync(request);
            var second = await processor.ProduceAsync(request);
            Assert.True(first.IsSuccess, first.Error?.Message);
            Assert.True(second.IsSuccess, second.Error?.Message);
            Assert.Equal(1, processor.PdfCacheHits);
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task ChangedAssetMissesPdfCache()
    {
        var directory = NewDirectory();
        try
        {
            await using var processor = await RadixProcessor.OpenAsync(new RadixOptions { DataDirectory = directory });
            using var certificate = CreateCertificate();
            var first = await processor.ProduceAsync(ArchiveRequest(certificate, "one"));
            var second = await processor.ProduceAsync(ArchiveRequest(certificate, "two"));
            Assert.True(first.IsSuccess, first.Error?.Message);
            Assert.True(second.IsSuccess, second.Error?.Message);
            Assert.Equal(0, processor.PdfCacheHits);
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task WaitReturnsWhenSignerIsMissing()
    {
        var directory = NewDirectory();
        try
        {
            string jobId;
            await using (var processor = await RadixProcessor.OpenAsync(new RadixOptions { DataDirectory = directory }))
            {
                using var certificate = CreateCertificate();
                var submitted = await processor.SubmitAsync(new DocumentRequest
                {
                    Template = Template(),
                    Values = new Dictionary<string, RadixValue> { ["title"] = RadixValue.FromText("Waiting") },
                    Signing = new SigningOptions { SignerName = "main", Certificate = certificate }
                });
                Assert.True(submitted.IsSuccess, submitted.Error?.Message);
                jobId = submitted.Value;
                var waiting = await processor.WaitAsync(jobId);
                Assert.False(waiting.IsSuccess);
                Assert.Equal(RadixErrorCode.AwaitingSigner, waiting.Error.Code);
            }

            await using var recovered = await RadixProcessor.OpenAsync(new RadixOptions { DataDirectory = directory });
            using var recoveredCertificate = CreateCertificate();
            recovered.RegisterSigner("main", new TestSigner(recoveredCertificate));
            var completed = await recovered.WaitAsync(jobId);
            Assert.True(completed.IsSuccess, completed.Error?.Message);
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public void BaselineTRequiresTimestampClient()
    {
        using var certificate = CreateCertificate();
        var error = Assert.Throws<RadixFailureException>(() => DocumentSigner.Sign(
            "%PDF-1.4\n"u8.ToArray(),
            new SigningOptions { Profile = PadesProfile.BaselineT, Certificate = certificate },
            new TestSigner(certificate)));
        Assert.Equal(RadixErrorCode.Signing, error.Error.Code);
    }

    private static DocumentRequest Request(X509Certificate2 certificate, string title) => new()
    {
        Template = Template(),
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
            Template = RadixTemplate.FromZip(stream.ToArray(), new RadixLimits()),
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

    private static string NewDirectory() => Path.Combine(Path.GetTempPath(), "radix-gap-" + Guid.NewGuid().ToString("N"));

    private static void Delete(string directory)
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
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
