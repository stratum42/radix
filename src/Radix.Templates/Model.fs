namespace Radix.Templates

open Radix

/// <summary>A node in a parsed template.</summary>
type TemplateNode =
    | Literal of text: byte array * location: SourceLocation
    | Field of name: string * location: SourceLocation
    | Index of alias: string * location: SourceLocation
    | Repeat of collection: string * alias: string * body: TemplateNode list * location: SourceLocation
    | Conditional of name: string * expected: string option * whenTrue: TemplateNode list * whenFalse: TemplateNode list * location: SourceLocation

/// <summary>A parsed and validated template.</summary>
type ParsedTemplate =
    { Nodes: TemplateNode list
      Schema: TemplateSchema
      Languages: string list
      Source: byte array }
