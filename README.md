# Radix

Radix is a .NET library that fills placeholders in a LaTeX template, compiles the filled source with XeLaTeX or LuaLaTeX, and signs the resulting PDF. Field values can come from any source, including a database, a form, or a language model. The library inserts those values as escaped text and does not evaluate them as TeX.

## Requirements

- .NET 10
- A TeX Live or MiKTeX installation that provides `xelatex` or `lualatex`, and `kpsewhich`
- Fonts chosen by the template author that cover the characters used in the document

## Build

```bash
dotnet build Radix.sln
dotnet test Radix.sln
dotnet run --project samples/Radix.Sample
```

## Use

```csharp
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

using var rsa = RSA.Create(2048);
var request = new CertificateRequest("CN=Radix", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));

await using var processor = await RadixProcessor.OpenAsync(new RadixConfiguration
{
    DataDirectory = ".radix"
});

var template = RadixTemplate.FromText("""
\documentclass{article}
\usepackage{fontspec}
\setmainfont{DejaVu Serif}
\begin{document}
\radixdeclare{title}{type=text,required=true}
\section{\radix{title}}
\end{document}
""");

var result = await processor.ProduceAsync(new DocumentRequest
{
    Template = template,
    Values = new Dictionary<string, RadixValue>
    {
        ["title"] = RadixValue.FromText("Quarterly report")
    },
    Signing = new SigningOptions { Certificate = certificate }
});

if (!result.IsSuccess)
{
    throw new InvalidOperationException(result.Error.Message);
}

await File.WriteAllBytesAsync("report.pdf", result.Value.Pdf);
await processor.AcknowledgeAsync(result.Value.JobId);
```

`RadixConfiguration` is the library configuration object. It holds storage, limits, worker counts, compilation defaults, and verification defaults. `RadixProcessor` keeps accepted jobs, intermediate artifacts, and unacknowledged results in durable storage. Call `AcknowledgeAsync` after the caller has stored the signed PDF.

Named signers, timestamp clients, and revocation sources are registered with `RegisterSigner`, `RegisterTimestampClient`, and `RegisterRevocationSource`. Those objects stay in memory. A job that needs them waits in `AwaitingSigner` until they are registered again. `SignerName` selects a registered signer and does not fall back to an inline certificate.

See [docs/usage.md](docs/usage.md) for the processor API, [docs/templates.md](docs/templates.md) for placeholder syntax, [docs/architecture.md](docs/architecture.md) for the processing pipeline, and [docs/validation.md](docs/validation.md) for the validation commands.
