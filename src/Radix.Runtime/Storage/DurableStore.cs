using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using ZoneTree;
using ZoneTree.Options;
using ZoneTree.Transactional;

namespace Radix.Runtime.Storage;

/// <summary>Durable, encrypted storage for jobs, artifacts, caches, and results.</summary>
internal sealed class DurableStore : IDisposable
{
    private const int ChunkSize = 256 * 1024;
    private const int RecordOverhead = 29;
    private const string UsageKey = "meta/usage";
    private readonly ITransactionalZoneTree<string, byte[]> _tree;
    private readonly IMaintainer _maintainer;
    private readonly RecordCipher _cipher;
    private readonly long _maxBytes;
    private readonly object _usageGate = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private long _usedBytes;
    private int _disposed;

    internal DurableStore(string dataDirectory, ReadOnlyMemory<byte>? encryptionKey, long maxBytes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        Directory.CreateDirectory(dataDirectory);
        _maxBytes = maxBytes;
        _cipher = new RecordCipher(StorageKey.LoadOrCreate(dataDirectory, encryptionKey));
        _tree = new ZoneTreeFactory<string, byte[]>()
            .SetDataDirectory(Path.Combine(dataDirectory, "tree"))
            .ConfigureWriteAheadLogOptions(options => options.Mode = WriteAheadLogMode.Private)
            .OpenOrCreateTransactional();
        _maintainer = _tree.CreateMaintainer();
        _usedBytes = ReadUsage();
    }

    internal long UsedBytes => Interlocked.Read(ref _usedBytes);

    internal bool TryGet(string key, out byte[] value)
    {
        using var transaction = _tree.BeginReadOnlyTransaction();
        if (!transaction.TryGet(key, out var encrypted))
        {
            value = [];
            return false;
        }

        value = _cipher.Decrypt(key, encrypted);
        return true;
    }

