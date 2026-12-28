using System.Buffers;
using System.Text;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace Radix.Runtime.Text;

/// <summary>Scans UTF-8 input for delimiters and validates its encoding.</summary>
internal static class Utf8Scanner
{
    private static readonly SearchValues<byte> Delimiters = SearchValues.Create("\\{}%$#_&~^\r\n\t"u8);

    /// <summary>Finds the next byte that requires special handling.</summary>
    internal static int IndexOfDelimiter(ReadOnlySpan<byte> source)
    {
        // Use the widest vector the processor supports, then scan any remaining bytes.
        if (Vector512.IsHardwareAccelerated && source.Length >= Vector512<byte>.Count)
        {
            return IndexOfDelimiterVector512(source);
        }

        if (Vector256.IsHardwareAccelerated && source.Length >= Vector256<byte>.Count)
        {
            return IndexOfDelimiterVector256(source);
        }

        if (Vector128.IsHardwareAccelerated && source.Length >= Vector128<byte>.Count)
        {
            return IndexOfDelimiterVector128(source);
        }

        return source.IndexOfAny(Delimiters);
    }

    /// <summary>Validates UTF-8 and returns the first invalid byte offset, or -1 when valid.</summary>
    internal static int IndexOfInvalidUtf8(ReadOnlySpan<byte> source)
    {
        var offset = 0;
        while (offset < source.Length)
        {
            if (source[offset] < 0x80)
            {
                var ascii = IndexOfNonAscii(source[offset..]);
                if (ascii < 0)
                {
                    return -1;
                }

                offset += ascii;
            }

            var status = Rune.DecodeFromUtf8(source[offset..], out _, out var consumed);
            if (status != OperationStatus.Done)
            {
                return offset;
            }

            offset += consumed;
        }

        return -1;
    }

    /// <summary>Counts Unicode scalar values in valid UTF-8.</summary>
    internal static int CountRunes(ReadOnlySpan<byte> source)
    {
        var count = 0;
        var offset = 0;
        while (offset < source.Length)
        {
            var status = Rune.DecodeFromUtf8(source[offset..], out _, out var consumed);
            if (status != OperationStatus.Done)
            {
                throw new RadixFailureException(RadixErrorCode.TemplateInput, "The input is not valid UTF-8.");
            }

            offset += consumed;
            count++;
        }

        return count;
    }

