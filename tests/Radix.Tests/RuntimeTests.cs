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
        Assert.True(Utf8Scanner.IndexOfInvalidUtf8([0xC0, 0x80]) >= 0);
        Assert.Equal(0, Utf8Scanner.IndexOfInvalidUtf8([0x80]));
    }

    [Theory]
    [InlineData("plain text", -1)]
    [InlineData("tab\there", -1)]
    [InlineData("line\nbreak", -1)]
    [InlineData("bell\u0007here", 4)]
    [InlineData("del\u007fhere", 3)]
    public void ControlScanFindsRejectedBytes(string text, int expected)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        Assert.Equal(expected, Utf8Scanner.IndexOfControl(bytes));
        var scalar = -1;
        for (var i = 0; i < bytes.Length; i++)
        {
            var value = bytes[i];
            if ((value < 0x20 && value != 0x09 && value != 0x0A && value != 0x0D) || value == 0x7F)
            {
                scalar = i;
                break;
            }
        }

        Assert.Equal(scalar, Utf8Scanner.IndexOfControl(bytes));
    }

    [Fact]
    public void ControlScanMatchesScalarSearchOnLongInput()
    {
        var bytes = Encoding.UTF8.GetBytes(new string('a', 200) + "\u0001" + new string('b', 40));
        Assert.Equal(200, Utf8Scanner.IndexOfControl(bytes));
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
