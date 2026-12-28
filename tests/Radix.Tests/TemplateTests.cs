using System.Text;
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
}
