using System.Text;
using Radix;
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

Console.WriteLine($"iterations={iterations} seed={seed} unexpected={failures}");
return failures == 0 ? 0 : 1;

static void FuzzUtf8(Random random)
{
    var bytes = new byte[random.Next(0, 256)];
    random.NextBytes(bytes);
    var invalid = Utf8Scanner.IndexOfInvalidUtf8(bytes);
    var delimiter = Utf8Scanner.IndexOfDelimiter(bytes);
    if (delimiter < -1 || delimiter >= bytes.Length)
    {
        throw new InvalidOperationException("Delimiter scan returned an invalid index.");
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
        @"\begin{document}\radixdeclare{title}{type=text,max=12}\radix{title}\end{document}"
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
