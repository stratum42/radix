#nowarn "40"

namespace Radix.Templates

open System
open System.Collections.Generic
open System.Text
open FParsec
open Radix
open Radix.Runtime.Text

/// <summary>Parses Radix template markers from UTF-8 LaTeX source.</summary>
module internal Parser =
    let private utf8 = UTF8Encoding(false, true)
    let private documentMarker = "\\begin{document}"

    type private BlockEnd =
        | RepeatClose
        | ConditionalClose

    type private State =
        { Text: string
          LineStarts: int array
          ByteOffsets: int array
          Fields: Dictionary<string, PlaceholderSchema>
          Locals: string list
          MaxDepth: int }

    type private Parser<'Result> = Parser<'Result, State>

    let private fail location message =
        raise (RadixFailureException(RadixError(RadixErrorCode.TemplateParse, message, Location = Nullable location)))

    let private failParser location message : Parser<'Result> =
        fun _ -> fail location message

    let private isLetter value = Char.IsAsciiLetter value

    let private isNamePart value =
        isLetter value || Char.IsAsciiDigit value || value = '_' || value = '-'

    let private buildLineIndex (text: string) =
        let starts = ResizeArray<int>()
        let offsets = ResizeArray<int>()
        starts.Add 0
        offsets.Add 0
        let mutable index = 0
        let mutable bytes = 0
        while index < text.Length do
            let newline = text.AsSpan(index).IndexOf '\n'
            if newline < 0 then
                bytes <- bytes + utf8.GetByteCount(text.AsSpan index)
                index <- text.Length
            else
                bytes <- bytes + utf8.GetByteCount(text.AsSpan(index, newline + 1))
                index <- index + newline + 1
                starts.Add index
                offsets.Add bytes
        starts.ToArray(), offsets.ToArray()

    let private locate (state: State) (index: int) =
        let limit = min index state.Text.Length
        let lineIndex =
            let mutable low = 0
            let mutable high = state.LineStarts.Length - 1
            while low < high do
                let mid = (low + high + 1) / 2
                if state.LineStarts[mid] <= limit then
                    low <- mid
                else
                    high <- mid - 1
            low
        let lineStart = state.LineStarts[lineIndex]
        SourceLocation(lineIndex + 1, limit - lineStart + 1, state.ByteOffsets[lineIndex] + utf8.GetByteCount(state.Text.AsSpan(lineStart, limit - lineStart)))

    let private currentLocation : Parser<SourceLocation> =
        getUserState >>= fun state ->
        getPosition |>> fun position -> locate state (int position.Index)

    let private commandName = many1Satisfy Char.IsAsciiLetter

    let private startsWith (stream: CharStream<State>) (value: string) =
        let index = int stream.Index
        index + value.Length <= stream.UserState.Text.Length
        && stream.UserState.Text.AsSpan(index).StartsWith(value.AsSpan(), StringComparison.Ordinal)

    let private skipCount (stream: CharStream<State>) count =
        for _ in 1..count do
            stream.Skip()

    let private readName (text: string) start =
        let mutable nameEnd = start
        while nameEnd < text.Length && isLetter text[nameEnd] do
            nameEnd <- nameEnd + 1
        if nameEnd > start then text.Substring(start, nameEnd - start) else ""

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

        if not (isLetter name[0]) then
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
                if not (isLetter value) then
                    fail location $"The field name '{name}' is invalid."
                expectStart <- false
            elif not (isNamePart value) then
                fail location $"The field name '{name}' is invalid."
            index <- index + 1

        name

    let private fieldTypes =
        dict [
            "text", FieldType.Text
            "number", FieldType.Number
            "date", FieldType.Date
            "boolean", FieldType.Boolean
            "list", FieldType.List
            "record", FieldType.Record
        ]

    let private parseFieldType location value =
        match fieldTypes.TryGetValue value with
        | true, fieldType -> Nullable fieldType
        | _ -> fail location $"The field type '{value}' is not supported."

    type private DeclarationState =
        { mutable FieldType: Nullable<FieldType>
          mutable MaxLength: Nullable<int>
          mutable Language: string | null
          mutable Required: bool }

    let private declarationHandlers =
        dict [
            "type", fun (location: SourceLocation) (state: DeclarationState) (value: string) -> state.FieldType <- parseFieldType location (value.ToLowerInvariant())
            "max", fun (location: SourceLocation) (state: DeclarationState) (value: string) ->
                match Int32.TryParse value with
                | true, parsed when parsed > 0 -> state.MaxLength <- Nullable parsed
                | _ -> fail location "The maximum length must be a positive integer."
            "lang", fun (location: SourceLocation) (state: DeclarationState) (value: string) ->
                match Languages.Normalize value with
                | Some normalized -> state.Language <- normalized
                | None -> fail location $"The language tag '{value}' is not supported."
            "required", fun (location: SourceLocation) (state: DeclarationState) (value: string) ->
                match value.ToLowerInvariant() with
                | "true" -> state.Required <- true
                | "false" -> state.Required <- false
                | _ -> fail location "The required option must be true or false."
        ]

    let private parseDeclaration location (options: string) =
        let state =
            { FieldType = Nullable<FieldType>()
              MaxLength = Nullable<int>()
              Language = null
              Required = true }
        if not (String.IsNullOrWhiteSpace options) then
            for part in options.Split(',', StringSplitOptions.RemoveEmptyEntries ||| StringSplitOptions.TrimEntries) do
                let separator = part.IndexOf '='
                if separator <= 0 || separator = part.Length - 1 then
                    fail location $"The declaration option '{part}' is invalid."

                let key = part.Substring(0, separator).Trim().ToLowerInvariant()
                let value = part.Substring(separator + 1).Trim()
                match declarationHandlers.TryGetValue key with
                | true, handler -> handler location state value
                | _ -> fail location $"The declaration option '{key}' is not recognized."

        state.FieldType, state.MaxLength, state.Language, state.Required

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

    let private consumeVerbatim (stream: CharStream<State>) (environment: string) start =
        let text = stream.UserState.Text
        let closing = "\\end{" + environment + "}"
        let closeAt = text.IndexOf(closing, int stream.Index, StringComparison.Ordinal)
        if closeAt < 0 then
            fail (locate stream.UserState start) $"The {environment} environment is not closed."
            ""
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

    let private consumeComment (stream: CharStream<State>) =
        let builder = StringBuilder()
        builder.Append(stream.Read()) |> ignore
        while not stream.IsEndOfStream && stream.Peek() <> '\n' do
            builder.Append(stream.Read()) |> ignore
        builder.ToString()

    let private consumePlain (stream: CharStream<State>) =
        let text = stream.UserState.Text
        let start = int stream.Index
        let remaining = text.AsSpan start
        let next = remaining.IndexOfAny('%', '\\')
        let length = if next < 0 then remaining.Length else next
        stream.Seek(int64 (start + length))
        text.Substring(start, length)

    let private verbatimEnvironment (text: string) afterName =
        if afterName < text.Length && text.AsSpan(afterName).StartsWith("{verbatim*}".AsSpan(), StringComparison.Ordinal) then
            Some "verbatim*"
        elif afterName < text.Length && text.AsSpan(afterName).StartsWith("{verbatim}".AsSpan(), StringComparison.Ordinal) then
            Some "verbatim"
        else
            None

    let private literalCommands =
        dict [
            "verb", fun stream _ _ slashes _index (name: string) ->
                skipCount stream (slashes + name.Length)
                let star = not stream.IsEndOfStream && stream.Peek() = '*'
                Reply(String('\\', slashes - 1) + consumeVerb stream star)
            "begin", fun stream text start slashes index (name: string) ->
                match verbatimEnvironment text (index + name.Length) with
                | None ->
                    skipCount stream (slashes + name.Length)
                    Reply(String('\\', slashes) + name)
                | Some environment ->
                    skipCount stream (slashes + name.Length)
                    let body = consumeVerbatim stream environment (start + slashes - 1)
                    Reply(String('\\', slashes - 1) + body)
        ]

    let private literalAtom : Parser<string> =
        fun stream ->
            if stream.IsEndOfStream then
                Reply(Error, messageError "end of template")
            elif stream.Peek() = '%' then
                Reply(consumeComment stream)
            elif stream.Peek() = '\\' then
                let text = stream.UserState.Text
                let start = int stream.Index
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
                    else
                        match literalCommands.TryGetValue name with
                        | true, handler -> handler stream text start slashes index name
                        | _ when name.Length > 0 ->
                            skipCount stream (slashes + name.Length)
                            Reply(String('\\', slashes) + name)
                        | _ when index < text.Length ->
                            skipCount stream slashes
                            let escaped = stream.Read()
                            Reply(String('\\', slashes) + string escaped)
                        | _ ->
                            skipCount stream slashes
                            Reply(String('\\', slashes))
            else
                let plain = consumePlain stream
                if plain.Length = 0 then
                    Reply(Error, messageError "literal")
                else
                    Reply(plain)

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

    let private endName = function
        | RepeatClose -> "radixendrepeat"
        | ConditionalClose -> "radixendif"

    let private endCommand blockEnd : Parser<string> =
        match blockEnd with
        | None -> pzero
        | Some expected ->
            attempt (
                pchar '\\' >>. commandName >>= fun name ->
                    match expected, name with
                    | RepeatClose, "radixendrepeat" -> preturn name
                    | ConditionalClose, ("radixelse" | "radixendif") -> preturn name
                    | _ -> pzero)

    let private withLocals locals (parser: Parser<'Result>) : Parser<'Result> =
        fun (stream: CharStream<State>) ->
            let previous = stream.UserState
            stream.UserState <- { previous with Locals = locals }
            let reply = parser stream
            stream.UserState <- previous
            reply

    let rec private parseNodes depth blockEnd : Parser<TemplateNode list * string option> =
        getUserState >>= fun state ->
        if depth > state.MaxDepth then
            currentLocation >>= fun location -> failParser location "The template exceeds the maximum nesting depth."
        else
            let marker =
                choice [
                    literalRun |>> Some
                    attempt (parseMarker depth)
                ]

            let content =
                match blockEnd with
                | None -> marker
                | Some _ -> notFollowedBy (endCommand blockEnd) >>. marker

            many content >>= fun nodes ->
                opt (endCommand blockEnd) >>= fun stopped ->
                    match blockEnd, stopped with
                    | Some expected, None ->
                        currentLocation >>= fun location ->
                            failParser location $"The template is missing '\\{endName expected}'."
                    | None, _ ->
                        eof >>% (List.choose id nodes, None)
                    | _, Some command ->
                        preturn (List.choose id nodes, Some command)

    and private parseMarker depth : Parser<TemplateNode option> =
        radixCommand >>= fun (command, location) ->
        getUserState >>= fun state ->
        match (markerHandlers: IDictionary<string, int -> SourceLocation -> State -> Parser<TemplateNode option>>).TryGetValue command with
        | true, handler -> handler depth location state
        | _ when command = "radixendrepeat" || command = "radixelse" || command = "radixendif" ->
            failParser location $"The command '\\{command}' has no matching opening command."
        | _ ->
            failParser location $"The command '\\{command}' is not a recognized Radix command."

    and private markerHandlers =
        dict [
            "radix", fun _ location (state: State) ->
                readBraced >>= fun raw ->
                let name = validateName location raw
                noteUse state.Fields state.Locals name location
                preturn (Some(Field(name, location)))
            "radixdeclare", fun _ location state ->
                readBraced >>= fun rawName ->
                readBraced >>= fun options ->
                let name = validateName location rawName
                let fieldType, maxLength, language, required = parseDeclaration location options
                let declaration = PlaceholderSchema(name, fieldType, maxLength, language, required, location)
                match state.Fields.TryGetValue name with
                | true, existing -> state.Fields[name] <- mergeDeclaration existing declaration
                | _ -> state.Fields[name] <- declaration
                preturn None
            "radixindex", fun _ location _ ->
                readBraced >>= fun raw ->
                let alias = validateName location raw
                preturn (Some(TemplateNode.Index(alias, location)))
            "radixrepeat", fun depth location state ->
                readBraced >>= fun rawCollection ->
                readBraced >>= fun rawAlias ->
                let collection = validateName location rawCollection
                let alias = validateName location rawAlias
                noteUse state.Fields state.Locals collection location
                withLocals (alias :: state.Locals) (parseNodes (depth + 1) (Some RepeatClose))
                |>> fun (body, _) -> Some(Repeat(collection, alias, body, location))
            "radixif", fun depth location state ->
                readBraced >>= fun condition ->
                let name, expected =
                    let separator = condition.IndexOf '='
                    if separator < 0 then
                        validateName location condition, None
                    else
                        validateName location (condition.Substring(0, separator).Trim()), Some(condition.Substring(separator + 1).Trim())
                noteUse state.Fields state.Locals name location
                parseNodes (depth + 1) (Some ConditionalClose) >>= fun (whenTrue, marker) ->
                    match marker with
                    | Some "radixendif" ->
                        preturn (Some(Conditional(name, expected, whenTrue, [], location)))
                    | Some "radixelse" ->
                        parseNodes (depth + 1) (Some ConditionalClose) >>= fun (whenFalse, endMarker) ->
                            if endMarker <> Some "radixendif" then
                                fail location "A conditional is missing '\\radixendif'."
                            preturn (Some(Conditional(name, expected, whenTrue, whenFalse, location)))
                    | _ ->
                        failParser location "A conditional is not closed."
        ]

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

    let private describeFailure (message: string) =
        [ "A Radix command requires a braced argument."
          "A Radix argument is not closed."
          "The template could not be parsed." ]
        |> List.tryFind (fun known -> message.Contains(known, StringComparison.Ordinal))
        |> Option.defaultWith (fun () ->
            if message.Contains("radix", StringComparison.OrdinalIgnoreCase) then
                message.Split('\n').[0].Trim()
            else
                "The template could not be parsed.")

    let private emptyState text maxDepth =
        let lineStarts, byteOffsets = buildLineIndex text
        { Text = text
          LineStarts = lineStarts
          ByteOffsets = byteOffsets
          Fields = Dictionary<string, PlaceholderSchema>(StringComparer.Ordinal)
          Locals = []
          MaxDepth = maxDepth }

    /// <summary>Parses a template and returns its syntax tree and schema.</summary>
    let Parse(source: byte array, maxDepth: int) =
        let text = decode source
        let state = emptyState text maxDepth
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
            fail (locate state (int error.Position.Index)) (describeFailure message)

    let private skipProtectedLiteral : Parser<unit> =
        fun stream ->
            if stream.IsEndOfStream || startsWith stream documentMarker then
                Reply(Error, messageError "document marker")
            else
                let reply = literalAtom stream
                if reply.Status = Ok then
                    Reply(())
                else
                    Reply(Error, reply.Error)

    let private documentBegin : Parser<int> =
        let rec scan () =
            getPosition >>= fun position ->
            choice [
                pstring documentMarker >>% int position.Index
                skipProtectedLiteral >>. scan ()
                skipAnyChar >>. scan ()
                eof >>% -1
            ]
        scan ()

    /// <summary>Returns the UTF-8 byte offset of the first real \begin{document}, or -1.</summary>
    let FindDocumentBegin(source: byte array) =
        let text = decode source
        match runParserOnString documentBegin (emptyState text 1) "template" text with
        | Success(index, _, _) when index >= 0 -> utf8.GetByteCount(text.AsSpan(0, index))
        | _ -> -1
