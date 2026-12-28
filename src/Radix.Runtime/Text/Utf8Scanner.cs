using System.Buffers;
using System.Text;
using System.Numerics;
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

    /// <summary>Finds the next ASCII control byte that cannot be inserted, or -1.</summary>
    internal static int IndexOfControl(ReadOnlySpan<byte> source)
    {
        if (Vector512.IsHardwareAccelerated && source.Length >= Vector512<byte>.Count)
        {
            return IndexOfControlVector512(source);
        }

        if (Vector256.IsHardwareAccelerated && source.Length >= Vector256<byte>.Count)
        {
            return IndexOfControlVector256(source);
        }

        if (Vector128.IsHardwareAccelerated && source.Length >= Vector128<byte>.Count)
        {
            return IndexOfControlVector128(source);
        }

        return IndexOfControlScalar(source);
    }

    /// <summary>Finds the next byte with the high bit set, or -1.</summary>
    internal static int IndexOfNonAscii(ReadOnlySpan<byte> source)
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

    /// <summary>Counts Unicode scalar values in text that is entirely ASCII.</summary>
    internal static int CountAsciiScalars(ReadOnlySpan<char> text)
    {
        if (Vector512.IsHardwareAccelerated && text.Length >= Vector512<ushort>.Count)
        {
            return CountAsciiScalarsVector512(text);
        }

        if (Vector256.IsHardwareAccelerated && text.Length >= Vector256<ushort>.Count)
        {
            return CountAsciiScalarsVector256(text);
        }

        if (Vector128.IsHardwareAccelerated && text.Length >= Vector128<ushort>.Count)
        {
            return CountAsciiScalarsVector128(text);
        }

        return text.Length;
    }

    /// <summary>Validates UTF-8 and returns the first invalid byte offset, or -1 when valid.</summary>
    internal static int IndexOfInvalidUtf8(ReadOnlySpan<byte> source)
    {
        var invalidLead = IndexOfInvalidLead(source);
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

            var lead = source[offset];
            if (lead is >= 0x80 and <= 0xBF || (invalidLead >= 0 && offset == invalidLead))
            {
                return offset;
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

    private static int IndexOfInvalidLead(ReadOnlySpan<byte> source)
    {
        if (Vector512.IsHardwareAccelerated && source.Length >= Vector512<byte>.Count)
        {
            return IndexOfInvalidLeadVector512(source);
        }

        if (Vector256.IsHardwareAccelerated && source.Length >= Vector256<byte>.Count)
        {
            return IndexOfInvalidLeadVector256(source);
        }

        if (Vector128.IsHardwareAccelerated && source.Length >= Vector128<byte>.Count)
        {
            return IndexOfInvalidLeadVector128(source);
        }

        return IndexOfInvalidLeadScalar(source);
    }

    private static int IndexOfInvalidLeadScalar(ReadOnlySpan<byte> source)
    {
        for (var i = 0; i < source.Length; i++)
        {
            var value = source[i];
            if (value is 0xC0 or 0xC1 || value >= 0xF5)
            {
                return i;
            }
        }

        return -1;
    }

    private static int IndexOfControlScalar(ReadOnlySpan<byte> source)
    {
        for (var i = 0; i < source.Length; i++)
        {
            if (IsRejectedControl(source[i]))
            {
                return i;
            }
        }

        return -1;
    }

    private static bool IsRejectedControl(byte value) =>
        (value < 0x20 && value != 0x09 && value != 0x0A && value != 0x0D) || value == 0x7F;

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

    private static int IndexOfControlVector512(ReadOnlySpan<byte> source)
    {
        ref var start = ref MemoryMarshal.GetReference(source);
        var limit = source.Length - Vector512<byte>.Count;
        var offset = 0;
        while (offset <= limit)
        {
            var vector = Vector512.LoadUnsafe(ref start, (nuint)offset);
            var mask = ControlMask512(vector);
            if (mask != 0)
            {
                return offset + BitOperations.TrailingZeroCount(mask);
            }

            offset += Vector512<byte>.Count;
        }

        var tail = IndexOfControlScalar(source[offset..]);
        return tail < 0 ? -1 : offset + tail;
    }

    private static int IndexOfControlVector256(ReadOnlySpan<byte> source)
    {
        ref var start = ref MemoryMarshal.GetReference(source);
        var limit = source.Length - Vector256<byte>.Count;
        var offset = 0;
        while (offset <= limit)
        {
            var vector = Vector256.LoadUnsafe(ref start, (nuint)offset);
            var mask = ControlMask256(vector);
            if (mask != 0)
            {
                return offset + BitOperations.TrailingZeroCount(mask);
            }

            offset += Vector256<byte>.Count;
        }

        var tail = IndexOfControlScalar(source[offset..]);
        return tail < 0 ? -1 : offset + tail;
    }

    private static int IndexOfControlVector128(ReadOnlySpan<byte> source)
    {
        ref var start = ref MemoryMarshal.GetReference(source);
        var limit = source.Length - Vector128<byte>.Count;
        var offset = 0;
        while (offset <= limit)
        {
            var vector = Vector128.LoadUnsafe(ref start, (nuint)offset);
            var mask = ControlMask128(vector);
            if (mask != 0)
            {
                return offset + BitOperations.TrailingZeroCount(mask);
            }

            offset += Vector128<byte>.Count;
        }

        var tail = IndexOfControlScalar(source[offset..]);
        return tail < 0 ? -1 : offset + tail;
    }

    private static ulong ControlMask512(Vector512<byte> vector)
    {
        var below = Vector512.LessThan(vector, Vector512.Create((byte)0x20));
        below &= ~Vector512.Equals(vector, Vector512.Create((byte)0x09));
        below &= ~Vector512.Equals(vector, Vector512.Create((byte)0x0A));
        below &= ~Vector512.Equals(vector, Vector512.Create((byte)0x0D));
        below |= Vector512.Equals(vector, Vector512.Create((byte)0x7F));
        return below.ExtractMostSignificantBits();
    }

    private static uint ControlMask256(Vector256<byte> vector)
    {
        var below = Vector256.LessThan(vector, Vector256.Create((byte)0x20));
        below &= ~Vector256.Equals(vector, Vector256.Create((byte)0x09));
        below &= ~Vector256.Equals(vector, Vector256.Create((byte)0x0A));
        below &= ~Vector256.Equals(vector, Vector256.Create((byte)0x0D));
        below |= Vector256.Equals(vector, Vector256.Create((byte)0x7F));
        return below.ExtractMostSignificantBits();
    }

    private static uint ControlMask128(Vector128<byte> vector)
    {
        var below = Vector128.LessThan(vector, Vector128.Create((byte)0x20));
        below &= ~Vector128.Equals(vector, Vector128.Create((byte)0x09));
        below &= ~Vector128.Equals(vector, Vector128.Create((byte)0x0A));
        below &= ~Vector128.Equals(vector, Vector128.Create((byte)0x0D));
        below |= Vector128.Equals(vector, Vector128.Create((byte)0x7F));
        return below.ExtractMostSignificantBits();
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

    private static int IndexOfInvalidLeadVector512(ReadOnlySpan<byte> source)
    {
        ref var start = ref MemoryMarshal.GetReference(source);
        var limit = source.Length - Vector512<byte>.Count;
        var offset = 0;
        while (offset <= limit)
        {
            var vector = Vector512.LoadUnsafe(ref start, (nuint)offset);
            var mask = InvalidLeadMask512(vector);
            if (mask != 0)
            {
                return offset + BitOperations.TrailingZeroCount(mask);
            }

            offset += Vector512<byte>.Count;
        }

        var tail = IndexOfInvalidLeadScalar(source[offset..]);
        return tail < 0 ? -1 : offset + tail;
    }

    private static int IndexOfInvalidLeadVector256(ReadOnlySpan<byte> source)
    {
        ref var start = ref MemoryMarshal.GetReference(source);
        var limit = source.Length - Vector256<byte>.Count;
        var offset = 0;
        while (offset <= limit)
        {
            var vector = Vector256.LoadUnsafe(ref start, (nuint)offset);
            var mask = InvalidLeadMask256(vector);
            if (mask != 0)
            {
                return offset + BitOperations.TrailingZeroCount(mask);
            }

            offset += Vector256<byte>.Count;
        }

        var tail = IndexOfInvalidLeadScalar(source[offset..]);
        return tail < 0 ? -1 : offset + tail;
    }

    private static int IndexOfInvalidLeadVector128(ReadOnlySpan<byte> source)
    {
        ref var start = ref MemoryMarshal.GetReference(source);
        var limit = source.Length - Vector128<byte>.Count;
        var offset = 0;
        while (offset <= limit)
        {
            var vector = Vector128.LoadUnsafe(ref start, (nuint)offset);
            var mask = InvalidLeadMask128(vector);
            if (mask != 0)
            {
                return offset + BitOperations.TrailingZeroCount(mask);
            }

            offset += Vector128<byte>.Count;
        }

        var tail = IndexOfInvalidLeadScalar(source[offset..]);
        return tail < 0 ? -1 : offset + tail;
    }

    private static ulong InvalidLeadMask512(Vector512<byte> vector)
    {
        var mask = Vector512.Equals(vector, Vector512.Create((byte)0xC0));
        mask |= Vector512.Equals(vector, Vector512.Create((byte)0xC1));
        mask |= Vector512.GreaterThanOrEqual(vector, Vector512.Create((byte)0xF5));
        return mask.ExtractMostSignificantBits();
    }

    private static uint InvalidLeadMask256(Vector256<byte> vector)
    {
        var mask = Vector256.Equals(vector, Vector256.Create((byte)0xC0));
        mask |= Vector256.Equals(vector, Vector256.Create((byte)0xC1));
        mask |= Vector256.GreaterThanOrEqual(vector, Vector256.Create((byte)0xF5));
        return mask.ExtractMostSignificantBits();
    }

    private static uint InvalidLeadMask128(Vector128<byte> vector)
    {
        var mask = Vector128.Equals(vector, Vector128.Create((byte)0xC0));
        mask |= Vector128.Equals(vector, Vector128.Create((byte)0xC1));
        mask |= Vector128.GreaterThanOrEqual(vector, Vector128.Create((byte)0xF5));
        return mask.ExtractMostSignificantBits();
    }

    private static int CountAsciiScalarsVector512(ReadOnlySpan<char> text)
    {
        ref var start = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<char, ushort>(text));
        var limit = text.Length - Vector512<ushort>.Count;
        var offset = 0;
        while (offset <= limit)
        {
            var vector = Vector512.LoadUnsafe(ref start, (nuint)offset);
            var mask = Vector512.GreaterThanOrEqual(vector, Vector512.Create((ushort)0x80)).ExtractMostSignificantBits();
            if (mask != 0)
            {
                return text.Length;
            }

            offset += Vector512<ushort>.Count;
        }

        return text.Length;
    }

    private static int CountAsciiScalarsVector256(ReadOnlySpan<char> text)
    {
        ref var start = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<char, ushort>(text));
        var limit = text.Length - Vector256<ushort>.Count;
        var offset = 0;
        while (offset <= limit)
        {
            var vector = Vector256.LoadUnsafe(ref start, (nuint)offset);
            var mask = Vector256.GreaterThanOrEqual(vector, Vector256.Create((ushort)0x80)).ExtractMostSignificantBits();
            if (mask != 0)
            {
                return text.Length;
            }

            offset += Vector256<ushort>.Count;
        }

        return text.Length;
    }

    private static int CountAsciiScalarsVector128(ReadOnlySpan<char> text)
    {
        ref var start = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<char, ushort>(text));
        var limit = text.Length - Vector128<ushort>.Count;
        var offset = 0;
        while (offset <= limit)
        {
            var vector = Vector128.LoadUnsafe(ref start, (nuint)offset);
            var mask = Vector128.GreaterThanOrEqual(vector, Vector128.Create((ushort)0x80)).ExtractMostSignificantBits();
            if (mask != 0)
            {
                return text.Length;
            }

            offset += Vector128<ushort>.Count;
        }

        return text.Length;
    }
}
