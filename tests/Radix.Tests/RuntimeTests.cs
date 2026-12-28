using System.Text;
using Radix.Runtime.Storage;
using Radix.Runtime.Text;

namespace Radix.Tests;

public sealed class RuntimeTests
{
    [Theory]
    [InlineData("plain text")]
    [InlineData("café")]
    [InlineData("a\\b{c}")]
    public void Utf8ScannerMatchesScalarSearch(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text + "\\tail");
        var simd = Utf8Scanner.IndexOfDelimiter(bytes);
        var scalar = bytes.AsSpan().IndexOfAny("\\{}%$#_&~^\r\n\t"u8);
        Assert.Equal(scalar, simd);
        Assert.Equal(-1, Utf8Scanner.IndexOfInvalidUtf8(Encoding.UTF8.GetBytes(text)));
    }

    [Fact]
    public void InvalidUtf8IsDetected()
    {
        Assert.True(Utf8Scanner.IndexOfInvalidUtf8([0xC3, 0x28]) >= 0);
    }

    [Fact]
    public async Task StoreRoundTripsEncryptedBlobs()
    {
        var directory = Path.Combine(Path.GetTempPath(), "radix-store-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var store = new DurableStore(directory, null, 8 * 1024 * 1024);
            var payload = Encoding.UTF8.GetBytes(new string('x', 300_000));
            var blob = await store.PutBlobAsync(payload, CancellationToken.None);
            Assert.Equal(payload, store.GetBlob(blob));
            await store.PutAsync("job/one", "value"u8.ToArray(), CancellationToken.None);
            Assert.True(store.TryGet("job/one", out var value));
            Assert.Equal("value", Encoding.UTF8.GetString(value));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
