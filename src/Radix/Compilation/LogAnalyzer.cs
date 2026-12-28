using System.Collections.Immutable;
using System.Text.RegularExpressions;

namespace Radix.Compilation;

/// <summary>Classifies TeX log output and maps diagnostics to source locations.</summary>
internal static partial class LogAnalyzer
{
    [GeneratedRegex(@"^(?<file>[^:\r\n]+):(?<line>\d+):\s*(?<message>.+)$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex FileLineError();

    [GeneratedRegex(@"^!\s+(?<message>.+)$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex BangError();

    [GeneratedRegex(@"l\.(?<line>\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex LineMarker();

    internal static RadixError Analyze(string log, string standardOutput, int maxLogBytes, ReadOnlySpan<SourceLocation> lineMap = default)
    {
        var combined = string.IsNullOrWhiteSpace(log) ? standardOutput : log;
        if (combined.Length > maxLogBytes)
        {
            combined = combined[^maxLogBytes..];
        }

        var diagnostics = ImmutableArray.CreateBuilder<RadixDiagnostic>();
        foreach (Match match in FileLineError().Matches(combined))
        {
            var line = int.Parse(match.Groups["line"].Value);
            var column = ColumnAfter(combined, match.Index, line);
            diagnostics.Add(new RadixDiagnostic(
                "tex.file-line",
                match.Groups["message"].Value.Trim(),
                Map(lineMap, line, column),
                new SourceLocation(line, column, 0)));
        }

        foreach (Match match in BangError().Matches(combined))
        {
            var message = match.Groups["message"].Value.Trim();
            var lineMatch = LineMarker().Match(combined, match.Index);
            SourceLocation? generated = null;
            if (lineMatch.Success)
            {
                var line = int.Parse(lineMatch.Groups["line"].Value);
                generated = new SourceLocation(line, ColumnFromMarker(combined, lineMatch), 0);
            }

            diagnostics.Add(new RadixDiagnostic(
                Classify(message),
                message,
                generated is { } generatedLine ? Map(lineMap, generatedLine.Line, generatedLine.Column) : null,
                generated));
        }

        if (combined.Contains("Missing character:", StringComparison.Ordinal))
        {
            diagnostics.Add(new RadixDiagnostic("tex.missing-glyph", "The selected font does not contain every character in the document."));
        }

        var code = SelectCode(diagnostics, combined);
        var messageText = diagnostics.Count > 0
            ? diagnostics[0].Message
            : "The TeX engine failed to produce a PDF.";
        var location = diagnostics.Count > 0 ? diagnostics[0].Location : null;
        return new RadixError(code, messageText, Location: location, Diagnostics: diagnostics.ToImmutable());
    }

    private static SourceLocation? Map(ReadOnlySpan<SourceLocation> lineMap, int generatedLine, int generatedColumn)
    {
        if (generatedLine <= 0 || generatedLine > lineMap.Length)
        {
            return null;
        }

        var origin = lineMap[generatedLine - 1];
        if (origin.Line <= 0)
        {
            return null;
        }

        var column = origin.Column + Math.Max(generatedColumn, 1) - 1;
        return new SourceLocation(origin.Line, column, 0);
    }

    private static int ColumnAfter(string log, int start, int line)
    {
        var marker = LineMarker().Match(log, start);
        if (marker.Success && int.Parse(marker.Groups["line"].Value) == line)
        {
            return ColumnFromMarker(log, marker);
        }

        return 1;
    }

    private static int ColumnFromMarker(string log, Match marker)
    {
        var start = marker.Index + marker.Length;
        var end = log.IndexOf('\n', start);
        if (end < 0)
        {
            end = log.Length;
        }

        var prefix = log[start..end];
        if (prefix.StartsWith(' '))
        {
            prefix = prefix[1..];
        }

        return prefix.Length + 1;
    }

    private static readonly (string Needle, string Code)[] ClassifyRules =
    [
        ("Undefined control sequence", "tex.undefined-control-sequence"),
        ("not found", "tex.missing-file"),
        ("cannot be found", "tex.missing-file"),
        ("font", "tex.font")
    ];

    private static readonly (Func<ImmutableArray<RadixDiagnostic>.Builder, string, bool> Match, RadixErrorCode Code)[] SelectRules =
    [
        (static (diagnostics, log) =>
            diagnostics.Any(diagnostic => diagnostic.Code is "tex.font" or "tex.missing-glyph") ||
            (log.Contains("fontspec", StringComparison.OrdinalIgnoreCase) && log.Contains("cannot be found", StringComparison.OrdinalIgnoreCase)),
            RadixErrorCode.FontUnavailable),
        (static (_, log) =>
            log.Contains("Unknown language", StringComparison.OrdinalIgnoreCase) ||
            log.Contains("hyphenation patterns", StringComparison.OrdinalIgnoreCase),
            RadixErrorCode.LanguageUnavailable)
    ];

    private static string Classify(string message)
    {
        foreach (var rule in ClassifyRules)
        {
            if (message.Contains(rule.Needle, StringComparison.OrdinalIgnoreCase))
            {
                return rule.Code;
            }
        }

        return "tex.error";
    }

    private static RadixErrorCode SelectCode(ImmutableArray<RadixDiagnostic>.Builder diagnostics, string log)
    {
        foreach (var rule in SelectRules)
        {
            if (rule.Match(diagnostics, log))
            {
                return rule.Code;
            }
        }

        return RadixErrorCode.Compilation;
    }
}
