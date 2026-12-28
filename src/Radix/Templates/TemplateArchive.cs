using System.Text;

namespace Radix;

/// <summary>Packs a template and its assets for durable storage.</summary>
internal static class TemplateArchive
{
    internal static byte[] Pack(RadixTemplate template)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(template.RootName);
            writer.Write(template.Source.Length);
            writer.Write(template.Source.Span);
            writer.Write(template.Assets.Count);
            foreach (var asset in template.Assets.OrderBy(asset => asset.Key, StringComparer.Ordinal))
            {
                writer.Write(asset.Key);
                writer.Write(asset.Value.Length);
                writer.Write(asset.Value);
            }
        }

        return stream.ToArray();
    }

    internal static RadixTemplate Unpack(byte[] data)
    {
        using var stream = new MemoryStream(data, writable: false);
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        var root = reader.ReadString();
        var source = reader.ReadBytes(reader.ReadInt32());
        var assetCount = reader.ReadInt32();
        var assets = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        for (var index = 0; index < assetCount; index++)
        {
            var name = reader.ReadString();
            assets[name] = reader.ReadBytes(reader.ReadInt32());
        }

        return RadixTemplate.Create(source, assets, root);
    }
}
