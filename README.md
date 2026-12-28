# Radix

Radix is a .NET library that fills placeholders in a LaTeX template, compiles the filled source with XeLaTeX, and signs the resulting PDF. Field values can come from any source, including a database, a form, or a language model. The library inserts those values as escaped text and does not evaluate them as TeX.

## Requirements

- .NET 10
- A TeX Live or MiKTeX installation that provides `xelatex` and `kpsewhich`
- Fonts chosen by the template author that cover the characters used in the document

## Build

```bash
dotnet build Radix.sln
dotnet test Radix.sln
```

## Use

```csharp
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
```

`RadixConfiguration` is the library configuration object. It holds storage, limits, worker counts, compilation defaults, and verification defaults. `RadixProcessor` keeps accepted jobs, intermediate artifacts, and unacknowledged results in durable storage. Call `AcknowledgeAsync` after the caller has stored the signed PDF.

Named signers, timestamp clients, and revocation sources are registered with `RegisterSigner`, `RegisterTimestampClient`, and `RegisterRevocationSource`. Those objects stay in memory. A job that needs them waits in `AwaitingSigner` until they are registered again.

See [docs/templates.md](docs/templates.md) for placeholder syntax and [docs/architecture.md](docs/architecture.md) for the processing pipeline.
