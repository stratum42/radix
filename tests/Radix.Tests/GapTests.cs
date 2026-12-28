using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Radix.Compilation;
using Radix.Signing;
using Radix.Templates;

namespace Radix.Tests;

public sealed class GapTests
{
    [Fact]
    public async Task CompilationErrorMapsToTemplateLine()
    {
        var directory = TestSupport.NewDirectory("radix-gap-");
        try
        {
            await using var processor = await RadixProcessor.OpenAsync(new RadixConfiguration { DataDirectory = directory });
            using var certificate = TestSupport.CreateCertificate();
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
            Assert.True(result.Error.Location.Value.Column > 1);
        }
        finally
        {
            TestSupport.Delete(directory);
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
        Assert.Contains(filled.LineMap, location => location.Line == 2);
    }

    [Fact]
    public async Task RepeatedFillReusesCachedPdf()
    {
        var directory = TestSupport.NewDirectory("radix-gap-");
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
        var directory = TestSupport.NewDirectory("radix-gap-");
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
    public async Task WaitReturnsWhenSignerIsMissing()
    {
        var directory = TestSupport.NewDirectory("radix-gap-");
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
    public async Task ParsedTemplateCacheIsReusedAsynchronously()
    {
        var directory = TestSupport.NewDirectory("radix-gap-");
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

    [Fact]
    public void LanguageSetupIgnoresCommentedDocumentBegin()
    {
        var source = Encoding.UTF8.GetBytes("% \\begin{document}\n\\begin{document}\nHello\n\\end{document}\n");
        var injected = SourceInjector.InjectLanguages(source, [new SourceLocation(1, 1, 0), new SourceLocation(2, 1, 0), new SourceLocation(3, 1, 0), new SourceLocation(4, 1, 0)], "en", []);
        var text = Encoding.UTF8.GetString(injected.Source);
        var setup = text.IndexOf("% Radix language setup", StringComparison.Ordinal);
        var commented = text.IndexOf("% \\begin{document}", StringComparison.Ordinal);
        var real = text.LastIndexOf("\\begin{document}", StringComparison.Ordinal);
        Assert.True(commented >= 0 && setup > commented && real > setup);
    }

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
