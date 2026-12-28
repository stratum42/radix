namespace Radix.Templates

open System
open System.Collections.Generic
open System.Text
open Radix
open Radix.Runtime.Text

/// <summary>Parses Radix template markers from UTF-8 LaTeX source.</summary>
module Parser =
    let private utf8 = UTF8Encoding(false, true)

    let private fail location message =
        raise (RadixFailureException(RadixError(RadixErrorCode.TemplateParse, message, Location = Nullable location)))

    let private isLetter (value: byte) =
        (value >= byte 'A' && value <= byte 'Z') || (value >= byte 'a' && value <= byte 'z')

    let private isNameStart (value: byte) = isLetter value

    let private isNamePart (value: byte) =
        isLetter value || (value >= byte '0' && value <= byte '9') || value = byte '_' || value = byte '-'

    type private Cursor(source: byte array) =
        let mutable offset = 0
        let mutable line = 1
        let mutable column = 1

        member _.Offset = offset
        member _.Length = source.Length
        member _.Source = source
        member _.Location = SourceLocation(line, column, offset)

        member _.Peek(distance: int) =
            let index = offset + distance
            if index < source.Length then source[index] else 0uy

        member _.Advance() =
            if offset < source.Length then
                let value = source[offset]
                offset <- offset + 1
                if value = byte '\n' then
                    line <- line + 1
                    column <- 1
                else
                    column <- column + 1

        member this.SkipWhitespace() =
            while offset < source.Length && (source[offset] = byte ' ' || source[offset] = byte '\t' || source[offset] = byte '\r' || source[offset] = byte '\n') do
                this.Advance()

    let private readGroup (cursor: Cursor) =
        cursor.SkipWhitespace()
        if cursor.Offset >= cursor.Length || cursor.Peek 0 <> byte '{' then
            fail cursor.Location "A Radix command requires a braced argument."

        let start = cursor.Location
        cursor.Advance()
        let content = ResizeArray<byte>()
        let mutable depth = 1
        while depth > 0 do
            if cursor.Offset >= cursor.Length then
                fail start "A Radix argument is not closed."

            let value = cursor.Peek 0
            if value = byte '\\' && cursor.Offset + 1 < cursor.Length then
                content.Add value
                cursor.Advance()
                content.Add(cursor.Peek 0)
                cursor.Advance()
            elif value = byte '{' then
                depth <- depth + 1
                content.Add value
                cursor.Advance()
            elif value = byte '}' then
                depth <- depth - 1
                if depth > 0 then
                    content.Add value
                cursor.Advance()
            else
                content.Add value
                cursor.Advance()

        try
            utf8.GetString(content.ToArray()).Trim()
        with :? DecoderFallbackException ->
            fail start "A Radix argument is not valid UTF-8."

    let private validateName location (name: string) =
        if String.IsNullOrEmpty name then
            fail location "A field name cannot be empty."

        let bytes = Encoding.ASCII.GetBytes name
        if bytes.Length <> name.Length || not (isNameStart bytes[0]) then
            fail location $"The field name '{name}' is invalid."

        let mutable index = 1
        let mutable expectStart = false
        while index < bytes.Length do
            let value = bytes[index]
            if value = byte '.' then
                if expectStart || index = bytes.Length - 1 then
                    fail location $"The field name '{name}' is invalid."
                expectStart <- true
            elif expectStart then
                if not (isNameStart value) then
                    fail location $"The field name '{name}' is invalid."
                expectStart <- false
            elif not (isNamePart value) then
                fail location $"The field name '{name}' is invalid."
            index <- index + 1

        name

    let private parseDeclaration location (options: string) =
        let mutable fieldType = Nullable<FieldType>()
        let mutable maxLength = Nullable<int>()
        let mutable language = null
        let mutable required = true
        if not (String.IsNullOrWhiteSpace options) then
            for part in options.Split(',', StringSplitOptions.RemoveEmptyEntries ||| StringSplitOptions.TrimEntries) do
                let separator = part.IndexOf '='
                if separator <= 0 || separator = part.Length - 1 then
                    fail location $"The declaration option '{part}' is invalid."

                let key = part.Substring(0, separator).Trim().ToLowerInvariant()
                let value = part.Substring(separator + 1).Trim()
                match key with
                | "type" ->
                    fieldType <-
                        match value.ToLowerInvariant() with
                        | "text" -> Nullable FieldType.Text
                        | "number" -> Nullable FieldType.Number
                        | "date" -> Nullable FieldType.Date
                        | "boolean" -> Nullable FieldType.Boolean
                        | "list" -> Nullable FieldType.List
                        | "record" -> Nullable FieldType.Record
                        | _ -> fail location $"The field type '{value}' is not supported."
                | "max" ->
                    match Int32.TryParse value with
                    | true, parsed when parsed > 0 -> maxLength <- Nullable parsed
                    | _ -> fail location "The maximum length must be a positive integer."
                | "lang" ->
                    match Languages.Normalize value with
                    | Some normalized -> language <- normalized
                    | None -> fail location $"The language tag '{value}' is not supported."
                | "required" ->
                    match value.ToLowerInvariant() with
                    | "true" -> required <- true
                    | "false" -> required <- false
                    | _ -> fail location "The required option must be true or false."
                | _ -> fail location $"The declaration option '{key}' is not recognized."

        fieldType, maxLength, language, required

    let private mergeDeclaration (existing: PlaceholderSchema) (incoming: PlaceholderSchema) =
        let conflict message =
            raise (RadixFailureException(RadixError(RadixErrorCode.TemplateParse, message, Field = existing.Name, Location = Nullable incoming.Location)))

        let chooseText left right =
            match left, right with
            | null, null -> null
            | null, value -> value
            | value, null -> value
            | value, other when value <> other -> conflict $"The field '{existing.Name}' has conflicting declarations."
            | value, _ -> value

        if existing.Type.HasValue && incoming.Type.HasValue && existing.Type.Value <> incoming.Type.Value then
            conflict $"The field '{existing.Name}' has conflicting declarations."

        if existing.MaxLength.HasValue && incoming.MaxLength.HasValue && existing.MaxLength.Value <> incoming.MaxLength.Value then
            conflict $"The field '{existing.Name}' has conflicting declarations."

        let fieldType = if existing.Type.HasValue then existing.Type else incoming.Type
        let maxLength = if existing.MaxLength.HasValue then existing.MaxLength else incoming.MaxLength
        PlaceholderSchema(
            existing.Name,
            fieldType,
            maxLength,
            chooseText existing.Language incoming.Language,
            existing.Required && incoming.Required,
            existing.Location)

    let private noteUse (fields: Dictionary<string, PlaceholderSchema>) (locals: string list) (name: string) location =
        let root = name.Split('.').[0]
        if List.contains root locals then
            ()
        else
            match fields.TryGetValue name with
            | true, _ -> ()
            | _ -> fields[name] <- PlaceholderSchema(name, Nullable(), Nullable(), null, true, location)

    let rec private parseNodes (cursor: Cursor) (fields: Dictionary<string, PlaceholderSchema>) (locals: string list) depth maxDepth stop =
        if depth > maxDepth then
            fail cursor.Location "The template exceeds the maximum nesting depth."

        let nodes = ResizeArray<TemplateNode>()
        let literal = ResizeArray<byte>()
        let mutable literalStart = cursor.Location

        let flush () =
            if literal.Count > 0 then
                nodes.Add(Literal(literal.ToArray(), literalStart))
                literal.Clear()

        let mutable finished = false
        let mutable stopCommand = None
        while not finished && cursor.Offset < cursor.Length do
            let value = cursor.Peek 0
            if value = byte '%' then
                if literal.Count = 0 then
                    literalStart <- cursor.Location
                while cursor.Offset < cursor.Length && cursor.Peek 0 <> byte '\n' do
                    literal.Add(cursor.Peek 0)
                    cursor.Advance()
            elif value = byte '\\' then
                let commandStart = cursor.Location
                let mutable backslashes = 0
                let mutable scan = cursor.Offset
                while scan < cursor.Length && cursor.Source[scan] = byte '\\' do
                    backslashes <- backslashes + 1
                    scan <- scan + 1

                if backslashes % 2 = 0 then
                    if literal.Count = 0 then
                        literalStart <- commandStart
                    for _ in 1..backslashes do
                        literal.Add(byte '\\')
                        cursor.Advance()
                else
                    let mutable nameEnd = scan
                    while nameEnd < cursor.Length && isLetter cursor.Source[nameEnd] do
                        nameEnd <- nameEnd + 1

                    let command =
                        if nameEnd > scan then
                            Encoding.ASCII.GetString(cursor.Source, scan, nameEnd - scan)
                        else
                            ""

                    if command.StartsWith("radix", StringComparison.Ordinal) then
                        flush ()
                        for _ in 1..backslashes do
                            cursor.Advance()
                        for _ in 1..command.Length do
                            cursor.Advance()

                        match command with
                        | "radix" ->
                            let name = validateName commandStart (readGroup cursor)
                            noteUse fields locals name commandStart
                            nodes.Add(Field(name, commandStart))
                        | "radixdeclare" ->
                            let name = validateName commandStart (readGroup cursor)
                            let options = readGroup cursor
                            let fieldType, maxLength, language, required = parseDeclaration commandStart options
                            let declaration = PlaceholderSchema(name, fieldType, maxLength, language, required, commandStart)
                            match fields.TryGetValue name with
                            | true, existing -> fields[name] <- mergeDeclaration existing declaration
                            | _ -> fields[name] <- declaration
                        | "radixindex" ->
                            let alias = validateName commandStart (readGroup cursor)
                            nodes.Add(TemplateNode.Index(alias, commandStart))
                        | "radixrepeat" ->
                            let collection = validateName commandStart (readGroup cursor)
                            let alias = validateName commandStart (readGroup cursor)
                            noteUse fields locals collection commandStart
                            let body, _ = parseNodes cursor fields (alias :: locals) (depth + 1) maxDepth (Some "radixendrepeat")
                            nodes.Add(Repeat(collection, alias, body, commandStart))
                        | "radixif" ->
                            let condition = readGroup cursor
                            let name, expected =
                                let separator = condition.IndexOf '='
                                if separator < 0 then
                                    validateName commandStart condition, None
                                else
                                    validateName commandStart (condition.Substring(0, separator).Trim()), Some(condition.Substring(separator + 1).Trim())
                            noteUse fields locals name commandStart
                            let whenTrue, whenFalse, sawElse = parseConditional cursor fields locals (depth + 1) maxDepth
                            if sawElse then
                                nodes.Add(Conditional(name, expected, whenTrue, whenFalse, commandStart))
                            else
                                nodes.Add(Conditional(name, expected, whenTrue, [], commandStart))
                        | "radixendrepeat" | "radixelse" | "radixendif" ->
                            match stop with
                            | Some expected when expected = command || (expected = "radixif" && (command = "radixelse" || command = "radixendif")) ->
                                finished <- true
                                stopCommand <- Some command
                            | _ -> fail commandStart $"The command '\\{command}' has no matching opening command."
                        | _ -> fail commandStart $"The command '\\{command}' is not a recognized Radix command."
                    else
                        if literal.Count = 0 then
                            literalStart <- commandStart
                        for _ in 1..backslashes do
                            literal.Add(byte '\\')
                            cursor.Advance()
                        for _ in 1..command.Length do
                            literal.Add(cursor.Peek 0)
                            cursor.Advance()
            else
                if literal.Count = 0 then
                    literalStart <- cursor.Location
                let next = Utf8Scanner.IndexOfDelimiter(ReadOnlySpan<byte>(cursor.Source, cursor.Offset, cursor.Length - cursor.Offset))
                let count = if next < 0 then cursor.Length - cursor.Offset else max next 1
                for _ in 1..count do
                    literal.Add(cursor.Peek 0)
                    cursor.Advance()

        flush ()
        if stop.IsSome && not finished then
            fail cursor.Location $"The template is missing '\\{stop.Value}'."

        List.ofSeq nodes, stopCommand

    and private parseConditional cursor fields locals depth maxDepth =
        let body, marker = parseNodes cursor fields locals depth maxDepth (Some "radixif")
        match marker with
        | Some "radixendif" -> body, [], false
        | Some "radixelse" ->
            let otherwise, endMarker = parseNodes cursor fields locals depth maxDepth (Some "radixif")
            if endMarker <> Some "radixendif" then
                fail cursor.Location "A conditional is missing '\\radixendif'."
            body, otherwise, true
        | _ -> fail cursor.Location "A conditional is not closed."

    /// <summary>Parses a template and returns its syntax tree and schema.</summary>
    let Parse(source: byte array, maxDepth: int) =
        let invalid = Utf8Scanner.IndexOfInvalidUtf8(source.AsSpan())
        if invalid >= 0 then
            raise (RadixFailureException(RadixError(RadixErrorCode.TemplateInput, "The template is not valid UTF-8.", Location = Nullable(SourceLocation(1, 1, invalid)))))

        let cursor = Cursor source
        let fields = Dictionary<string, PlaceholderSchema>(StringComparer.Ordinal)
        let nodes, _ = parseNodes cursor fields [] 0 maxDepth None
        let placeholders =
            fields.Values
            |> Seq.sortBy (fun field -> field.Name)
            |> Seq.toArray
            :> IReadOnlyList<PlaceholderSchema>
        let languages =
            fields.Values
            |> Seq.choose (fun field -> match field.Language with null -> None | language -> Some language)
            |> Seq.distinct
            |> Seq.sort
            |> Seq.toList
        { Nodes = nodes
          Schema = TemplateSchema(placeholders, languages)
          Languages = languages
          Source = source }
