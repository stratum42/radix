namespace Radix;

/// <summary>A point-in-time view of a stored job.</summary>
/// <param name="JobId">The job identifier.</param>
/// <param name="State">The current job state.</param>
/// <param name="Error">The failure, when the job failed.</param>
/// <param name="CreatedAt">The time the job was accepted.</param>
/// <param name="UpdatedAt">The time the job was last updated.</param>
public sealed record JobSnapshot(
    string JobId,
    JobState State,
    RadixError? Error,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);
