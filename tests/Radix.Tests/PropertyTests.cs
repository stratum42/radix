using System.Text;
using FsCheck;
using Microsoft.FSharp.Core;
using Radix.Runtime.Text;
using Radix.Templates;

namespace Radix.Tests;

public sealed class PropertyTests
{
    [Fact]
    public void EscapedTextHasNoUnescapedSpecialCharacters()
    {
        Check.QuickThrowOnFailure(FuncConvert.FromFunc((string? text) =>
        {
            if (text is null || text.Any(IsRejected))
            {
                return true;
            }

            if (Encoding.UTF8.GetByteCount(text) > 4096)
            {
                return true;
            }

            var escaped = Escape.Text(Encoding.UTF8.GetBytes(text), "field", 1024 * 1024);
            return IsFullyEscaped(escaped);
        }));
    }

    [Fact]
    public void DelimiterScanMatchesScalarScan()
    {
        Check.QuickThrowOnFailure(FuncConvert.FromFunc((byte[]? bytes) =>
        {
            bytes ??= [];
            var scalar = bytes.AsSpan().IndexOfAny("\\{}%$#_&~^\r\n\t"u8);
            return Utf8Scanner.IndexOfDelimiter(bytes) == scalar;
        }));
    }

    private static bool IsRejected(char character) =>
        char.IsSurrogate(character) ||
        (character < 32 && character is not '\t' and not '\n' and not '\r') ||
        character is >= '\u007f' and <= '\u009f';

    private static bool IsFullyEscaped(string text)
    {
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (character == '\\')
            {
                var rest = text.AsSpan(index);
                if (rest.StartsWith("\\textbackslash{}", StringComparison.Ordinal))
                {
                    index += "\\textbackslash{}".Length - 1;
                    continue;
                }

                if (rest.StartsWith("\\textasciicircum{}", StringComparison.Ordinal))
                {
                    index += "\\textasciicircum{}".Length - 1;
                    continue;
                }

                if (rest.StartsWith("\\textasciitilde{}", StringComparison.Ordinal))
                {
                    index += "\\textasciitilde{}".Length - 1;
                    continue;
                }

                if (rest.StartsWith("\\par ", StringComparison.Ordinal))
                {
                    index += "\\par ".Length - 1;
                    continue;
                }

                if (index + 1 < text.Length && text[index + 1] is '{' or '}' or '$' or '&' or '#' or '_' or '%')
                {
                    index++;
                    continue;
                }

                return false;
            }

            if (character is '{' or '}' or '$' or '&' or '#' or '_' or '%' or '^' or '~')
            {
                return false;
            }
        }

        return true;
    }
}
