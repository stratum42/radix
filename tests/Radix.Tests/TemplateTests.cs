using System.Text;
using Radix.Runtime.Text;
using Radix.Templates;

namespace Radix.Tests;

public sealed class TemplateTests
{
    private const string Sample = """
        \documentclass{article}
        \begin{document}
        \radixdeclare{title}{type=text,required=true,max=40,lang=en}
        \radix{title}
        \radixrepeat{items}{item}
        \radix{item.name}
        \radixendrepeat
        \radixif{show}
        yes
        \radixelse
        no
        \radixendif
        \end{document}
        """;

    [Fact]
    public void InspectExtractsSchema()
    {
        var parsed = TemplateEngine.Parse(Encoding.UTF8.GetBytes(Sample), 32);
        Assert.Contains(parsed.Schema.Placeholders, field => field.Name == "title" && field.Required && field.MaxLength == 40);
        Assert.Contains(parsed.Schema.Placeholders, field => field.Name == "items");
        Assert.DoesNotContain(parsed.Schema.Placeholders, field => field.Name == "item.name");
    }

    [Fact]
    public void FillEscapesSpecialCharacters()
    {
        var parsed = TemplateEngine.Parse(Encoding.UTF8.GetBytes(@"\begin{document}\radix{title}\end{document}"), 8);
        var values = new Dictionary<string, RadixValue> { ["title"] = RadixValue.FromText(@"A&B_50%$#{}~\^") };
        var filled = Encoding.UTF8.GetString(TemplateEngine.Fill(parsed, values, "en", 4096, 1024, 100).Source);
        Assert.Contains(@"A\&B\_50\%\$\#\{\}\textasciitilde{}\textbackslash{}\textasciicircum{}", filled);
        Assert.DoesNotContain(@"\radix", filled);
    }

    [Fact]
    public void MissingRequiredFieldFails()
    {
        var parsed = TemplateEngine.Parse(Encoding.UTF8.GetBytes(@"\begin{document}\radix{title}\end{document}"), 8);
        var error = Assert.Throws<RadixFailureException>(() => TemplateEngine.Fill(parsed, new Dictionary<string, RadixValue>(), "en", 4096, 1024, 100));
        Assert.Equal(RadixErrorCode.MissingValue, error.Error.Code);
    }