    /// <summary>Reads and decrypts a record without occupying the caller during storage I/O.</summary>
    internal Task<(bool Found, byte[] Value)> TryGetAsync(string key, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var found = TryGet(key, out var value);
            return (found, value);
        }, cancellationToken);

    internal async Task PutAsync(string key, ReadOnlyMemory<byte> value, CancellationToken cancellationToken)
    {
        var encrypted = _cipher.Encrypt(key, value.Span);
        await CommitAsync(transaction =>
        {
            var previous = 0;
            if (transaction.TryGet(key, out var existing))
            {
                previous = existing.Length;
            }

            Reserve(encrypted.Length - previous);
            transaction.Upsert(key, encrypted);
            WriteUsage(transaction);
        }, cancellationToken).ConfigureAwait(false);
    }

    internal async Task DeleteAsync(string key, CancellationToken cancellationToken)
    {
        await CommitAsync(transaction =>
        {
            if (transaction.TryGet(key, out var existing))
            {
                Release(existing.Length);
                transaction.Delete(key);
                WriteUsage(transaction);
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<string> PutBlobAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        var blobId = Guid.NewGuid().ToString("N");
        var chunkCount = data.Length == 0 ? 0 : (data.Length + ChunkSize - 1) / ChunkSize;
        var manifest = new byte[4 + 8 + 32];
        BinaryPrimitives.WriteInt32LittleEndian(manifest, chunkCount);
        BinaryPrimitives.WriteInt64LittleEndian(manifest.AsSpan(4), data.Length);
        SHA256.HashData(data.Span, manifest.AsSpan(12));

        await CommitAsync(transaction =>
        {
            var manifestKey = BlobManifestKey(blobId);
            var encryptedManifest = _cipher.Encrypt(manifestKey, manifest);
            Reserve(encryptedManifest.Length);
            transaction.Upsert(manifestKey, encryptedManifest);

            for (var index = 0; index < chunkCount; index++)
            {
                var start = index * ChunkSize;
                var length = Math.Min(ChunkSize, data.Length - start);
                var chunkKey = BlobChunkKey(blobId, index);
                var encrypted = _cipher.Encrypt(chunkKey, data.Span.Slice(start, length));
                Reserve(encrypted.Length);
                transaction.Upsert(chunkKey, encrypted);
            }

            WriteUsage(transaction);
        }, cancellationToken).ConfigureAwait(false);

        return blobId;
    }

    internal byte[] GetBlob(string blobId)
    {
        using var transaction = _tree.BeginReadOnlyTransaction();
        var manifestKey = BlobManifestKey(blobId);
        if (!transaction.TryGet(manifestKey, out var encryptedManifest))
        {
            throw new RadixFailureException(RadixErrorCode.StorageCorruption, "A stored artifact is missing.");
        }

        var manifest = _cipher.Decrypt(manifestKey, encryptedManifest);
        if (manifest.Length != 44)
        {
            throw new RadixFailureException(RadixErrorCode.StorageCorruption, "A stored artifact manifest is invalid.");
        }

        var chunkCount = BinaryPrimitives.ReadInt32LittleEndian(manifest);
        var length = BinaryPrimitives.ReadInt64LittleEndian(manifest.AsSpan(4));
        if (chunkCount < 0 || length < 0 || length > int.MaxValue)
        {
            throw new RadixFailureException(RadixErrorCode.StorageCorruption, "A stored artifact manifest is invalid.");
        }

        var output = new byte[length];
        var offset = 0;
        for (var index = 0; index < chunkCount; index++)
        {
            var chunkKey = BlobChunkKey(blobId, index);
            if (!transaction.TryGet(chunkKey, out var encrypted))
            {
                throw new RadixFailureException(RadixErrorCode.StorageCorruption, "A stored artifact chunk is missing.");
            }

            var chunk = _cipher.Decrypt(chunkKey, encrypted);
            if (offset + chunk.Length > output.Length)
            {
                throw new RadixFailureException(RadixErrorCode.StorageCorruption, "A stored artifact is longer than its manifest.");
            }

            chunk.CopyTo(output, offset);
            offset += chunk.Length;
        }

        if (offset != output.Length || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(output), manifest.AsSpan(12)))
        {
            throw new RadixFailureException(RadixErrorCode.StorageCorruption, "A stored artifact failed its integrity check.");
        }

        return output;
    }

    /// <summary>Materializes a blob without occupying the caller during storage I/O.</summary>
    internal Task<byte[]> GetBlobAsync(string blobId, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return GetBlob(blobId);
        }, cancellationToken);

    internal async Task DeleteBlobAsync(string blobId, CancellationToken cancellationToken)
    {
        await CommitAsync(transaction =>
        {
            var manifestKey = BlobManifestKey(blobId);
            if (!transaction.TryGet(manifestKey, out var encryptedManifest))
            {
                return;
            }

            var manifest = _cipher.Decrypt(manifestKey, encryptedManifest);
            var chunkCount = manifest.Length >= 4 ? BinaryPrimitives.ReadInt32LittleEndian(manifest) : 0;
            Release(encryptedManifest.Length);
            transaction.Delete(manifestKey);
            for (var index = 0; index < chunkCount; index++)
            {
                var chunkKey = BlobChunkKey(blobId, index);
                if (transaction.TryGet(chunkKey, out var encrypted))
                {
                    Release(encrypted.Length);
                    transaction.Delete(chunkKey);
                }
            }

            WriteUsage(transaction);
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Estimates the encrypted size of one stored record.</summary>
    internal static int EstimateRecordBytes(int plaintextLength) => plaintextLength + RecordOverhead;

    /// <summary>Estimates the encrypted size of a chunked blob.</summary>
    internal static int EstimateBlobBytes(int plaintextLength)
    {
        var chunkCount = plaintextLength == 0 ? 0 : (plaintextLength + ChunkSize - 1) / ChunkSize;
        var total = EstimateRecordBytes(44);
        for (var index = 0; index < chunkCount; index++)
        {
            var start = index * ChunkSize;
            total += EstimateRecordBytes(Math.Min(ChunkSize, plaintextLength - start));
        }

        return total;
    }

    /// <summary>Deletes cached records until the requested number of bytes can be stored.</summary>
    internal async Task EvictCacheAsync(int requiredBytes, CancellationToken cancellationToken)
    {
        if (requiredBytes <= 0 || Interlocked.Read(ref _usedBytes) + requiredBytes <= _maxBytes)
        {
            return;
        }

        foreach (var key in ScanKeys("cache/"))
        {
            if (Interlocked.Read(ref _usedBytes) + requiredBytes <= _maxBytes)
            {
                return;
            }

            if (key.StartsWith("cache/pdf/", StringComparison.Ordinal) ||
                key.StartsWith("cache/aux/", StringComparison.Ordinal) ||
                key.StartsWith("cache/parse/", StringComparison.Ordinal))
            {
                if (TryGet(key, out var value) && value.Length > 0 && (key.StartsWith("cache/pdf/", StringComparison.Ordinal) || key.StartsWith("cache/aux/", StringComparison.Ordinal)))
                {
                    var blobId = Encoding.UTF8.GetString(value);
                    await DeleteBlobAsync(blobId, cancellationToken).ConfigureAwait(false);
                }

                await DeleteAsync(key, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    internal IReadOnlyList<string> ScanKeys(string prefix)
    {
        using var transaction = _tree.BeginReadOnlyTransaction();
        var keys = new List<string>();
        foreach (var pair in transaction.Range(prefix, prefix + "\uffff"))
        {
            if (!pair.Key.StartsWith(prefix, StringComparison.Ordinal))
            {
                break;
            }

            keys.Add(pair.Key);
        }

        return keys;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _maintainer.Dispose();
        _tree.Dispose();
        _cipher.Dispose();
        _writeLock.Dispose();
    }

    private async Task CommitAsync(Action<ITransaction<string, byte[]>> action, CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            for (var attempt = 0; attempt < 8; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var usageBefore = Interlocked.Read(ref _usedBytes);
                var transaction = _tree.BeginTransaction(TransactionIsolationLevel.Serializable);
                try
                {
                    action(transaction);
                    if (await transaction.TryCommitDurableAsync(cancellationToken).ConfigureAwait(false))
                    {
                        return;
                    }
                }
                catch
                {
                    transaction.Rollback();
                    Interlocked.Exchange(ref _usedBytes, usageBefore);
                    throw;
                }
                finally
                {
                    transaction.Dispose();
                }

                Interlocked.Exchange(ref _usedBytes, usageBefore);
            }

            throw new RadixFailureException(
                new RadixError(RadixErrorCode.Storage, "The storage transaction could not be committed.", IsTransient: true));
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private long ReadUsage()
    {
        using var transaction = _tree.BeginReadOnlyTransaction();
        if (!transaction.TryGet(UsageKey, out var encrypted))
        {
            return 0;
        }

        var plain = _cipher.Decrypt(UsageKey, encrypted);
        return plain.Length == 8 ? BinaryPrimitives.ReadInt64LittleEndian(plain) : 0;
    }

    private void WriteUsage(ITransaction<string, byte[]> transaction)
    {
        var plain = new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(plain, Interlocked.Read(ref _usedBytes));
        transaction.Upsert(UsageKey, _cipher.Encrypt(UsageKey, plain));
    }

    private void Reserve(int bytes)
    {
        if (bytes <= 0)
        {
            if (bytes < 0)
            {
                Release(-bytes);
            }

            return;
        }

        lock (_usageGate)
        {
            if (_usedBytes + bytes > _maxBytes)
            {
                throw new RadixFailureException(RadixErrorCode.ResourceLimit, "The storage limit has been reached.");
            }

            _usedBytes += bytes;
        }
    }

    private void Release(int bytes)
    {
        lock (_usageGate)
        {
            _usedBytes = Math.Max(0, _usedBytes - bytes);
        }
    }

    private static string BlobManifestKey(string blobId) => $"blob/{blobId}/manifest";

    private static string BlobChunkKey(string blobId, int index) => $"blob/{blobId}/{index:D8}";
}
