namespace Radix;

/// <summary>Configures a Radix processor.</summary>
public sealed class RadixConfiguration
{
    /// <summary>Directory used for durable storage.</summary>
    public string DataDirectory { get; init; } = Path.Combine(Environment.CurrentDirectory, ".radix");

    /// <summary>Optional 32-byte storage encryption key. When omitted, Radix creates <c>storage.key</c> in the data directory. A supplied key is not written to disk.</summary>
    public ReadOnlyMemory<byte>? StorageKey { get; init; }

    /// <summary>Resource limits.</summary>
    public RadixLimits Limits { get; init; } = new();

    /// <summary>Worker configuration.</summary>
    public ParallelismOptions Parallelism { get; init; } = new();

    /// <summary>Default compilation options.</summary>
    public CompilationOptions Compilation { get; init; } = new();

    /// <summary>Default signature verification options.</summary>
    public VerificationOptions Verification { get; init; } = new();

    /// <summary>Maximum number of attempts for a transient failure.</summary>
    public int MaxTransientAttempts { get; init; } = 3;

    /// <summary>Validates the processor configuration.</summary>
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(DataDirectory))
        {
            throw new RadixFailureException(RadixErrorCode.Configuration, "The data directory is required.");
        }

        if (MaxTransientAttempts <= 0)
        {
            throw new RadixFailureException(RadixErrorCode.Configuration, "The transient attempt limit must be positive.");
        }

        Limits.Validate();
        Parallelism.Validate();
        Compilation.Validate();
    }
}
