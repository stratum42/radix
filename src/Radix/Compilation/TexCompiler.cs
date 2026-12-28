using System.Diagnostics;
using System.Text;

namespace Radix.Compilation;

/// <summary>Compiles filled LaTeX in an isolated temporary directory.</summary>
internal sealed class TexCompiler
{
    private readonly string _workRoot;
    private readonly int _maxPdfBytes;
    private readonly int _maxLogBytes;
    private readonly SemaphoreSlim _compilationSlots;
    private readonly int _maxConcurrentCompilations;

    internal TexCompiler(string workRoot, int maxPdfBytes, int maxLogBytes, int maxConcurrentCompilations)
    {
        _workRoot = workRoot;
        _maxPdfBytes = maxPdfBytes;
        _maxLogBytes = maxLogBytes;
        _maxConcurrentCompilations = maxConcurrentCompilations;
        _compilationSlots = new SemaphoreSlim(maxConcurrentCompilations, maxConcurrentCompilations);
        Directory.CreateDirectory(_workRoot);
    }

    internal static void Cleanup(string workRoot)
    {
        if (!Directory.Exists(workRoot))
        {
            return;
        }

        foreach (var directory in Directory.EnumerateDirectories(workRoot))
        {
            TryDelete(directory);
        }
    }

    internal async Task<CompilationOutput> CompileAsync(
        byte[] source,
        IReadOnlyDictionary<string, byte[]> assets,
        IReadOnlyList<string> languages,
        CompilationOptions options,
        ReadOnlyMemory<SourceLocation> lineMap,
        IReadOnlyDictionary<string, byte[]>? auxiliary,
        CancellationToken cancellationToken)
    {
        await _compilationSlots.WaitAsync(cancellationToken).ConfigureAwait(false);
        var workDirectory = Path.Combine(_workRoot, Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(workDirectory);
            await LanguagePreflight.EnsureAvailableAsync(languages, options.TexDirectory, _maxConcurrentCompilations, cancellationToken).ConfigureAwait(false);
            if (auxiliary is not null)
            {
                foreach (var file in auxiliary)
                {
                    if (file.Key.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || file.Key.Contains("..", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    await File.WriteAllBytesAsync(Path.Combine(workDirectory, file.Key), file.Value, cancellationToken).ConfigureAwait(false);
                }
            }

            await File.WriteAllBytesAsync(Path.Combine(workDirectory, "main.tex"), source, cancellationToken).ConfigureAwait(false);
            foreach (var asset in assets)
            {
                var destination = Path.GetFullPath(Path.Combine(workDirectory, asset.Key));
                if (!destination.StartsWith(workDirectory, StringComparison.Ordinal))
                {
                    throw new RadixFailureException(RadixErrorCode.TemplateInput, "A template asset path is outside the working directory.");
                }

                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                await File.WriteAllBytesAsync(destination, asset.Value, cancellationToken).ConfigureAwait(false);
            }

            var executable = options.UseLatexmk
                ? TexLocator.LocateTool("latexmk", options.TexDirectory)
                    ?? throw new RadixFailureException(RadixErrorCode.TexUnavailable, "The latexmk tool could not be found.")
                : TexLocator.Locate(options.Engine, options.TexDirectory);

            var passes = options.UseLatexmk ? 1 : 2;
            string log = string.Empty;
            string output = string.Empty;
            for (var pass = 0; pass < passes; pass++)
            {
                (output, log) = await RunAsync(executable, workDirectory, options, lineMap, cancellationToken).ConfigureAwait(false);
            }

            var pdfPath = Path.Combine(workDirectory, "main.pdf");
            if (!File.Exists(pdfPath))
            {
                throw new RadixFailureException(LogAnalyzer.Analyze(log, output, _maxLogBytes, lineMap.Span));
            }

            var pdf = await File.ReadAllBytesAsync(pdfPath, cancellationToken).ConfigureAwait(false);
            if (pdf.Length > _maxPdfBytes)
            {
                throw new RadixFailureException(RadixErrorCode.ResourceLimit, "The compiled PDF exceeds the maximum size.");
            }

            if (log.Contains("Missing character:", StringComparison.Ordinal) ||
                log.Contains("Undefined control sequence", StringComparison.Ordinal))
            {
                throw new RadixFailureException(LogAnalyzer.Analyze(log, output, _maxLogBytes, lineMap.Span));
            }

            return new CompilationOutput(pdf, ReadAuxiliary(workDirectory));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (RadixFailureException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new RadixFailureException(new RadixError(RadixErrorCode.Compilation, "The compilation working directory could not be prepared.", IsTransient: true));
        }
        finally
        {
            TryDelete(workDirectory);
            _compilationSlots.Release();
        }
    }

    private async Task<(string Output, string Log)> RunAsync(string executable, string workDirectory, CompilationOptions options, ReadOnlyMemory<SourceLocation> lineMap, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.Timeout);

        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = workDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        if (options.UseLatexmk)
        {
            startInfo.ArgumentList.Add(options.Engine == TexEngine.LuaLaTeX ? "-lualatex" : "-xelatex");
            startInfo.ArgumentList.Add("-interaction=nonstopmode");
            startInfo.ArgumentList.Add("-halt-on-error");
            startInfo.ArgumentList.Add("-no-shell-escape");
            startInfo.ArgumentList.Add("-file-line-error");
            startInfo.ArgumentList.Add("main.tex");
        }
        else
        {
            startInfo.ArgumentList.Add("-interaction=nonstopmode");
            startInfo.ArgumentList.Add("-halt-on-error");
            startInfo.ArgumentList.Add("-no-shell-escape");
            startInfo.ArgumentList.Add("-file-line-error");
            startInfo.ArgumentList.Add("main.tex");
        }

        startInfo.Environment["openin_any"] = "p";
        startInfo.Environment["openout_any"] = "p";
        startInfo.Environment["shell_escape"] = "f";
        startInfo.Environment["TEXMFOUTPUT"] = workDirectory;

        using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        if (!process.Start())
        {
            throw new RadixFailureException(RadixErrorCode.Compilation, "The TeX engine could not be started.");
        }

        var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new RadixFailureException(RadixErrorCode.Timeout, "The TeX compilation timed out.");
        }

        var output = await stdout.ConfigureAwait(false) + await stderr.ConfigureAwait(false);
        var logPath = Path.Combine(workDirectory, "main.log");
        var log = File.Exists(logPath)
            ? await ReadLogAsync(logPath, cancellationToken).ConfigureAwait(false)
            : string.Empty;

        if (process.ExitCode != 0 && !File.Exists(Path.Combine(workDirectory, "main.pdf")))
        {
            throw new RadixFailureException(LogAnalyzer.Analyze(log, output, _maxLogBytes, lineMap.Span));
        }

        return (output, log);
    }

    private async Task<string> ReadLogAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        if (stream.Length <= _maxLogBytes)
        {
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        }

        stream.Seek(-_maxLogBytes, SeekOrigin.End);
        using var tail = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
        return await tail.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }

    private static Dictionary<string, byte[]> ReadAuxiliary(string workDirectory)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var extension in new[] { ".aux", ".toc", ".out", ".lof", ".lot" })
        {
            var path = Path.Combine(workDirectory, "main" + extension);
            if (File.Exists(path))
            {
                files["main" + extension] = File.ReadAllBytes(path);
            }
        }

        return files;
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static void TryDelete(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
