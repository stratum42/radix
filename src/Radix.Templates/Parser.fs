namespace Radix.Templates

open System
open System.Collections.Generic
open System.Text
open FParsec
open Radix
open Radix.Runtime.Text

/// <summary>Parses Radix template markers from UTF-8 LaTeX source.</summary>
module Parser =
    let private utf8 = UTF8Encoding(false, true)

    type private Stop =
        | RepeatClose
        | IfClose

    type private State =
        { Text: string
          Fields: Dictionary<string, PlaceholderSchema>
          Locals: string list
          MaxDepth: int }

    type private Parser<'Result> = Parser<'Result, State>

    let private fail location message =
        raise (RadixFailureException(RadixError(RadixErrorCode.TemplateParse, message, Location = Nullable location)))

    let private isLetter value = Char.IsAsciiLetter value

    let private isNameStart value = isLetter value

    let private isNamePart value =
        isLetter value || Char.IsAsciiDigit value || value = '_' || value = '-'

    let private locate (text: string) (index: int) =
        let mutable line = 1
        let mutable column = 1
        let mutable cursor = 0
        let limit = min index text.Length
        while cursor < limit do
            if text[cursor] = '\n' then
                line <- line + 1
                column <- 1
            else
                column <- column + 1
            cursor <- cursor + 1

        SourceLocation(line, column, utf8.GetByteCount(text.AsSpan(0, limit)))

    let private currentLocation : Parser<SourceLocation> =
        getUserState >>= fun state ->
        getPosition |>> fun position -> locate state.Text (int position.Index)

    let private commandName = many1Satisfy Char.IsAsciiLetter

    let private readBraced : Parser<string> =
        fun stream ->
            stream.SkipWhitespace() |> ignore
            if stream.IsEndOfStream || stream.Peek() <> '{' then
                Reply(FatalError, messageError "A Radix command requires a braced argument.")
            else
                stream.Skip()
                let content = StringBuilder()
                let mutable depth = 1
                let mutable closed = true
                while depth > 0 && closed do
                    if stream.IsEndOfStream then
                        closed <- false
                    else
                        let value = stream.Read()
                        if value = '\\' && not stream.IsEndOfStream then
                            content.Append(value).Append(stream.Read()) |> ignore
                        elif value = '{' then
                            depth <- depth + 1
                            content.Append(value) |> ignore
                        elif value = '}' then
                            depth <- depth - 1
                            if depth > 0 then
                                content.Append(value) |> ignore
                        else
                            content.Append(value) |> ignore

                if closed then
                    Reply(content.ToString().Trim())
                else
                    Reply(FatalError, messageError "A Radix argument is not closed.")

    let private validateName location (name: string) =
        if String.IsNullOrEmpty name then
            fail location "A field name cannot be empty."

        if not (isNameStart name[0]) then
            fail location $"The field name '{name}' is invalid."

        let mutable index = 1
        let mutable expectStart = false
        while index < name.Length do
            let value = name[index]
            if value = '.' then
                if expectStart || index = name.Length - 1 then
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
        if not (List.contains root locals) then
            match fields.TryGetValue name with
            | true, _ -> ()
            | _ -> fields[name] <- PlaceholderSchema(name, Nullable(), Nullable(), null, true, location)

    let private skipCount (stream: CharStream<State>) count =
        for _ in 1..count do
            stream.Skip()

    let private readName (text: string) start =
        let mutable nameEnd = start
        while nameEnd < text.Length && isLetter text[nameEnd] do
            nameEnd <- nameEnd + 1
        if nameEnd > start then text.Substring(start, nameEnd - start) else ""

    let private consumeVerbatim (stream: CharStream<State>) (environment: string) start =
        let text = stream.UserState.Text
        let closing = "\\end{" + environment + "}"
        let closeAt = text.IndexOf(closing, int stream.Index, StringComparison.Ordinal)
        if closeAt < 0 then
            let consumed = text.Substring(start)
            stream.Seek(int64 text.Length)
            consumed
        else
            let finish = closeAt + closing.Length
            stream.Seek(int64 finish)
            text.Substring(start, finish - start)

    let private consumeVerb (stream: CharStream<State>) star =
        if star then
            stream.Skip()

        if stream.IsEndOfStream || stream.Peek() = '\n' || stream.Peek() = '\r' then
            "\\verb" + if star then "*" else ""
        else
            let delimiter = stream.Read()
            let builder = StringBuilder()
            builder.Append("\\verb") |> ignore
            if star then builder.Append('*') |> ignore
            builder.Append(delimiter) |> ignore
            let mutable closed = false
            while not closed && not stream.IsEndOfStream do
                let value = stream.Read()
                builder.Append(value) |> ignore
                if value = delimiter then
                    closed <- true
            builder.ToString()

    let private literalAtom : Parser<string> =
        fun stream ->
            if stream.IsEndOfStream then
                Reply(Error, messageError "end of template")
            else
                let start = int stream.Index
                let peek = stream.Peek()
                if peek = '%' then
                    let builder = StringBuilder()
                    builder.Append(stream.Read()) |> ignore
                    while not stream.IsEndOfStream && stream.Peek() <> '\n' do
                        builder.Append(stream.Read()) |> ignore
                    Reply(builder.ToString())
                elif peek = '\\' then
                    let text = stream.UserState.Text
                    let mutable slashes = 0
                    let mutable index = start
                    while index < text.Length && text[index] = '\\' do
                        slashes <- slashes + 1
                        index <- index + 1

                    if slashes % 2 = 0 then
                        skipCount stream slashes
                        Reply(String('\\', slashes))
                    else
                        let name = readName text index
                        if name.StartsWith("radix", StringComparison.Ordinal) then
                            Reply(Error, messageError "radix marker")
                        elif name = "verb" then
                            skipCount stream (slashes + name.Length)
                            let star = not stream.IsEndOfStream && stream.Peek() = '*'
                            Reply(String('\\', slashes - 1) + consumeVerb stream star)
                        elif name = "begin" then
                            let afterName = index + name.Length
                            let environment =
                                if afterName < text.Length && text.AsSpan(afterName).StartsWith("{verbatim*}".AsSpan(), StringComparison.Ordinal) then
                                    Some "verbatim*"
                                elif afterName < text.Length && text.AsSpan(afterName).StartsWith("{verbatim}".AsSpan(), StringComparison.Ordinal) then
                                    Some "verbatim"
                                else
                                    None
                            match environment with
                            | None ->
                                skipCount stream (slashes + name.Length)
                                Reply(String('\\', slashes) + name)
                            | Some value ->
                                skipCount stream (slashes + name.Length)
                                let body = consumeVerbatim stream value (start + slashes - 1)
                                Reply(String('\\', slashes - 1) + body)
                        elif name.Length > 0 then
                            skipCount stream (slashes + name.Length)
                            Reply(String('\\', slashes) + name)
                        elif index < text.Length then
                            skipCount stream slashes
                            let escaped = stream.Read()
                            Reply(String('\\', slashes) + string escaped)
                        else
                            skipCount stream slashes
                            Reply(String('\\', slashes))
                else
                    let builder = StringBuilder()
                    while not stream.IsEndOfStream && stream.Peek() <> '%' && stream.Peek() <> '\\' do
                        builder.Append(stream.Read()) |> ignore
                    if builder.Length = 0 then
                        Reply(Error, messageError "literal")
                    else
                        Reply(builder.ToString())

    let private literalRun : Parser<TemplateNode> =
        currentLocation >>= fun location ->
        many1 literalAtom |>> fun parts ->
            Literal(utf8.GetBytes(String.concat "" parts), location)

    let private radixCommand : Parser<string * SourceLocation> =
        currentLocation >>= fun location ->
        pchar '\\' >>. commandName >>= fun name ->
            if name.StartsWith("radix", StringComparison.Ordinal) then
                preturn (name, location)
            else
                pzero

    let private stopName = function
        | RepeatClose -> "radixendrepeat"
        | IfClose -> "radixendif"

    let private stopCommand stop : Parser<string> =
        match stop with
        | None -> pzero
        | Some expected ->
            attempt (
                pchar '\\' >>. commandName >>= fun name ->
                    match expected, name with
                    | RepeatClose, "radixendrepeat" -> preturn name
                    | IfClose, ("radixelse" | "radixendif") -> preturn name
                    | _ -> pzero)

    let private withLocals locals (parser: Parser<'Result>) : Parser<'Result> =
        fun (stream: CharStream<State>) ->
            let previous = stream.UserState
            stream.UserState <- { previous with Locals = locals }
            let reply = parser stream
            stream.UserState <- previous
            reply

    let rec private parseNodes depth stop : Parser<TemplateNode list * string option> =
        getUserState >>= fun state ->
        if depth > state.MaxDepth then
            currentLocation >>= fun location ->
                fail location "The template exceeds the maximum nesting depth."
                preturn ([], None)
        else
            let marker =
                choice [
                    literalRun |>> Some
                    attempt (parseMarker depth)
                ]

            let content =
                match stop with
                | None -> marker
                | Some _ -> notFollowedBy (stopCommand stop) >>. marker

            many content >>= fun nodes ->
                opt (stopCommand stop) >>= fun stopped ->
                    match stop, stopped with
                    | Some expected, None ->
                        currentLocation >>= fun location ->
                            fail location $"The template is missing '\\{stopName expected}'."
                            preturn ([], None)
                    | None, _ ->
                        eof >>% (List.choose id nodes, None)
                    | _, Some command ->
                        preturn (List.choose id nodes, Some command)

    and private parseMarker depth : Parser<TemplateNode option> =
        radixCommand >>= fun (command, location) ->
        getUserState >>= fun state ->
        match command with
        | "radix" ->
            readBraced >>= fun raw ->
            let name = validateName location raw
            noteUse state.Fields state.Locals name location
            preturn (Some(Field(name, location)))
        | "radixdeclare" ->
            readBraced >>= fun rawName ->
            readBraced >>= fun options ->
            let name = validateName location rawName
            let fieldType, maxLength, language, required = parseDeclaration location options
            let declaration = PlaceholderSchema(name, fieldType, maxLength, language, required, location)
            match state.Fields.TryGetValue name with
            | true, existing -> state.Fields[name] <- mergeDeclaration existing declaration
            | _ -> state.Fields[name] <- declaration
            preturn None
        | "radixindex" ->
            readBraced >>= fun raw ->
            let alias = validateName location raw
            preturn (Some(TemplateNode.Index(alias, location)))
        | "radixrepeat" ->
            readBraced >>= fun rawCollection ->
            readBraced >>= fun rawAlias ->
            let collection = validateName location rawCollection
            let alias = validateName location rawAlias
            noteUse state.Fields state.Locals collection location
            withLocals (alias :: state.Locals) (parseNodes (depth + 1) (Some RepeatClose))
            |>> fun (body, _) -> Some(Repeat(collection, alias, body, location))
        | "radixif" ->
            readBraced >>= fun condition ->
            let name, expected =
                let separator = condition.IndexOf '='
                if separator < 0 then
                    validateName location condition, None
                else
                    validateName location (condition.Substring(0, separator).Trim()), Some(condition.Substring(separator + 1).Trim())
            noteUse state.Fields state.Locals name location
            parseNodes (depth + 1) (Some IfClose) >>= fun (whenTrue, marker) ->
                match marker with
                | Some "radixendif" ->
                    preturn (Some(TemplateNode.Conditional(name, expected, whenTrue, [], location)))
                | Some "radixelse" ->
                    parseNodes (depth + 1) (Some IfClose) >>= fun (whenFalse, endMarker) ->
                        if endMarker <> Some "radixendif" then
                            fail location "A conditional is missing '\\radixendif'."
                        preturn (Some(TemplateNode.Conditional(name, expected, whenTrue, whenFalse, location)))
                | _ ->
                    fail location "A conditional is not closed."
                    preturn None
        | "radixendrepeat" | "radixelse" | "radixendif" ->
            fail location $"The command '\\{command}' has no matching opening command."
            preturn None
        | _ ->
            fail location $"The command '\\{command}' is not a recognized Radix command."
            preturn None

    let private document = parseNodes 0 None |>> fst

    let private decode (source: byte array) =
        let invalid = Utf8Scanner.IndexOfInvalidUtf8(source.AsSpan())
        if invalid >= 0 then
            raise (RadixFailureException(RadixError(RadixErrorCode.TemplateInput, "The template is not valid UTF-8.", Location = Nullable(SourceLocation(1, 1, invalid)))))
        utf8.GetString source

    let private mergeLiterals nodes =
        let rec merge remaining acc =
            match remaining, acc with
            | Literal(text, _) :: rest, Literal(previous, start) :: tail ->
                let combined = Array.zeroCreate (previous.Length + text.Length)
                Buffer.BlockCopy(previous, 0, combined, 0, previous.Length)
                Buffer.BlockCopy(text, 0, combined, previous.Length, text.Length)
                merge rest (Literal(combined, start) :: tail)
            | node :: rest, _ -> merge rest (node :: acc)
            | [], _ -> List.rev acc
        merge nodes []

    let private cleanMessage (message: string) =
        if message.Contains("A Radix command requires a braced argument.", StringComparison.Ordinal) then
            "A Radix command requires a braced argument."
        elif message.Contains("A Radix argument is not closed.", StringComparison.Ordinal) then
            "A Radix argument is not closed."
        else
            "The template could not be parsed."

    /// <summary>Parses a template and returns its syntax tree and schema.</summary>
    let Parse(source: byte array, maxDepth: int) =
        let text = decode source
        let state =
            { Text = text
              Fields = Dictionary<string, PlaceholderSchema>(StringComparer.Ordinal)
              Locals = []
              MaxDepth = maxDepth }

        match runParserOnString document state "template" text with
        | Success(nodes, resultState, _) ->
            let placeholders =
                resultState.Fields.Values
                |> Seq.sortBy (fun field -> field.Name)
                |> Seq.toArray
                :> IReadOnlyList<PlaceholderSchema>
            let languages =
                resultState.Fields.Values
                |> Seq.choose (fun field -> match field.Language with null -> None | language -> Some language)
                |> Seq.distinct
                |> Seq.sort
                |> Seq.toList
            { Nodes = mergeLiterals nodes
              Schema = TemplateSchema(placeholders, languages)
              Languages = languages
              Source = source }
        | Failure(message, error, _) ->
            fail (locate text (int error.Position.Index)) (cleanMessage message)

    let private skipProtected : Parser<unit> =
        fun stream ->
            if stream.IsEndOfStream then
                Reply(Error, messageError "end of template")
            else
                let peek = stream.Peek()
                if peek = '%' || peek = '\\' then
                    let start = int stream.Index
                    let reply = literalAtom stream
                    if reply.Status = Ok then
                        // Keep \begin available so \begin{document} can still be recognized.
                        if stream.UserState.Text.AsSpan(start).StartsWith("\\begin{document}".AsSpan(), StringComparison.Ordinal) then
                            stream.Seek(int64 start)
                            Reply(Error, messageError "document marker")
                        else
                            Reply(())
                    else
                        stream.Seek(int64 start)
                        Reply(Error, messageError "protected")
                else
                    Reply(Error, messageError "plain")

    let private documentBegin : Parser<int> =
        let rec scan () =
            getPosition >>= fun position ->
            choice [
                pstring "\\begin{document}" >>% int position.Index
                skipProtected >>. scan ()
                skipAnyChar >>. scan ()
                eof >>% -1
            ]
        scan ()

    /// <summary>Returns the UTF-8 byte offset of the first real \begin{document}, or -1.</summary>
    let FindDocumentBegin(source: byte array) =
        let text = decode source
        let state =
            { Text = text
              Fields = Dictionary<string, PlaceholderSchema>(StringComparer.Ordinal)
              Locals = []
              MaxDepth = 1 }
        match runParserOnString documentBegin state "template" text with
        | Success(index, _, _) when index >= 0 -> utf8.GetByteCount(text.AsSpan(0, index))
        | _ -> -1
