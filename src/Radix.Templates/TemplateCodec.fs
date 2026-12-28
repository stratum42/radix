#nowarn "40"

namespace Radix.Templates

open System
open System.IO
open System.Text
open Radix

/// <summary>Serializes a parsed template for durable reuse.</summary>
module internal TemplateCodec =
    let private utf8 = UTF8Encoding(false, true)

    let private writeString (writer: BinaryWriter) (value: string) =
        let bytes = utf8.GetBytes(if obj.ReferenceEquals(value, null) then "" else value)
        writer.Write bytes.Length
        writer.Write bytes

    let private readString (reader: BinaryReader) =
        let length = reader.ReadInt32()
        utf8.GetString(reader.ReadBytes length)

    let private writeLocation (writer: BinaryWriter) (location: SourceLocation) =
        writer.Write location.Line
        writer.Write location.Column
        writer.Write location.Offset

    let private readLocation (reader: BinaryReader) =
        SourceLocation(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32())

    let rec private writeNodes (writer: BinaryWriter) (nodes: TemplateNode list) =
        writer.Write nodes.Length
        for node in nodes do
            match node with
            | Literal(text, location) ->
                writer.Write 1uy
                writer.Write text.Length
                writer.Write text
                writeLocation writer location
            | Field(name, location) ->
                writer.Write 2uy
                writeString writer name
                writeLocation writer location
            | Index(alias, location) ->
                writer.Write 3uy
                writeString writer alias
                writeLocation writer location
            | Repeat(collection, alias, body, location) ->
                writer.Write 4uy
                writeString writer collection
                writeString writer alias
                writeLocation writer location
                writeNodes writer body
            | Conditional(name, expected, whenTrue, whenFalse, location) ->
                writer.Write 5uy
                writeString writer name
                match expected with
                | Some value ->
                    writer.Write true
                    writeString writer value
                | None -> writer.Write false
                writeLocation writer location
                writeNodes writer whenTrue
                writeNodes writer whenFalse

    let rec private readNodes (reader: BinaryReader) =
        let count = reader.ReadInt32()
        [ for _ in 1..count ->
            let tag = reader.ReadByte()
            if int tag >= nodeReaders.Length then
                raise (RadixFailureException(RadixErrorCode.StorageCorruption, $"A stored template node tag '{tag}' is invalid."))
            match nodeReaders[int tag] with
            | Some readerNode -> readerNode reader
            | None -> raise (RadixFailureException(RadixErrorCode.StorageCorruption, $"A stored template node tag '{tag}' is invalid.")) ]

    and private nodeReaders : (BinaryReader -> TemplateNode) option array =
        [| None
           Some(fun reader ->
                let length = reader.ReadInt32()
                Literal(reader.ReadBytes length, readLocation reader))
           Some(fun reader -> Field(readString reader, readLocation reader))
           Some(fun reader -> TemplateNode.Index(readString reader, readLocation reader))
           Some(fun reader ->
                let collection = readString reader
                let alias = readString reader
                let location = readLocation reader
                Repeat(collection, alias, readNodes reader, location))
           Some(fun reader ->
                let name = readString reader
                let expected = if reader.ReadBoolean() then Some(readString reader) else None
                let location = readLocation reader
                let whenTrue = readNodes reader
                let whenFalse = readNodes reader
                Conditional(name, expected, whenTrue, whenFalse, location)) |]

    /// <summary>Encodes a parsed template.</summary>
    let Encode(template: ParsedTemplate) =
        use stream = new MemoryStream()
        use writer = new BinaryWriter(stream, utf8, true)
        writer.Write template.Source.Length
        writer.Write template.Source
        writer.Write template.Schema.Placeholders.Count
        for field in template.Schema.Placeholders do
            writeString writer field.Name
            writer.Write field.Type.HasValue
            if field.Type.HasValue then writer.Write(int field.Type.Value)
            writer.Write field.MaxLength.HasValue
            if field.MaxLength.HasValue then writer.Write field.MaxLength.Value
            writeString writer (match field.Language with null -> "" | language -> language)
            writer.Write field.Required
            writeLocation writer field.Location
        writer.Write template.Languages.Length
        for language in template.Languages do
            writeString writer language
        writeNodes writer template.Nodes
        writer.Flush()
        stream.ToArray()

    /// <summary>Decodes a parsed template.</summary>
    let Decode(data: byte array) =
        use stream = new MemoryStream(data, false)
        use reader = new BinaryReader(stream, utf8, true)
        let source = reader.ReadBytes(reader.ReadInt32())
        let fieldCount = reader.ReadInt32()
        let placeholders =
            [| for _ in 1..fieldCount ->
                let name = readString reader
                let fieldType = if reader.ReadBoolean() then Nullable(enum<FieldType> (reader.ReadInt32())) else Nullable()
                let maxLength = if reader.ReadBoolean() then Nullable(reader.ReadInt32()) else Nullable()
                let language = readString reader
                let required = reader.ReadBoolean()
                let location = readLocation reader
                let languageValue = if language.Length = 0 then Unchecked.defaultof<string> else language
                PlaceholderSchema(name, fieldType, maxLength, languageValue, required, location) |]
        let languageCount = reader.ReadInt32()
        let languages = [ for _ in 1..languageCount -> readString reader ]
        let nodes = readNodes reader
        { Nodes = nodes
          Schema = TemplateSchema(placeholders, languages)
          Languages = languages
          Source = source }
