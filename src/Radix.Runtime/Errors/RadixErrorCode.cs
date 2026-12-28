namespace Radix;

/// <summary>Identifies the category of a failed Radix operation.</summary>
public enum RadixErrorCode
{
    /// <summary>The supplied configuration is invalid.</summary>
    Configuration,

    /// <summary>The template is not valid UTF-8 or cannot be read.</summary>
    TemplateInput,

    /// <summary>The template contains invalid or unrecognized Radix syntax.</summary>
    TemplateParse,

    /// <summary>A required placeholder has no supplied value.</summary>
    MissingValue,

    /// <summary>A supplied value does not satisfy its field declaration.</summary>
    InvalidValue,

    /// <summary>A value contains text that cannot be inserted safely.</summary>
    Injection,

    /// <summary>The TeX distribution or requested engine could not be found.</summary>
    TexUnavailable,

    /// <summary>A declared language is not available in the TeX installation.</summary>
    LanguageUnavailable,

    /// <summary>A required font is missing or does not cover the document text.</summary>
    FontUnavailable,

    /// <summary>The TeX engine failed to produce a PDF.</summary>
    Compilation,

    /// <summary>The PDF could not be signed.</summary>
    Signing,

    /// <summary>The PDF signature could not be verified.</summary>
    Verification,

    /// <summary>A configured size, expansion, concurrency, or storage limit was exceeded.</summary>
    ResourceLimit,

    /// <summary>The durable store could not complete an operation.</summary>
    Storage,

    /// <summary>Stored data failed an integrity check.</summary>
    StorageCorruption,

    /// <summary>The requested job does not exist.</summary>
    JobNotFound,

    /// <summary>The job is not in a state that permits the requested operation.</summary>
    InvalidJobState,

    /// <summary>The job is waiting for a signer, timestamp client, or revocation source.</summary>
    AwaitingSigner,

    /// <summary>The operation was cancelled.</summary>
    Cancelled,

    /// <summary>The operation exceeded its timeout.</summary>
    Timeout,

    /// <summary>An unexpected internal failure occurred.</summary>
    Internal
}
