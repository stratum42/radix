using System.Text;
using Radix.Templates;

namespace Radix.Compilation;

/// <summary>Injects language setup into filled LaTeX source.</summary>
internal static class SourceInjector
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static InjectedSource InjectLanguages(
        ReadOnlySpan<byte> source,
        ReadOnlySpan<SourceLocation> lineMap,
        string defaultLanguage,
        IReadOnlyList<string> fieldLanguages)
    {
        var languages = new List<string>();
        Add(languages, defaultLanguage);
        foreach (var language in fieldLanguages)
        {
            Add(languages, language);
        }

        var bytes = source.ToArray();
        var index = TemplateEngine.FindDocumentBegin(bytes);
        if (index < 0)
        {
            throw new RadixFailureException(RadixErrorCode.Compilation, "The template does not contain \\begin{document}.");
        }

        var text = Utf8.GetString(bytes);
        var setup = BuildSetup(languages);
        var insertIndex = Utf8.GetCharCount(bytes.AsSpan(0, index));
        var injected = text.Insert(insertIndex, setup);
        return new InjectedSource(Utf8.GetBytes(injected), SpliceMap(lineMap, text, insertIndex, setup));
    }

    private static SourceLocation[] SpliceMap(ReadOnlySpan<SourceLocation> lineMap, string text, int insertIndex, string setup)
    {
        var insertLine = 1;
        for (var i = 0; i < insertIndex; i++)
        {
            if (text[i] == '\n')
            {
                insertLine++;
            }
        }

        var origin = insertLine - 1 < lineMap.Length ? lineMap[insertLine - 1] : new SourceLocation(0, 1, 0);
        var setupLines = 0;
        foreach (var character in setup)
        {
            if (character == '\n')
            {
                setupLines++;
            }
        }

        var map = new SourceLocation[lineMap.Length + setupLines];
        var written = 0;
        for (var line = 0; line < insertLine - 1 && line < lineMap.Length; line++)
        {
            map[written++] = lineMap[line];
        }

        for (var line = 0; line < setupLines; line++)
        {
            map[written++] = origin;
        }

        for (var line = insertLine - 1; line < lineMap.Length; line++)
        {
            map[written++] = lineMap[line];
        }

        return map;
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
