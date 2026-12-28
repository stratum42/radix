using System.Text;

namespace Radix.Compilation;

/// <summary>Packs reusable compilation files for durable storage.</summary>
internal static class AuxiliaryCodec
{
    internal static byte[] Encode(IReadOnlyDictionary<string, byte[]> files)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(files.Count);
        foreach (var file in files.OrderBy(file => file.Key, StringComparer.Ordinal))
        {
            writer.Write(file.Key);
            writer.Write(file.Value.Length);
            writer.Write(file.Value);
        }

        return stream.ToArray();
    }

    internal static Dictionary<string, byte[]> Decode(ReadOnlySpan<byte> data)
    {
        using var stream = new MemoryStream(data.ToArray(), writable: false);
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        var count = reader.ReadInt32();
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        for (var index = 0; index < count; index++)
        {
            var name = reader.ReadString();
            var length = reader.ReadInt32();
            files[name] = reader.ReadBytes(length);
        }

        return files;
    }
}
