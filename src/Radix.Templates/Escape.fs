namespace Radix.Templates

open System
open System.Text
open Radix
open Radix.Runtime.Text

/// <summary>Escapes field values so they are inserted as literal LaTeX text.</summary>
module Escape =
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
            let status, rune, consumed = Rune.DecodeFromUtf8(source.Slice offset)
            if status <> Buffers.OperationStatus.Done then
                raise (RadixFailureException(RadixError(RadixErrorCode.InvalidValue, "A field value is not valid UTF-8.", Field = field)))

            let scalar = rune.Value
            if scalar = 0x0D then
                pendingBreaks <- pendingBreaks + 1
                if offset + consumed < source.Length && source[offset + consumed] = byte '\n' then
                    offset <- offset + 1
            elif scalar = 0x0A then
                pendingBreaks <- pendingBreaks + 1
            elif scalar = 0x09 then
                flushBreaks ()
                output.Append(' ') |> ignore
            elif isControl scalar then
                raise (RadixFailureException(RadixError(RadixErrorCode.Injection, "A field value contains a control character that cannot be inserted.", Field = field)))
            elif scalar < 0x80 && replacements.ContainsKey(byte scalar) then
                flushBreaks ()
                output.Append(replacements[byte scalar]) |> ignore
            else
                flushBreaks ()
                output.Append(rune.ToString()) |> ignore

            offset <- offset + consumed

        flushBreaks ()
        output.ToString()

    /// <summary>Counts Unicode scalar values in escaped or original text.</summary>
    let CountScalars(text: string) =
        let mutable count = 0
        let mutable index = 0
        while index < text.Length do
            let rune = Rune.GetRuneAt(text, index)
            count <- count + 1
            index <- index + rune.Utf16SequenceLength
        count
