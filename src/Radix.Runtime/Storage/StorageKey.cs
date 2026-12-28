using System.Security.Cryptography;

namespace Radix.Runtime.Storage;

/// <summary>Loads or creates the key used to encrypt stored document data.</summary>
internal static class StorageKey
{
    internal const int KeySize = 32;

    internal static byte[] LoadOrCreate(string dataDirectory, ReadOnlyMemory<byte>? suppliedKey)
    {
        if (suppliedKey is { } key)
        {
            if (key.Length != KeySize)
            {
                throw new RadixFailureException(
                    RadixErrorCode.Configuration,
                    $"The storage encryption key must be {KeySize} bytes.");
            }

            return key.ToArray();
        }

        Directory.CreateDirectory(dataDirectory);
        var path = Path.Combine(dataDirectory, "storage.key");
        if (File.Exists(path))
        {
            var existing = File.ReadAllBytes(path);
            if (existing.Length != KeySize)
            {
                throw new RadixFailureException(RadixErrorCode.StorageCorruption, "The stored encryption key is invalid.");
            }

            return existing;
        }

        var generated = RandomNumberGenerator.GetBytes(KeySize);
        var temporary = path + ".tmp";
        File.WriteAllBytes(temporary, generated);
        RestrictPermissions(temporary);
        File.Move(temporary, path, overwrite: false);
        RestrictPermissions(path);
        return generated;
    }

    private static void RestrictPermissions(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }
}
