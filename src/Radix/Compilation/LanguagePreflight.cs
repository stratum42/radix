using System.Collections.Concurrent;
using System.Diagnostics;
using Radix.Templates;

namespace Radix.Compilation;

/// <summary>Checks that declared languages and their hyphenation patterns are available.</summary>
internal static class LanguagePreflight
{
    private static readonly ConcurrentDictionary<string, byte> AvailablePatterns = new(StringComparer.Ordinal);

    internal static async Task EnsureAvailableAsync(
        IEnumerable<string> languageTags,
        string? texDirectory,
        int maxConcurrency,
        CancellationToken cancellationToken)
    {
        var kpsewhich = TexLocator.LocateTool("kpsewhich", texDirectory)
            ?? throw new RadixFailureException(RadixErrorCode.TexUnavailable, "The kpsewhich tool could not be found.");

        var tags = languageTags.Distinct(StringComparer.Ordinal).ToArray();
        var checks = new List<(string Tag, string BabelName, string PatternFile)>();
        foreach (var tag in tags)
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

            var cacheKey = kpsewhich + "\n" + info.PatternFile;
            if (AvailablePatterns.ContainsKey(cacheKey))
            {
                continue;
            }

            checks.Add((tag, info.BabelName, info.PatternFile));
        }

        if (checks.Count == 0)
        {
            return;
        }

        var failures = new ConcurrentBag<RadixFailureException>();
        await Parallel.ForEachAsync(
            checks,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Max(1, maxConcurrency),
                CancellationToken = cancellationToken
            },
            async (check, token) =>
            {
                if (!await FileExistsAsync(kpsewhich, check.PatternFile, token).ConfigureAwait(false))
                {
                    failures.Add(new RadixFailureException(
                        RadixErrorCode.LanguageUnavailable,
                        $"Hyphenation patterns for '{check.BabelName}' are not installed."));
                    return;
                }

                AvailablePatterns.TryAdd(kpsewhich + "\n" + check.PatternFile, 0);
            }).ConfigureAwait(false);

        if (!failures.IsEmpty)
        {
            throw failures.First();
        }
    }

    private static async Task<bool> FileExistsAsync(string kpsewhich, string fileName, CancellationToken cancellationToken)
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
        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            process.Kill(entireProcessTree: true);
            throw new RadixFailureException(RadixErrorCode.Timeout, "The language availability check timed out.");
        }

        var output = await outputTask.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return process.ExitCode == 0 && !string.IsNullOrWhiteSpace(output);
    }
}
