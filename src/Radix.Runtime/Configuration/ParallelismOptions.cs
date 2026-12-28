namespace Radix;

/// <summary>Configures the dedicated workers used by each pipeline stage.</summary>
public sealed record ParallelismOptions
{
    /// <summary>Number of template parsing workers.</summary>
    public int ParseWorkers { get; init; } = 2;

    /// <summary>Number of template expansion workers.</summary>
    public int FillWorkers { get; init; } = 2;

    /// <summary>Number of compilation workers.</summary>
    public int CompileWorkers { get; init; } = 2;

    /// <summary>Number of signing workers.</summary>
    public int SignWorkers { get; init; } = 2;

    /// <summary>Number of workers used to partition field and batch data.</summary>
    public int DataWorkers { get; init; } = 2;

    /// <summary>Number of dedicated storage workers.</summary>
    public int StorageWorkers { get; init; } = 2;

    /// <summary>Capacity of each bounded stage queue.</summary>
    public int QueueCapacity { get; init; } = 32;

    /// <summary>Maximum number of simultaneous TeX compilations.</summary>
    public int MaxConcurrentCompilations { get; init; } = 2;

    /// <summary>Validates the configured worker counts.</summary>
    public void Validate()
    {
        if (ParseWorkers <= 0 ||
            FillWorkers <= 0 ||
            CompileWorkers <= 0 ||
            SignWorkers <= 0 ||
            DataWorkers <= 0 ||
            StorageWorkers <= 0 ||
            QueueCapacity <= 0 ||
            MaxConcurrentCompilations <= 0)
        {
            throw new RadixFailureException(RadixErrorCode.Configuration, "Every worker count and queue capacity must be positive.");
        }

        if (MaxConcurrentCompilations > CompileWorkers)
        {
            throw new RadixFailureException(
                RadixErrorCode.Configuration,
                "The compilation concurrency limit cannot exceed the number of compilation workers.");
        }
    }
}
