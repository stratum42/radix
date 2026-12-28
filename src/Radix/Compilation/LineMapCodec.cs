using System.Buffers.Binary;

namespace Radix.Compilation;

/// <summary>Serializes a generated-line to template-line map.</summary>
internal static class LineMapCodec
{
    internal static byte[] Encode(ReadOnlySpan<int> lineMap)
    {
        var bytes = new byte[lineMap.Length * sizeof(int)];
        for (var index = 0; index < lineMap.Length; index++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(index * sizeof(int)), lineMap[index]);
        }

        return bytes;
    }

    internal static int[] Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length % sizeof(int) != 0)
        {
            throw new RadixFailureException(RadixErrorCode.StorageCorruption, "A stored source map is invalid.");
        }

        var map = new int[data.Length / sizeof(int)];
        for (var index = 0; index < map.Length; index++)
        {
            map[index] = BinaryPrimitives.ReadInt32LittleEndian(data.Slice(index * sizeof(int)));
        }

        return map;
    }
}
