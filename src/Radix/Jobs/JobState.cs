namespace Radix;

/// <summary>The durable state of a document job.</summary>
public enum JobState
{
    /// <summary>The job has been accepted and is waiting to be parsed.</summary>
    Accepted,

    /// <summary>The template has been parsed.</summary>
    Parsed,

    /// <summary>The template has been filled.</summary>
    Filled,

    /// <summary>The document has been compiled.</summary>
    Compiled,

    /// <summary>The document is waiting for its signer to be registered.</summary>
    AwaitingSigner,

    /// <summary>The signed PDF is available.</summary>
    Completed,

    /// <summary>The job failed.</summary>
    Failed,

    /// <summary>The caller acknowledged the result.</summary>
    Acknowledged
}
