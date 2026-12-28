namespace Radix.Templates

open System.Collections.Generic
open Radix

/// <summary>Parses templates and expands them with supplied values.</summary>
type TemplateEngine =
    /// <summary>Parses a UTF-8 template.</summary>
    static member Parse(source: byte array, maxNestingDepth: int) = Parser.Parse(source, maxNestingDepth)

    /// <summary>Returns the UTF-8 byte offset of the first real \begin{document}, or -1.</summary>
    static member FindDocumentBegin(source: byte array) = Parser.FindDocumentBegin(source)

    /// <summary>Returns the schema of a parsed template.</summary>
    static member Inspect(template: ParsedTemplate) = template.Schema

    /// <summary>Expands a parsed template and records the template line of each generated line.</summary>
    static member Fill
        (
            template: ParsedTemplate,
            values: IReadOnlyDictionary<string, RadixValue>,
            defaultLanguage: string,
            maxExpandedBytes: int,
            maxFieldBytes: int,
            maxIterations: int
        ) =
        Expand.Run(template, values, defaultLanguage, maxExpandedBytes, maxFieldBytes, maxIterations)
