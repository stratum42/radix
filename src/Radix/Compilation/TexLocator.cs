using System.Runtime.InteropServices;

namespace Radix.Compilation;

/// <summary>Locates a TeX engine executable.</summary>
internal static class TexLocator
{
    private static readonly Dictionary<TexEngine, string> EngineNames = new()
    {
        [TexEngine.XeLaTeX] = "xelatex",
        [TexEngine.LuaLaTeX] = "lualatex"
    };

    internal static string Locate(TexEngine engine, string? texDirectory)
    {
        var executable = EngineNames[engine] + (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? ".exe" : string.Empty);
        foreach (var directory in CandidateDirectories(texDirectory))
        {
            var path = Path.Combine(directory, executable);
            if (File.Exists(path))
            {
                return path;
            }
        }

        throw new RadixFailureException(
            RadixErrorCode.TexUnavailable,
            $"The {EngineNames[engine]} executable could not be found.");
    }

    internal static string? LocateTool(string name, string? texDirectory)
    {
        var executable = name + (RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? ".exe" : string.Empty);
        foreach (var directory in CandidateDirectories(texDirectory))
        {
            var path = Path.Combine(directory, executable);
            if (File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    private static IEnumerable<string> CandidateDirectories(string? texDirectory)
    {
        if (!string.IsNullOrWhiteSpace(texDirectory))
        {
            yield return texDirectory;
            yield return Path.Combine(texDirectory, "bin");
            yield break;
        }

        foreach (var variable in new[] { "RADIX_TEX_DIR", "TEXDIR" })
        {
            var value = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrWhiteSpace(value))
            {
                yield return value;
                yield return Path.Combine(value, "bin");
            }
        }

        var path = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(path))
        {
            foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                yield return directory;
            }
        }

        foreach (var directory in DefaultDirectories())
        {
            yield return directory;
        }
    }

    private static readonly (OSPlatform Platform, Func<IEnumerable<string>> Directories)[] PlatformDirectories =
    [
        (OSPlatform.Windows, WindowsDirectories),
        (OSPlatform.OSX, static () =>
        [
            "/Library/TeX/texbin",
            "/usr/local/texlive/2025/bin/universal-darwin"
        ]),
        (OSPlatform.Linux, static () =>
        [
            "/usr/bin",
            "/usr/local/bin"
        ])
    ];

    private static IEnumerable<string> DefaultDirectories()
    {
        foreach (var entry in PlatformDirectories)
        {
            if (RuntimeInformation.IsOSPlatform(entry.Platform))
            {
                return entry.Directories();
            }
        }

        return PlatformDirectories[^1].Directories();
    }

    private static IEnumerable<string> WindowsDirectories()
    {
        yield return @"C:\texlive\2025\bin\windows";
        yield return @"C:\texlive\2024\bin\windows";
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        yield return Path.Combine(local, "Programs", "MiKTeX", "miktex", "bin", "x64");
    }
}
