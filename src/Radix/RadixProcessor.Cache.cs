using System.Security.Cryptography;
using System.Text;
using Radix.Compilation;
using Radix.Jobs;
using Radix.Runtime.Storage;
using Radix.Templates;

namespace Radix;

public sealed partial class RadixProcessor
{
    private async Task<byte[]> CompileOrReuseAsync(JobRecord record, RadixTemplate template, byte[] source, CancellationToken cancellationToken)
    {
        var cacheKey = CompilationCacheKey("cache/pdf/", source, template, record);
        var auxKey = CompilationCacheKey("cache/aux/", SHA256.HashData(template.Source.Span), template, record);
        if (_store.TryGet(cacheKey, out var cachedId))
        {
            Interlocked.Increment(ref _pdfCacheHits);
            return _store.GetBlob(Encoding.UTF8.GetString(cachedId));
        }

        var compilation = new CompilationOptions
        {
            TexDirectory = record.TexDirectory ?? _options.Compilation.TexDirectory,
            Engine = record.Engine,
            UseLatexmk = record.UseLatexmk,
            Timeout = record.Timeout > TimeSpan.Zero ? record.Timeout : _options.Compilation.Timeout,
            DefaultLanguage = record.DefaultLanguage,
            RequireEmbeddedFonts = record.RequireEmbeddedFonts
        };
        IReadOnlyDictionary<string, byte[]>? auxiliary = null;
        if (_store.TryGet(auxKey, out var auxId))
        {
            auxiliary = AuxiliaryCodec.Decode(_store.GetBlob(Encoding.UTF8.GetString(auxId)));
        }

        var lineMap = record.MapBlob is null ? [] : LineMapCodec.Decode(_store.GetBlob(record.MapBlob));
        var compiled = await _compiler.CompileAsync(source, template.Assets, record.Languages, compilation, lineMap, auxiliary, cancellationToken).ConfigureAwait(false);
        await _store.EvictCacheAsync(DurableStore.EstimateBlobBytes(compiled.Pdf.Length), cancellationToken).ConfigureAwait(false);
        var blob = await _store.PutBlobAsync(compiled.Pdf, cancellationToken).ConfigureAwait(false);
        await _store.PutAsync(cacheKey, Encoding.UTF8.GetBytes(blob), cancellationToken).ConfigureAwait(false);
        var encodedAuxiliary = AuxiliaryCodec.Encode(compiled.Auxiliary);
        await _store.EvictCacheAsync(DurableStore.EstimateBlobBytes(encodedAuxiliary.Length), cancellationToken).ConfigureAwait(false);
        var auxBlob = await _store.PutBlobAsync(encodedAuxiliary, cancellationToken).ConfigureAwait(false);
        await _store.PutAsync(auxKey, Encoding.UTF8.GetBytes(auxBlob), cancellationToken).ConfigureAwait(false);
        return compiled.Pdf;
    }

    private async Task<ParsedTemplate> ParseTemplateAsync(RadixTemplate template, CancellationToken cancellationToken)
    {
        if (template.Source.Length > _options.Limits.MaxTemplateBytes)
        {
            throw new RadixFailureException(RadixErrorCode.ResourceLimit, "The template exceeds the maximum size.");
        }

        var hash = Convert.ToHexString(SHA256.HashData(template.Source.Span));
        if (_parsedCache.TryGetValue(hash, out var cached))
        {
            Interlocked.Increment(ref _parseCacheHits);
            return cached;
        }

        var cacheKey = "cache/parse/" + hash;
        cancellationToken.ThrowIfCancellationRequested();
        if (_store.TryGet(cacheKey, out var stored))
        {
            try
            {
                var decoded = TemplateCodec.Decode(stored);
                _parsedCache.TryAdd(hash, decoded);
                Interlocked.Increment(ref _parseCacheHits);
                return decoded;
            }
            catch (RadixFailureException)
            {
                // A damaged cache entry is ignored and the template is parsed again.
            }
        }

        var parsed = TemplateEngine.Parse(template.Source.ToArray(), _options.Limits.MaxNestingDepth);
        var encoded = TemplateCodec.Encode(parsed);
        await _store.EvictCacheAsync(DurableStore.EstimateRecordBytes(encoded.Length), cancellationToken).ConfigureAwait(false);
        await _store.PutAsync(cacheKey, encoded, cancellationToken).ConfigureAwait(false);
        return _parsedCache.GetOrAdd(hash, parsed);
    }

    private static string CompilationCacheKey(string prefix, byte[] source, RadixTemplate template, JobRecord record)
    {
        // The key covers every input that can change the compiled PDF.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(source);
        foreach (var asset in template.Assets.OrderBy(asset => asset.Key, StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(asset.Key));
            hash.AppendData(asset.Value);
        }

        hash.AppendData(Encoding.UTF8.GetBytes(record.Engine.ToString()));
        hash.AppendData(Encoding.UTF8.GetBytes(record.UseLatexmk ? "latexmk" : "direct"));
        hash.AppendData(Encoding.UTF8.GetBytes(record.TexDirectory ?? string.Empty));
        foreach (var language in record.Languages.OrderBy(language => language, StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(language));
        }

        return prefix + Convert.ToHexString(hash.GetHashAndReset());
    }
}
