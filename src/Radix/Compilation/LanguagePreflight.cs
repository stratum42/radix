using System.Diagnostics;
using Radix.Templates;

namespace Radix.Compilation;

/// <summary>Checks that declared languages and their hyphenation patterns are available.</summary>
internal static class LanguagePreflight
{
    internal static void EnsureAvailable(IEnumerable<string> languageTags, string? texDirectory, CancellationToken cancellationToken)
    {
        var kpsewhich = TexLocator.LocateTool("kpsewhich", texDirectory)
            ?? throw new RadixFailureException(RadixErrorCode.TexUnavailable, "The kpsewhich tool could not be found.");

        foreach (var tag in languageTags.Distinct(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!FSharpOption.TryGet(Languages.TryGet(tag), out var info))
            {
                throw new RadixFailureException(RadixErrorCode.LanguageUnavailable, $"The language tag '{tag}' is not supported.");
            }

            if (string.IsNullOrEmpty(info.PatternFile))
            {
                continue;
            }

            if (!FileExists(kpsewhich, info.PatternFile, cancellationToken))
            {
                throw new RadixFailureException(
                    RadixErrorCode.LanguageUnavailable,
                    $"Hyphenation patterns for '{info.BabelName}' are not installed.");
            }
        }
    }

    private static bool FileExists(string kpsewhich, string fileName, CancellationToken cancellationToken)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = kpsewhich,
                ArgumentList = { fileName },
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            }
        };

        process.Start();
        var output = process.StandardOutput.ReadToEnd();
        if (!process.WaitForExit(10_000))
        {
            process.Kill(entireProcessTree: true);
            throw new RadixFailureException(RadixErrorCode.Timeout, "The language availability check timed out.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        return process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output);
    }
}
