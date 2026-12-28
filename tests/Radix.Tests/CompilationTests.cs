using System.Text;
using Radix.Compilation;

namespace Radix.Tests;

public sealed class CompilationTests
{
    [Fact]
    public async Task CompilationErrorMapsToTemplateLocation()
    {
        var directory = TestSupport.NewDirectory("radix-compile-");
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
}
