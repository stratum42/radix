using System.Buffers.Binary;

namespace Radix.Compilation;

/// <summary>Serializes a generated-line to template-location map.</summary>
internal static class LineMapCodec
{
    private const int EntrySize = sizeof(int) * 3;

    internal static byte[] Encode(ReadOnlySpan<SourceLocation> lineMap)
    {
        var bytes = new byte[lineMap.Length * EntrySize];
        for (var index = 0; index < lineMap.Length; index++)
        {
            var offset = index * EntrySize;
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), lineMap[index].Line);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset + sizeof(int)), lineMap[index].Column);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset + (sizeof(int) * 2)), lineMap[index].Offset);
        }

        return bytes;
    }

    internal static SourceLocation[] Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length % EntrySize != 0)
        {
            throw new RadixFailureException(RadixErrorCode.StorageCorruption, "A stored source map is invalid.");
        }

        var map = new SourceLocation[data.Length / EntrySize];
        for (var index = 0; index < map.Length; index++)
        {
            var offset = index * EntrySize;
            map[index] = new SourceLocation(
                BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset)),
                BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + sizeof(int))),
                BinaryPrimitives.ReadInt32LittleEndian(data.Slice(offset + (sizeof(int) * 2))));
        }

        return map;
    }
}
