using System.Text.Json.Serialization;

namespace Radix.Jobs;

/// <summary>Durable job state stored by the processor.</summary>
internal sealed class JobRecord
{
    public string JobId { get; set; } = string.Empty;

    public JobState State { get; set; }

    public string TemplateBlob { get; set; } = string.Empty;

    public string? ParseHash { get; set; }

    public string ValuesBlob { get; set; } = string.Empty;

    public string? FilledBlob { get; set; }

    public string? MapBlob { get; set; }

    public string? PdfBlob { get; set; }

    public string? SignedBlob { get; set; }

    public string? DetachedBlob { get; set; }

    public string? SignerName { get; set; }

    public string? TimestampClientName { get; set; }

    public string? RevocationSourceName { get; set; }

    public string? CertificateThumbprint { get; set; }

    public PadesProfile Profile { get; set; }

    public bool Detached { get; set; }

    public string? Reason { get; set; }

    public string? Location { get; set; }

    public SignatureAppearance? Appearance { get; set; }

    public string DefaultLanguage { get; set; } = "en";

    public TexEngine Engine { get; set; }

    public bool UseLatexmk { get; set; }

    public bool RequireEmbeddedFonts { get; set; }

    public string? TexDirectory { get; set; }

    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(2);

    public List<string> Languages { get; set; } = [];

    public int Attempts { get; set; }

    public RadixError? Error { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    [JsonIgnore]
    public bool IsTerminal => State is JobState.Completed or JobState.Failed;
}
