using Radix.Compilation;

namespace Radix;

/// <summary>Configures TeX compilation for a processor or a single request.</summary>
public sealed record CompilationOptions
{
    /// <summary>Explicit TeX distribution directory, or <see langword="null"/> to detect it.</summary>
    public string? TexDirectory { get; init; }

    /// <summary>The engine used for compilation.</summary>
    public TexEngine Engine { get; init; } = TexEngine.XeLaTeX;

    /// <summary>Whether latexmk drives repeated compilation passes.</summary>
    public bool UseLatexmk { get; init; }

    /// <summary>Maximum duration of one compilation.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Default document language tag.</summary>
    public string DefaultLanguage { get; init; } = "en";

    /// <summary>Whether the compiled PDF must embed every font it uses.</summary>
    public bool RequireEmbeddedFonts { get; init; }

    /// <summary>Validates the compilation options.</summary>
    public void Validate()
    {
        if (Timeout <= TimeSpan.Zero)
        {
            throw new RadixFailureException(RadixErrorCode.Configuration, "The compilation timeout must be positive.");
        }

        if (!FSharpOption.TryGet(Radix.Templates.Languages.Normalize(DefaultLanguage), out _))
        {
            throw new RadixFailureException(RadixErrorCode.Configuration, $"The language tag '{DefaultLanguage}' is not supported.");
        }
    }
}
