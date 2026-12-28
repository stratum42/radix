namespace Radix;

/// <summary>Bounds the resources consumed by one Radix processor.</summary>
public sealed record RadixLimits
{
    /// <summary>Maximum template size in bytes.</summary>
    public int MaxTemplateBytes { get; init; } = 2 * 1024 * 1024;

    /// <summary>Maximum compressed archive size in bytes.</summary>
    public int MaxArchiveBytes { get; init; } = 16 * 1024 * 1024;

    /// <summary>Maximum total expanded archive size in bytes.</summary>
    public int MaxArchiveExpandedBytes { get; init; } = 32 * 1024 * 1024;

    /// <summary>Maximum number of archive entries.</summary>
    public int MaxArchiveEntries { get; init; } = 128;

    /// <summary>Maximum permitted archive expansion ratio.</summary>
    public int MaxCompressionRatio { get; init; } = 100;

    /// <summary>Maximum expanded LaTeX size in bytes.</summary>
    public int MaxExpandedBytes { get; init; } = 8 * 1024 * 1024;

    /// <summary>Maximum size of one field value in bytes.</summary>
    public int MaxFieldBytes { get; init; } = 1024 * 1024;

    /// <summary>Maximum combined size of all field values in bytes.</summary>
    public int MaxValuesBytes { get; init; } = 8 * 1024 * 1024;

    /// <summary>Maximum number of supplied field values.</summary>
    public int MaxFields { get; init; } = 10_000;

    /// <summary>Maximum nesting depth of sections and conditionals.</summary>
    public int MaxNestingDepth { get; init; } = 32;

    /// <summary>Maximum number of repeated section expansions.</summary>
    public int MaxIterations { get; init; } = 10_000;

    /// <summary>Maximum PDF size in bytes.</summary>
    public int MaxPdfBytes { get; init; } = 64 * 1024 * 1024;

    /// <summary>Maximum retained compilation log size in bytes.</summary>
    public int MaxLogBytes { get; init; } = 1024 * 1024;

    /// <summary>Maximum durable storage size in bytes.</summary>
    public long MaxStorageBytes { get; init; } = 1024L * 1024 * 1024;

    /// <summary>Maximum bytes held in active memory buffers.</summary>
    public long MaxMemoryBytes { get; init; } = 256L * 1024 * 1024;

    /// <summary>Validates the configured limits.</summary>
    public void Validate()
    {
        if (MaxTemplateBytes <= 0 ||
            MaxArchiveBytes <= 0 ||
            MaxArchiveExpandedBytes <= 0 ||
            MaxArchiveEntries <= 0 ||
            MaxCompressionRatio <= 0 ||
            MaxExpandedBytes <= 0 ||
            MaxFieldBytes <= 0 ||
            MaxValuesBytes <= 0 ||
            MaxFields <= 0 ||
            MaxNestingDepth <= 0 ||
            MaxIterations <= 0 ||
            MaxPdfBytes <= 0 ||
            MaxLogBytes <= 0 ||
            MaxStorageBytes <= 0 ||
            MaxMemoryBytes <= 0)
        {
            throw new RadixFailureException(RadixErrorCode.Configuration, "Every resource limit must be positive.");
        }

        if (MaxFieldBytes > MaxValuesBytes || MaxTemplateBytes > MaxArchiveExpandedBytes)
        {
            throw new RadixFailureException(
                RadixErrorCode.Configuration,
                "Field and template limits must not exceed their corresponding aggregate limits.");
        }
    }
}
