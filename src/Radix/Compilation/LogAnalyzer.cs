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

    internal static RadixError Analyze(string log, string standardOutput, int maxLogBytes)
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
            diagnostics.Add(new RadixDiagnostic(
                "tex.file-line",
                match.Groups["message"].Value.Trim(),
                GeneratedLocation: new SourceLocation(line, 1, 0)));
        }

        foreach (Match match in BangError().Matches(combined))
        {
            var message = match.Groups["message"].Value.Trim();
            var lineMatch = LineMarker().Match(combined, match.Index);
            SourceLocation? generated = lineMatch.Success
                ? new SourceLocation(int.Parse(lineMatch.Groups["line"].Value), 1, 0)
                : null;
            diagnostics.Add(new RadixDiagnostic(Classify(message), message, GeneratedLocation: generated));
        }

        if (combined.Contains("Missing character:", StringComparison.Ordinal))
        {
            diagnostics.Add(new RadixDiagnostic("tex.missing-glyph", "The selected font does not contain every character in the document."));
        }

        var code = SelectCode(diagnostics, combined);
        var messageText = diagnostics.Count > 0
            ? diagnostics[0].Message
            : "The TeX engine failed to produce a PDF.";
        return new RadixError(code, messageText, Diagnostics: diagnostics.ToImmutable());
    }

    private static string Classify(string message)
    {
        if (message.Contains("Undefined control sequence", StringComparison.OrdinalIgnoreCase))
        {
            return "tex.undefined-control-sequence";
        }

        if (message.Contains("not found", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("cannot be found", StringComparison.OrdinalIgnoreCase))
        {
            return "tex.missing-file";
        }

        if (message.Contains("font", StringComparison.OrdinalIgnoreCase))
        {
            return "tex.font";
        }

        return "tex.error";
    }

    private static RadixErrorCode SelectCode(ImmutableArray<RadixDiagnostic>.Builder diagnostics, string log)
    {
        if (diagnostics.Any(diagnostic => diagnostic.Code is "tex.font" or "tex.missing-glyph") ||
            log.Contains("fontspec", StringComparison.OrdinalIgnoreCase) && log.Contains("cannot be found", StringComparison.OrdinalIgnoreCase))
        {
            return RadixErrorCode.FontUnavailable;
        }

        if (log.Contains("Unknown language", StringComparison.OrdinalIgnoreCase) ||
            log.Contains("hyphenation patterns", StringComparison.OrdinalIgnoreCase))
        {
            return RadixErrorCode.LanguageUnavailable;
        }

        return RadixErrorCode.Compilation;
    }
}
