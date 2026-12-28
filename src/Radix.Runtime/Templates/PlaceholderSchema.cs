namespace Radix;

/// <summary>Describes one placeholder extracted from a template.</summary>
/// <param name="Name">The field name.</param>
/// <param name="Type">The declared type hint, when present.</param>
/// <param name="MaxLength">The declared maximum length in Unicode scalar values, when present.</param>
/// <param name="Language">The declared language tag, when present.</param>
/// <param name="Required">Whether a value must be supplied.</param>
/// <param name="Location">The declaration or first use in the template.</param>
public sealed record PlaceholderSchema(
    string Name,
    FieldType? Type,
    int? MaxLength,
    string? Language,
    bool Required,
    SourceLocation Location);

/// <summary>The placeholders and languages declared by a template.</summary>
/// <param name="Placeholders">The extracted placeholders, ordered by name.</param>
/// <param name="Languages">The language tags referenced by the template.</param>
public sealed record TemplateSchema(
    IReadOnlyList<PlaceholderSchema> Placeholders,
    IReadOnlyList<string> Languages);
