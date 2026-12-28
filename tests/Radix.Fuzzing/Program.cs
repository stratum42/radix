using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Radix;
using Radix.Compilation;
using Radix.Runtime.Text;
using Radix.Templates;

var iterations = args.Length > 0 && int.TryParse(args[0], out var parsed) ? parsed : 200_000;
var seed = args.Length > 1 && int.TryParse(args[1], out var parsedSeed) ? parsedSeed : 20261228;
var random = new Random(seed);
var failures = 0;

for (var i = 0; i < iterations; i++)
{
    try
    {
        FuzzUtf8(random);
        FuzzTemplate(random);
        FuzzJson(random);
        FuzzZip(random);
        FuzzRoundTrips(random);
    }
    catch (Exception exception) when (exception is not RadixFailureException and not ArgumentException)
    {
        failures++;
        Console.Error.WriteLine($"seed={seed} iteration={i} {exception}");
        if (failures > 20)
        {
            break;
        }
    }
}

if (failures == 0)
{
    failures += await CompileLiteralValuesAsync(seed);
}

Console.WriteLine($"iterations={iterations} seed={seed} unexpected={failures}");
return failures == 0 ? 0 : 1;

static void FuzzUtf8(Random random)
{
    var bytes = new byte[random.Next(0, 256)];
    random.NextBytes(bytes);
    var invalid = Utf8Scanner.IndexOfInvalidUtf8(bytes);
    var delimiter = Utf8Scanner.IndexOfDelimiter(bytes);
    var scalarDelimiter = bytes.AsSpan().IndexOfAny("\\{}%$#_&~^\r\n\t"u8);
    if (delimiter != scalarDelimiter)
    {
        throw new InvalidOperationException("Delimiter scan does not match the scalar scan.");
    }

    var control = Utf8Scanner.IndexOfControl(bytes);
    var scalarControl = -1;
    for (var i = 0; i < bytes.Length; i++)
    {
        var value = bytes[i];
        if ((value < 0x20 && value != 0x09 && value != 0x0A && value != 0x0D) || value == 0x7F)
        {
            scalarControl = i;
            break;
        }
    }

    if (control != scalarControl)
    {
        throw new InvalidOperationException("Control scan does not match the scalar scan.");
    }

    if (invalid < -1 || invalid >= bytes.Length)
    {
        throw new InvalidOperationException("UTF-8 scan returned an invalid index.");
    }
}

static void FuzzTemplate(Random random)
{
    var templates = new[]
    {
        @"\begin{document}\radix{title}\end{document}",
        @"\begin{document}\radixrepeat{items}{item}\radix{item}\radixendrepeat\end{document}",
        @"\begin{document}\radixif{flag}yes\radixelse no\radixendif\end{document}",
        @"\begin{document}\radixdeclare{title}{type=text,max=12}\radix{title}\end{document}",
        @"\begin{document}% \radix{hidden}" + "\n" + @"\verb|\radix{hidden}|\radix{title}\end{document}",
        @"\begin{document}\begin{verbatim}\radix{hidden}\end{verbatim}\radix{title}\end{document}"
    };
    var source = templates[random.Next(templates.Length)];
    if (random.Next(4) == 0)
    {
        var chars = source.ToCharArray();
        chars[random.Next(chars.Length)] = (char)random.Next(32, 127);
        source = new string(chars);
    }

    try
    {
        var parsed = TemplateEngine.Parse(Encoding.UTF8.GetBytes(source), 8);
        var values = new Dictionary<string, RadixValue>
        {
            ["title"] = RadixValue.FromText(RandomText(random)),
            ["items"] = RadixValue.FromList([RadixValue.FromText(RandomText(random))]),
            ["flag"] = RadixValue.FromBoolean(random.Next(2) == 0)
        };
        TemplateEngine.Fill(parsed, values, "en", 64 * 1024, 4096, 100);
    }
    catch (RadixFailureException)
    {
    }
}

