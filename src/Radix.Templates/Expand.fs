namespace Radix.Templates

open System
open System.Collections.Generic
open System.Globalization
open System.Text
open Radix

/// <summary>Expands a parsed template with supplied field values.</summary>
module internal Expand =
    let private utf8 = UTF8Encoding(false, true)

    type private Scope =
        { Alias: string
          Value: RadixValue
          Index: int }

    let private fail code message field location =
        raise (RadixFailureException(RadixError(code, message, Field = field, Location = Nullable location)))

    let private resolve (values: IReadOnlyDictionary<string, RadixValue>) (scopes: Scope list) (name: string) =
        let parts = name.Split('.')
        let rec fromScopes scopes =
            match scopes with
            | [] ->
                match values.TryGetValue parts[0] with
                | true, value -> Some value
                | _ -> None
            | scope :: rest ->
                if scope.Alias = parts[0] then
                    Some scope.Value
                else
                    fromScopes rest

        match fromScopes scopes with
        | None -> None
        | Some root ->
            let mutable current = root
            let mutable index = 1
            let mutable missing = false
            while not missing && index < parts.Length do
                match current.Kind with
                | RadixValueKind.Record ->
                    match current.GetRecord().TryGetValue parts[index] with
                    | true, value -> current <- value
                    | _ -> missing <- true
                | _ -> missing <- true
                index <- index + 1
            if missing then None else Some current

    let private isPresent (value: RadixValue option) =
        match value with
        | None -> false
        | Some value ->
            match value.Kind with
            | RadixValueKind.Null -> false
            | RadixValueKind.Text -> value.GetUtf8().Length > 0
            | RadixValueKind.Boolean -> value.GetBoolean()
            | RadixValueKind.List -> value.GetList().Length > 0
            | RadixValueKind.Record -> value.GetRecord().Count > 0
            | _ -> true

    let private formatValue (value: RadixValue) (declaration: PlaceholderSchema option) (defaultLanguage: string) field location maxFieldBytes =
        let language =
            match declaration with
            | Some declaration ->
                match declaration.Language with
                | null -> defaultLanguage
                | language -> language
            | _ -> defaultLanguage
        let culture = Languages.Culture language
        let text =
            match value.Kind with
            | RadixValueKind.Null -> ""
            | RadixValueKind.Text -> Escape.Text(value.GetUtf8().Span, field, maxFieldBytes)
            | RadixValueKind.Number -> value.GetNumber().ToString(culture)
            | RadixValueKind.Date -> value.GetDate().ToString("d", culture)
            | RadixValueKind.Boolean -> if value.GetBoolean() then "true" else "false"
            | RadixValueKind.List -> fail RadixErrorCode.InvalidValue "A list cannot be inserted directly." field location
            | RadixValueKind.Record -> fail RadixErrorCode.InvalidValue "A record cannot be inserted directly." field location
            | _ -> fail RadixErrorCode.InvalidValue "The value kind is unknown." field location

        match declaration with
        | Some declaration when declaration.MaxLength.HasValue && Escape.CountScalars(value.ToString()) > declaration.MaxLength.Value ->
            fail RadixErrorCode.InvalidValue $"The value of '{field}' exceeds its maximum length." field location
        | _ -> ()

        match declaration with
        | Some declaration when declaration.Type.HasValue ->
            let expected = declaration.Type.Value
            let compatible =
                match expected, value.Kind with
                | FieldType.Text, RadixValueKind.Text -> true
                | FieldType.Number, RadixValueKind.Number -> true
                | FieldType.Number, RadixValueKind.Text -> true
                | FieldType.Date, RadixValueKind.Date -> true
                | FieldType.Date, RadixValueKind.Text -> true
                | FieldType.Boolean, RadixValueKind.Boolean -> true
                | FieldType.List, RadixValueKind.List -> true
                | FieldType.Record, RadixValueKind.Record -> true
                | _, RadixValueKind.Null -> true
                | _ -> false
            if not compatible then
                fail RadixErrorCode.InvalidValue $"The value of '{field}' does not match its declared type." field location
        | _ -> ()

        text

    let private conditionMatches (value: RadixValue option) (expected: string option) =
        match expected with
        | None -> isPresent value
        | Some expected ->
            match value with
            | Some value when value.Kind <> RadixValueKind.Null ->
                String.Equals(value.ToString(), expected, StringComparison.Ordinal)
            | _ -> false

    /// <summary>Expands the template and returns UTF-8 LaTeX with a source map.</summary>
    let Run
        (
            template: ParsedTemplate,
            values: IReadOnlyDictionary<string, RadixValue>,
            defaultLanguage: string,
            maxExpandedBytes: int,
            maxFieldBytes: int,
            maxIterations: int
        ) =
        let declarations =
            template.Schema.Placeholders
            |> Seq.map (fun field -> field.Name, field)
            |> readOnlyDict

        for field in template.Schema.Placeholders do
            if field.Required then
                match resolve values [] field.Name with
                | Some value when value.Kind <> RadixValueKind.Null -> ()
                | _ ->
                    fail RadixErrorCode.MissingValue $"The required field '{field.Name}' has no value." field.Name field.Location

        for pair in values do
            let root = pair.Key.Split('.')[0]
            let known =
                template.Schema.Placeholders
                |> Seq.exists (fun field -> field.Name = pair.Key || field.Name.StartsWith(pair.Key + ".", StringComparison.Ordinal) || field.Name.Split('.')[0] = root && pair.Key = root)
            if not known then
                fail RadixErrorCode.InvalidValue $"The field '{pair.Key}' is not declared by the template." pair.Key (SourceLocation(1, 1, 0))

        let output = StringBuilder()
        let lineMap = ResizeArray<SourceLocation>()
        let mutable atLineStart = true
        let mutable iterations = 0
        let mutable expandedBytes = 0

        let append (text: string) (origin: SourceLocation) =
            let bytes = utf8.GetByteCount text
            expandedBytes <- expandedBytes + bytes
            if expandedBytes > maxExpandedBytes then
                raise (RadixFailureException(RadixError(RadixErrorCode.ResourceLimit, "The expanded template exceeds the maximum size.")))

            for character in text do
                if atLineStart then
                    lineMap.Add origin
                    atLineStart <- false

                output.Append character |> ignore
                if character = '\n' then
                    atLineStart <- true

        let appendLiteral (text: string) (location: SourceLocation) =
            let mutable line = location.Line
            let mutable column = location.Column
            let mutable index = 0
            while index < text.Length do
                let start = index
                let startColumn = column
                while index < text.Length && text[index] <> '\n' do
                    index <- index + 1
                    column <- column + 1

                if index < text.Length then
                    append (text.Substring(start, index - start + 1)) (SourceLocation(line, startColumn, 0))
                    line <- line + 1
                    column <- 1
                    index <- index + 1
                else if index > start then
                    append (text.Substring(start, index - start)) (SourceLocation(line, startColumn, 0))

        let rec render nodes scopes =
            for node in nodes do
                match node with
                | Literal(text, location) -> appendLiteral (utf8.GetString text) location
                | Field(name, location) ->
                    match resolve values scopes name with
                    | None ->
                        let declaration =
                            match declarations.TryGetValue name with
                            | true, declaration -> Some declaration
                            | _ -> None
                        match declaration with
                        | Some declaration when declaration.Required ->
                            fail RadixErrorCode.MissingValue $"The required field '{name}' has no value." name location
                        | _ -> ()
                    | Some value when value.Kind = RadixValueKind.Null ->
                        let declaration =
                            match declarations.TryGetValue name with
                            | true, declaration -> Some declaration
                            | _ -> None
                        match declaration with
                        | Some declaration when declaration.Required ->
                            fail RadixErrorCode.MissingValue $"The required field '{name}' has no value." name location
                        | _ -> ()
                    | Some value ->
                        let declaration =
                            match declarations.TryGetValue name with
                            | true, declaration -> Some declaration
                            | _ -> None
                        append (formatValue value declaration defaultLanguage name location maxFieldBytes) location
                | Index(alias, location) ->
                    match scopes |> List.tryFind (fun scope -> scope.Alias = alias) with
                    | Some scope -> append (scope.Index.ToString(CultureInfo.InvariantCulture)) location
                    | None -> fail RadixErrorCode.TemplateParse $"The index alias '{alias}' is not in scope." alias location
                | Repeat(collection, alias, body, location) ->
                    match resolve values scopes collection with
                    | None -> ()
                    | Some value when value.Kind = RadixValueKind.Null -> ()
                    | Some value when value.Kind = RadixValueKind.List ->
                        let items = value.GetList()
                        iterations <- iterations + items.Length
                        if iterations > maxIterations then
                            fail RadixErrorCode.ResourceLimit "The template exceeds the maximum number of repeated expansions." collection location
                        for index in 0 .. items.Length - 1 do
                            render body ({ Alias = alias; Value = items[index]; Index = index + 1 } :: scopes)
                    | Some _ -> fail RadixErrorCode.InvalidValue $"The field '{collection}' must be a list." collection location
                | Conditional(name, expected, whenTrue, whenFalse, _) ->
                    let value = resolve values scopes name
                    if conditionMatches value expected then
                        render whenTrue scopes
                    else
                        render whenFalse scopes

        render template.Nodes []
        if output.Length > 0 && lineMap.Count = 0 then
            lineMap.Add(SourceLocation(1, 1, 0))

        { Source = utf8.GetBytes(output.ToString())
          LineMap = lineMap.ToArray() }