    [Fact]
    public void UnknownCommandFails()
    {
        var error = Assert.Throws<RadixFailureException>(() => TemplateEngine.Parse(Encoding.UTF8.GetBytes(@"\radixunknown{x}"), 8));
        Assert.Equal(RadixErrorCode.TemplateParse, error.Error.Code);
        Assert.Contains("radixunknown", error.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RepeatsAndConditionalsExpand()
    {
        var parsed = TemplateEngine.Parse(Encoding.UTF8.GetBytes(Sample), 32);
        var values = new Dictionary<string, RadixValue>
        {
            ["title"] = RadixValue.FromText("Report"),
            ["items"] = RadixValue.FromList(
            [
                RadixValue.FromRecord([new KeyValuePair<string, RadixValue>("name", RadixValue.FromText("One"))]),
                RadixValue.FromRecord([new KeyValuePair<string, RadixValue>("name", RadixValue.FromText("Two"))])
            ]),
            ["show"] = RadixValue.FromBoolean(true)
        };
        var filled = Encoding.UTF8.GetString(TemplateEngine.Fill(parsed, values, "en", 8192, 1024, 100).Source);
        Assert.Contains("One", filled);
        Assert.Contains("Two", filled);
        Assert.Contains("yes", filled);
        Assert.DoesNotContain("no", filled);
    }

    [Fact]
    public void MarkersInsideCommentsAreIgnored()
    {
        var parsed = TemplateEngine.Parse(Encoding.UTF8.GetBytes("""
            \begin{document}
            % \radix{hidden}
            % \radixunknown{x}
            \radix{title}
            \end{document}
            """), 8);
        Assert.Contains(parsed.Schema.Placeholders, field => field.Name == "title");
        Assert.DoesNotContain(parsed.Schema.Placeholders, field => field.Name == "hidden");
    }

    [Fact]
    public void MarkersInsideVerbAreIgnored()
    {
        var parsed = TemplateEngine.Parse(Encoding.UTF8.GetBytes(@"\begin{document}\verb|\radix{hidden}|\radix{title}\end{document}"), 8);
        Assert.Contains(parsed.Schema.Placeholders, field => field.Name == "title");
        Assert.DoesNotContain(parsed.Schema.Placeholders, field => field.Name == "hidden");
    }

    [Fact]
    public void MarkersInsideVerbatimAreIgnored()
    {
        var parsed = TemplateEngine.Parse(Encoding.UTF8.GetBytes("""
            \begin{document}
            \begin{verbatim}
            \radix{hidden}
            \radixunknown{x}
            \end{verbatim}
            \radix{title}
            \end{document}
            """), 8);
        Assert.Contains(parsed.Schema.Placeholders, field => field.Name == "title");
        Assert.DoesNotContain(parsed.Schema.Placeholders, field => field.Name == "hidden");
    }

    [Fact]
    public void MalformedMarkerReportsLocation()
    {
        var error = Assert.Throws<RadixFailureException>(() => TemplateEngine.Parse(Encoding.UTF8.GetBytes("Hello\n\\radix{"), 8));
        Assert.Equal(RadixErrorCode.TemplateParse, error.Error.Code);
        Assert.Equal("A Radix argument is not closed.", error.Error.Message);
        Assert.NotNull(error.Error.Location);
        Assert.Equal(2, error.Error.Location.Value.Line);
        Assert.Equal(1, error.Error.Location.Value.Column);
        Assert.Equal(Encoding.UTF8.GetByteCount("Hello\n"), error.Error.Location.Value.Offset);
    }

    [Fact]
    public void ParseLocationUsesTheLineIndex()
    {
        var source = Encoding.UTF8.GetBytes("café\nsecond\n\\radix{");
        var error = Assert.Throws<RadixFailureException>(() => TemplateEngine.Parse(source, 8));
        Assert.Equal(3, error.Error.Location!.Value.Line);
        Assert.Equal(1, error.Error.Location.Value.Column);
        Assert.Equal(Encoding.UTF8.GetByteCount("café\nsecond\n"), error.Error.Location.Value.Offset);
    }

    [Fact]
    public void AsciiScalarCountUsesTheFastPath()
    {
        Assert.Equal(11, Escape.CountScalars("plain ascii"));
        Assert.Equal(4, Escape.CountScalars("café"));
        Assert.Equal(Utf8Scanner.CountAsciiScalars("plain ascii".AsSpan()), Escape.CountScalars("plain ascii"));
    }

    [Fact]
    public void ControlCharactersAreRejected()
    {
        var parsed = TemplateEngine.Parse(Encoding.UTF8.GetBytes(@"\begin{document}\radix{title}\end{document}"), 8);
        var error = Assert.Throws<RadixFailureException>(() => TemplateEngine.Fill(
            parsed,
            new Dictionary<string, RadixValue> { ["title"] = RadixValue.FromText("bad\u0001value") },
            "en",
            4096,
            1024,
            10));
        Assert.Equal(RadixErrorCode.Injection, error.Error.Code);
    }

    [Fact]
    public void FillRecordsTemplateLocations()
    {
        var parsed = TemplateEngine.Parse(Encoding.UTF8.GetBytes("\\begin{document}\n\\radix{title}\n\\end{document}\n"), 8);
        var filled = TemplateEngine.Fill(
            parsed,
            new Dictionary<string, RadixValue> { ["title"] = RadixValue.FromText("Hello") },
            "en",
            4096,
            1024,
            10);
        Assert.Contains(filled.LineMap, location => location.Line == 2 && location.Column == 1);
    }

    [Fact]
    public void UnclosedVerbatimFails()
    {
        var error = Assert.Throws<RadixFailureException>(() => TemplateEngine.Parse(Encoding.UTF8.GetBytes("\\begin{verbatim}\ntext"), 8));
        Assert.Equal(RadixErrorCode.TemplateParse, error.Error.Code);
        Assert.Contains("not closed", error.Error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DocumentBeginIgnoresCommentsAndVerbatim()
    {
        var source = Encoding.UTF8.GetBytes("""
            % \begin{document}
            \begin{verbatim}
            \begin{document}
            \end{verbatim}
            \begin{document}
            body
            \end{document}
            """);
        var offset = Parser.FindDocumentBegin(source);
        Assert.True(offset > 0);
        Assert.Equal("\\begin{document}", Encoding.UTF8.GetString(source, offset, "\\begin{document}".Length));
        Assert.Equal(source.AsSpan().LastIndexOf("\\begin{document}"u8), offset);
    }
}