static void FuzzJson(Random random)
{
    var payload = random.Next(3) switch
    {
        0 => "{\"title\":\"ok\"}",
        1 => "{\"title\":\"" + RandomText(random).Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"}",
        _ => RandomText(random)
    };

    try
    {
        ValueAdapters.FromJson(Encoding.UTF8.GetBytes(payload), new RadixConfiguration());
    }
    catch (RadixFailureException)
    {
    }
}

static void FuzzZip(Random random)
{
    using var stream = new MemoryStream();
    using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
    {
        var name = random.Next(3) switch
        {
            0 => "main.tex",
            1 => "../main.tex",
            _ => "notes/readme.txt"
        };
        var entry = zip.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write(random.Next(2) == 0 ? "\\begin{document}ok\\end{document}" : RandomText(random));
    }

    try
    {
        RadixTemplate.FromZip(stream.ToArray(), new RadixConfiguration { Limits = new RadixLimits { MaxArchiveBytes = 4096, MaxTemplateBytes = 2048, MaxArchiveExpandedBytes = 4096 } });
    }
    catch (RadixFailureException)
    {
    }
}

static void FuzzRoundTrips(Random random)
{
    var source = "\\begin{document}\n\\radix{title}\n\\end{document}\n";
    var parsed = TemplateEngine.Parse(Encoding.UTF8.GetBytes(source), 8);
    var encoded = TemplateCodec.Encode(parsed);
    var decoded = TemplateCodec.Decode(encoded);
    if (!decoded.Source.AsSpan().SequenceEqual(parsed.Source))
    {
        throw new InvalidOperationException("Parsed template round trip changed the source.");
    }

    var filled = TemplateEngine.Fill(
        parsed,
        new Dictionary<string, RadixValue> { ["title"] = RadixValue.FromText(RandomText(random)) },
        "en",
        64 * 1024,
        4096,
        100);
    var map = LineMapCodec.Decode(LineMapCodec.Encode(filled.LineMap));
    if (!map.AsSpan().SequenceEqual(filled.LineMap))
    {
        throw new InvalidOperationException("Source map round trip changed the map.");
    }
}

static async Task<int> CompileLiteralValuesAsync(int seed)
{
    var directory = Path.Combine(Path.GetTempPath(), "radix-fuzz-" + seed.ToString());
    if (Directory.Exists(directory))
    {
        Directory.Delete(directory, recursive: true);
    }

    try
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=Radix Fuzz", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        await using var processor = await RadixProcessor.OpenAsync(new RadixConfiguration { DataDirectory = directory });
        var template = RadixTemplate.FromText("""
            \documentclass{article}
            \usepackage{fontspec}
            \setmainfont{DejaVu Serif}
            \begin{document}
            \radix{title}
            \end{document}
            """);
        var value = @"A&B_50%{x}\input{secret}";
        var produced = await processor.ProduceAsync(new DocumentRequest
        {
            Template = template,
            Values = new Dictionary<string, RadixValue> { ["title"] = RadixValue.FromText(value) },
            Signing = new SigningOptions { Certificate = certificate }
        });
        if (!produced.IsSuccess)
        {
            Console.Error.WriteLine($"seed={seed} compilation {produced.Error!.Message}");
            return 1;
        }

        var pdfPath = Path.Combine(directory, "fuzz.pdf");
        await File.WriteAllBytesAsync(pdfPath, produced.Value.Pdf);
        var text = Run("pdftotext", pdfPath, "-");
        if (!text.Contains("input", StringComparison.Ordinal) || !text.Contains("50%", StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"seed={seed} compiled text was not literal: {text}");
            return 1;
        }

        return 0;
    }
    finally
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}

static string Run(string file, params string[] arguments)
{
    var start = new ProcessStartInfo(file) { RedirectStandardOutput = true };
    foreach (var argument in arguments)
    {
        start.ArgumentList.Add(argument);
    }

    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    return output;
}

static string RandomText(Random random)
{
    const string alphabet = "abcXYZ019 \\{}$&#_%^~\n\téα";
    var length = random.Next(0, 40);
    var chars = new char[length];
    for (var i = 0; i < length; i++)
    {
        chars[i] = alphabet[random.Next(alphabet.Length)];
    }

    return new string(chars);
}
