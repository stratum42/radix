using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace Radix.Runtime.Storage;

/// <summary>Encrypts and authenticates stored records with AES-GCM.</summary>
internal sealed class RecordCipher : IDisposable
{
    private const byte Version = 1;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private readonly byte[] _key;
    private readonly ConcurrentBag<AesGcm> _pool = new();
    private int _disposed;

    internal RecordCipher(ReadOnlySpan<byte> key)
    {
        _key = key.ToArray();
    }

    internal byte[] Encrypt(string key, ReadOnlySpan<byte> plaintext)
    {
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagSize];
        var associated = Encoding.UTF8.GetBytes(key);
        var aes = Rent();
        try
        {
            aes.Encrypt(nonce, plaintext, ciphertext, tag, associated);
        }
        finally
        {
            Return(aes);
        }

        var output = new byte[1 + NonceSize + TagSize + ciphertext.Length];
        output[0] = Version;
        nonce.CopyTo(output, 1);
        tag.CopyTo(output, 1 + NonceSize);
        ciphertext.CopyTo(output, 1 + NonceSize + TagSize);
        return output;
    }

    internal byte[] Decrypt(string key, ReadOnlySpan<byte> record)
    {
        if (record.Length < 1 + NonceSize + TagSize || record[0] != Version)
        {
            throw new RadixFailureException(RadixErrorCode.StorageCorruption, "A stored record has an invalid format.");
        }

        var nonce = record.Slice(1, NonceSize);
        var tag = record.Slice(1 + NonceSize, TagSize);
        var ciphertext = record[(1 + NonceSize + TagSize)..];
        var plaintext = new byte[ciphertext.Length];
        var associated = Encoding.UTF8.GetBytes(key);
        var aes = Rent();
        try
        {
            aes.Decrypt(nonce, ciphertext, tag, plaintext, associated);
        }
        catch (CryptographicException)
        {
            throw new RadixFailureException(
                RadixErrorCode.StorageCorruption,
                "A stored record failed its integrity check.");
        }
        finally
        {
            Return(aes);
        }

        return plaintext;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        while (_pool.TryTake(out var aes))
        {
            aes.Dispose();
        }

        CryptographicOperations.ZeroMemory(_key);
    }

    private AesGcm Rent() => _pool.TryTake(out var aes) ? aes : new AesGcm(_key, TagSize);

    private void Return(AesGcm aes)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            aes.Dispose();
            return;
        }

        _pool.Add(aes);
    }
}