    private static int IndexOfNonAscii(ReadOnlySpan<byte> source)
    {
        if (Vector512.IsHardwareAccelerated && source.Length >= Vector512<byte>.Count)
        {
            return IndexOfHighBitVector512(source);
        }

        if (Vector256.IsHardwareAccelerated && source.Length >= Vector256<byte>.Count)
        {
            return IndexOfHighBitVector256(source);
        }

        if (Vector128.IsHardwareAccelerated && source.Length >= Vector128<byte>.Count)
        {
            return IndexOfHighBitVector128(source);
        }

        for (var i = 0; i < source.Length; i++)
        {
            if (source[i] >= 0x80)
            {
                return i;
            }
        }

        return -1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsDelimiter(byte value) => Delimiters.Contains(value);

    private static int IndexOfDelimiterVector512(ReadOnlySpan<byte> source)
    {
        ref var start = ref MemoryMarshal.GetReference(source);
        var limit = source.Length - Vector512<byte>.Count;
        var offset = 0;
        while (offset <= limit)
        {
            var vector = Vector512.LoadUnsafe(ref start, (nuint)offset);
            var mask = DelimiterMask512(vector);
            if (mask != 0)
            {
                return offset + BitOperations.TrailingZeroCount(mask);
            }

            offset += Vector512<byte>.Count;
        }

        var tail = source[offset..].IndexOfAny(Delimiters);
        return tail < 0 ? -1 : offset + tail;
    }

    private static int IndexOfDelimiterVector256(ReadOnlySpan<byte> source)
    {
        ref var start = ref MemoryMarshal.GetReference(source);
        var limit = source.Length - Vector256<byte>.Count;
        var offset = 0;
        while (offset <= limit)
        {
            var vector = Vector256.LoadUnsafe(ref start, (nuint)offset);
            var mask = DelimiterMask256(vector);
            if (mask != 0)
            {
                return offset + BitOperations.TrailingZeroCount(mask);
            }

            offset += Vector256<byte>.Count;
        }

        var tail = source[offset..].IndexOfAny(Delimiters);
        return tail < 0 ? -1 : offset + tail;
    }

    private static int IndexOfDelimiterVector128(ReadOnlySpan<byte> source)
    {
        ref var start = ref MemoryMarshal.GetReference(source);
        var limit = source.Length - Vector128<byte>.Count;
        var offset = 0;
        while (offset <= limit)
        {
            var vector = Vector128.LoadUnsafe(ref start, (nuint)offset);
            var mask = DelimiterMask128(vector);
            if (mask != 0)
            {
                return offset + BitOperations.TrailingZeroCount(mask);
            }

            offset += Vector128<byte>.Count;
        }

        var tail = source[offset..].IndexOfAny(Delimiters);
        return tail < 0 ? -1 : offset + tail;
    }

    private static ulong DelimiterMask512(Vector512<byte> vector)
    {
        var mask = Vector512<byte>.Zero;
        foreach (var delimiter in "\\{}%$#_&~^\r\n\t"u8)
        {
            mask |= Vector512.Equals(vector, Vector512.Create(delimiter));
        }

        return mask.ExtractMostSignificantBits();
    }

    private static uint DelimiterMask256(Vector256<byte> vector)
    {
        var mask = Vector256<byte>.Zero;
        foreach (var delimiter in "\\{}%$#_&~^\r\n\t"u8)
        {
            mask |= Vector256.Equals(vector, Vector256.Create(delimiter));
        }

        return mask.ExtractMostSignificantBits();
    }

    private static uint DelimiterMask128(Vector128<byte> vector)
    {
        var mask = Vector128<byte>.Zero;
        foreach (var delimiter in "\\{}%$#_&~^\r\n\t"u8)
        {
            mask |= Vector128.Equals(vector, Vector128.Create(delimiter));
        }

        return mask.ExtractMostSignificantBits();
    }

    private static int IndexOfHighBitVector512(ReadOnlySpan<byte> source)
    {
        ref var start = ref MemoryMarshal.GetReference(source);
        var limit = source.Length - Vector512<byte>.Count;
        var offset = 0;
        while (offset <= limit)
        {
            var vector = Vector512.LoadUnsafe(ref start, (nuint)offset);
            var mask = Vector512.GreaterThanOrEqual(vector, Vector512.Create((byte)0x80)).ExtractMostSignificantBits();
            if (mask != 0)
            {
                return offset + BitOperations.TrailingZeroCount(mask);
            }

            offset += Vector512<byte>.Count;
        }

        for (var i = offset; i < source.Length; i++)
        {
            if (source[i] >= 0x80)
            {
                return i;
            }
        }

        return -1;
    }

    private static int IndexOfHighBitVector256(ReadOnlySpan<byte> source)
    {
        ref var start = ref MemoryMarshal.GetReference(source);
        var limit = source.Length - Vector256<byte>.Count;
        var offset = 0;
        while (offset <= limit)
        {
            var vector = Vector256.LoadUnsafe(ref start, (nuint)offset);
            var mask = Vector256.GreaterThanOrEqual(vector, Vector256.Create((byte)0x80)).ExtractMostSignificantBits();
            if (mask != 0)
            {
                return offset + BitOperations.TrailingZeroCount(mask);
            }

            offset += Vector256<byte>.Count;
        }

        for (var i = offset; i < source.Length; i++)
        {
            if (source[i] >= 0x80)
            {
                return i;
            }
        }

        return -1;
    }

    private static int IndexOfHighBitVector128(ReadOnlySpan<byte> source)
    {
        ref var start = ref MemoryMarshal.GetReference(source);
        var limit = source.Length - Vector128<byte>.Count;
        var offset = 0;
        while (offset <= limit)
        {
            var vector = Vector128.LoadUnsafe(ref start, (nuint)offset);
            var mask = Vector128.GreaterThanOrEqual(vector, Vector128.Create((byte)0x80)).ExtractMostSignificantBits();
            if (mask != 0)
            {
                return offset + BitOperations.TrailingZeroCount(mask);
            }

            offset += Vector128<byte>.Count;
        }

        for (var i = offset; i < source.Length; i++)
        {
            if (source[i] >= 0x80)
            {
                return i;
            }
        }

        return -1;
    }
}
