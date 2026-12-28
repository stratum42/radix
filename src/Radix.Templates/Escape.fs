namespace Radix.Templates

open System
open System.Text
open Radix
open Radix.Runtime.Text

/// <summary>Escapes field values so they are inserted as literal LaTeX text.</summary>
module internal Escape =
    let private utf8 = UTF8Encoding(false, true)

    let private replacements =
        [| byte '\\', "\\textbackslash{}"
           byte '{', "\\{"
           byte '}', "\\}"
           byte '$', "\\$"
           byte '&', "\\&"
           byte '#', "\\#"
           byte '_', "\\_"
           byte '%', "\\%"
           byte '^', "\\textasciicircum{}"
           byte '~', "\\textasciitilde{}" |]
        |> readOnlyDict

    let private isControl (scalar: int) =
        (scalar < 0x20 && scalar <> 0x09 && scalar <> 0x0A && scalar <> 0x0D)
        || (scalar >= 0x7F && scalar <= 0x9F)
        || scalar = 0xFFFE
        || scalar = 0xFFFF

    let private rejectControl field =
        raise (RadixFailureException(RadixError(RadixErrorCode.Injection, "A field value contains a control character that cannot be inserted.", Field = field)))

    let private appendPlain (output: StringBuilder) (source: ReadOnlySpan<byte>) (field: string) =
        let mutable index = 0
        while index < source.Length do
            let ascii = Utf8Scanner.IndexOfNonAscii(source.Slice index)
            let asciiLength = if ascii < 0 then source.Length - index else ascii
            if asciiLength > 0 then
                if Utf8Scanner.IndexOfControl(source.Slice(index, asciiLength)) >= 0 then
                    rejectControl field
                index <- index + asciiLength

            if index < source.Length then
                let status, rune, consumed = Rune.DecodeFromUtf8(source.Slice index)
                if status <> Buffers.OperationStatus.Done then
                    raise (RadixFailureException(RadixError(RadixErrorCode.InvalidValue, "A field value is not valid UTF-8.", Field = field)))
                if isControl rune.Value then
                    rejectControl field
                index <- index + consumed

        if source.Length > 0 then
            output.Append(utf8.GetString source) |> ignore

    /// <summary>Escapes UTF-8 text and normalizes line breaks.</summary>
    let Text(source: ReadOnlySpan<byte>, field: string, maxBytes: int) =
        if source.Length > maxBytes then
            raise (RadixFailureException(RadixError(RadixErrorCode.ResourceLimit, "A field value exceeds the maximum size.", Field = field)))

        let invalid = Utf8Scanner.IndexOfInvalidUtf8 source
        if invalid >= 0 then
            raise (RadixFailureException(RadixError(RadixErrorCode.InvalidValue, "A field value is not valid UTF-8.", Field = field)))

        let output = StringBuilder(source.Length + 16)
        let mutable offset = 0
        let mutable pendingBreaks = 0

        let flushBreaks () =
            if pendingBreaks >= 2 then
                output.Append("\\par ") |> ignore
            elif pendingBreaks = 1 then
                output.Append(' ') |> ignore
            pendingBreaks <- 0

        while offset < source.Length do
            let next = Utf8Scanner.IndexOfDelimiter(source.Slice offset)
            let plainLength = if next < 0 then source.Length - offset else next
            if plainLength > 0 then
                flushBreaks ()
                appendPlain output (source.Slice(offset, plainLength)) field
                offset <- offset + plainLength

            if next >= 0 then
                let value = source[offset]
                if value = byte '\r' then
                    pendingBreaks <- pendingBreaks + 1
                    if offset + 1 < source.Length && source[offset + 1] = byte '\n' then
                        offset <- offset + 1
                elif value = byte '\n' then
                    pendingBreaks <- pendingBreaks + 1
                elif value = byte '\t' then
                    flushBreaks ()
                    output.Append(' ') |> ignore
                elif replacements.ContainsKey value then
                    flushBreaks ()
                    output.Append(replacements[value]) |> ignore
                else
                    rejectControl field

                offset <- offset + 1

        flushBreaks ()
        output.ToString()

    /// <summary>Counts Unicode scalar values in escaped or original text.</summary>
    let CountScalars(text: string) =
        if text.AsSpan().IndexOfAnyExceptInRange('\u0000', '\u007F') < 0 then
            Utf8Scanner.CountAsciiScalars(text.AsSpan())
        else
            let mutable count = 0
            let mutable index = 0
            while index < text.Length do
                let rune = Rune.GetRuneAt(text, index)
                count <- count + 1
                index <- index + rune.Utf16SequenceLength
            count
