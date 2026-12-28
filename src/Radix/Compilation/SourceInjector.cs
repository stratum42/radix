using System.Text;
using Radix.Templates;

namespace Radix.Compilation;

/// <summary>Injects language setup into filled LaTeX source.</summary>
internal static class SourceInjector
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static byte[] InjectLanguages(ReadOnlySpan<byte> source, string defaultLanguage, IReadOnlyList<string> fieldLanguages)
    {
        var languages = new List<string>();
        Add(languages, defaultLanguage);
        foreach (var language in fieldLanguages)
        {
            Add(languages, language);
        }

        var text = Utf8.GetString(source);
        var setup = BuildSetup(languages);
        var marker = "\\begin{document}";
        var index = text.IndexOf(marker, StringComparison.Ordinal);
        if (index < 0)
        {
            throw new RadixFailureException(RadixErrorCode.Compilation, "The template does not contain \\begin{document}.");
        }

        var injected = text.Insert(index, setup);
        return Utf8.GetBytes(injected);
    }

    private static void Add(List<string> languages, string tag)
    {
        if (!FSharpOption.TryGet(Languages.Normalize(tag), out var tagValue))
        {
            throw new RadixFailureException(RadixErrorCode.LanguageUnavailable, $"The language tag '{tag}' is not supported.");
        }

        if (!languages.Contains(tagValue, StringComparer.Ordinal))
        {
            languages.Add(tagValue);
        }
    }

    private static string BuildSetup(IReadOnlyList<string> languages)
    {
        var builder = new StringBuilder();
        builder.AppendLine("% Radix language setup");
        builder.AppendLine("\\tracinglostchars=3");
        builder.AppendLine("\\usepackage{babel}");
        for (var index = 0; index < languages.Count; index++)
        {
            var name = BabelName(languages[index]);
            if (index == 0)
            {
                builder.Append("\\babelprovide[import,main]{").Append(name).AppendLine("}");
            }
            else
            {
                builder.Append("\\babelprovide[import]{").Append(name).AppendLine("}");
            }
        }

        return builder.ToString();
    }

    private static string BabelName(string tag)
    {
        if (!FSharpOption.TryGet(Languages.TryGet(tag), out var language))
        {
            throw new RadixFailureException(RadixErrorCode.LanguageUnavailable, $"The language tag '{tag}' is not supported.");
        }

        return language.BabelName;
    }
}
