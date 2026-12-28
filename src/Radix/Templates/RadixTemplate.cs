using System.IO.Compression;
using System.Text;
using Radix.Runtime.Text;

namespace Radix;

/// <summary>A LaTeX template and its optional supporting files.</summary>
public sealed class RadixTemplate
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private RadixTemplate(byte[] source, IReadOnlyDictionary<string, byte[]> assets, string rootName)
    {
        Source = source;
        Assets = assets;
        RootName = rootName;
    }

    /// <summary>Gets the UTF-8 template source.</summary>
    public ReadOnlyMemory<byte> Source { get; }

    /// <summary>Gets supporting files keyed by relative path.</summary>
    public IReadOnlyDictionary<string, byte[]> Assets { get; }

    /// <summary>Gets the root template file name.</summary>
    public string RootName { get; }

    /// <summary>Creates a template from text.</summary>
    public static RadixTemplate FromText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            return FromUtf8(StrictUtf8.GetBytes(text));
        }
        catch (EncoderFallbackException exception)
        {
            throw new ArgumentException("The template contains an unpaired surrogate.", nameof(text), exception);
        }
    }

    /// <summary>Restores a template from stored source and assets.</summary>
    internal static RadixTemplate Create(byte[] source, IReadOnlyDictionary<string, byte[]> assets, string rootName)
    {
        if (Utf8Scanner.IndexOfInvalidUtf8(source) >= 0)
        {
            throw new RadixFailureException(RadixErrorCode.TemplateInput, "The template is not valid UTF-8.");
        }

        return new RadixTemplate(source, assets, rootName);
    }

    /// <summary>Creates a template from UTF-8 bytes.</summary>
    public static RadixTemplate FromUtf8(ReadOnlySpan<byte> source)
    {
        if (Utf8Scanner.IndexOfInvalidUtf8(source) >= 0)
        {
            throw new RadixFailureException(RadixErrorCode.TemplateInput, "The template is not valid UTF-8.");
        }

        return new RadixTemplate(source.ToArray(), new Dictionary<string, byte[]>(StringComparer.Ordinal), "main.tex");
    }

    /// <summary>Reads a template from a stream.</summary>
    public static async Task<RadixTemplate> FromStreamAsync(Stream stream, RadixConfiguration configuration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(configuration);
        var bytes = await ReadBoundedAsync(stream, configuration.Limits.MaxTemplateBytes, cancellationToken).ConfigureAwait(false);
        return FromUtf8(bytes);
    }

    /// <summary>Creates a template from a ZIP archive.</summary>
    public static RadixTemplate FromZip(ReadOnlySpan<byte> archive, RadixConfiguration configuration, string rootName = "main.tex")
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var limits = configuration.Limits;
        if (archive.Length > limits.MaxArchiveBytes)
        {
            throw new RadixFailureException(RadixErrorCode.ResourceLimit, "The template archive exceeds the maximum size.");
        }

        using var stream = new MemoryStream(archive.ToArray(), writable: false);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
        if (zip.Entries.Count > limits.MaxArchiveEntries)
        {
            throw new RadixFailureException(RadixErrorCode.ResourceLimit, "The template archive contains too many entries.");
        }

        var assets = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        byte[]? source = null;
        long expanded = 0;
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name))
            {
                continue;
            }

            var path = NormalizeEntry(entry.FullName);
            if (entry.CompressedLength > 0 && entry.Length / Math.Max(1, entry.CompressedLength) > limits.MaxCompressionRatio)
            {
                throw new RadixFailureException(RadixErrorCode.ResourceLimit, "The template archive exceeds the maximum compression ratio.");
            }

            using var entryStream = entry.Open();
            var bytes = ReadBounded(entryStream, limits.MaxArchiveExpandedBytes);
            expanded += bytes.Length;
            if (expanded > limits.MaxArchiveExpandedBytes)
            {
                throw new RadixFailureException(RadixErrorCode.ResourceLimit, "The expanded template archive exceeds the maximum size.");
            }

            if (string.Equals(path, rootName, StringComparison.Ordinal))
            {
                if (Utf8Scanner.IndexOfInvalidUtf8(bytes) >= 0)
                {
                    throw new RadixFailureException(RadixErrorCode.TemplateInput, "The template is not valid UTF-8.");
                }

                source = bytes;
            }
            else
            {
                assets[path] = bytes;
            }
        }

        if (source is null)
        {
            throw new RadixFailureException(RadixErrorCode.TemplateInput, $"The archive does not contain '{rootName}'.");
        }

        if (source.Length > limits.MaxTemplateBytes)
        {
            throw new RadixFailureException(RadixErrorCode.ResourceLimit, "The template exceeds the maximum size.");
        }

        return new RadixTemplate(source, assets, rootName);
    }

    private static string NormalizeEntry(string name)
    {
        var path = name.Replace('\\', '/');
        if (path.StartsWith('/') || path.Contains("..", StringComparison.Ordinal) || Path.IsPathRooted(path))
        {
            throw new RadixFailureException(RadixErrorCode.TemplateInput, "The archive contains an unsafe path.");
        }

        return path;
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, int maxBytes, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (true)
        {
            var read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            if (buffer.Length + read > maxBytes)
            {
                throw new RadixFailureException(RadixErrorCode.ResourceLimit, "The template exceeds the maximum size.");
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private static byte[] ReadBounded(Stream stream, int maxBytes)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (true)
        {
            var read = stream.Read(chunk, 0, chunk.Length);
            if (read == 0)
            {
                break;
            }

            if (buffer.Length + read > maxBytes)
            {
                throw new RadixFailureException(RadixErrorCode.ResourceLimit, "The template archive exceeds the maximum expanded size.");
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }
}
