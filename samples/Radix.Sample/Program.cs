using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Radix;

using var rsa = RSA.Create(2048);
var request = new CertificateRequest("CN=Radix Sample", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));

await using var processor = await RadixProcessor.OpenAsync(new RadixConfiguration
{
    DataDirectory = Path.Combine(Path.GetTempPath(), "radix-sample")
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
        ["title"] = RadixValue.FromText("Sample document")
    },
    Signing = new SigningOptions { Certificate = certificate }
});

if (!result.IsSuccess)
{
    Console.Error.WriteLine(result.Error.Message);
    return 1;
}

await File.WriteAllBytesAsync("sample.pdf", result.Value.Pdf);
await processor.AcknowledgeAsync(result.Value.JobId);
Console.WriteLine("Wrote sample.pdf");
return 0;
