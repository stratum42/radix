using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using MiPdf;
using MiPdf.Objects;
using MiPdf.Signatures;

namespace Radix.Signing;

/// <summary>Signs and verifies PDF documents.</summary>
internal static class DocumentSigner
{
    private static readonly Dictionary<PadesProfile, (Action<SigningOptions, PdfSignatureOptions> Prepare, Func<byte[], SigningOptions, byte[]> Finish)> ProfileSteps = new()
    {
        [PadesProfile.BaselineB] = (static (_, _) => { }, static (signed, _) => signed),
        [PadesProfile.BaselineT] = (RequireTimestamp, static (signed, _) => signed),
        [PadesProfile.BaselineLT] = (RequireTimestamp, AddValidationData),
        [PadesProfile.BaselineLTA] = (RequireTimestamp, MakeArchive)
    };

    internal static SignedDocument Sign(byte[] pdf, SigningOptions options, IRadixSigner signer)
    {
        try
        {
            var signatureOptions = new PdfSignatureOptions
            {
                Reason = options.Reason,
                Location = options.Location,
                TimestampOptional = false
            };

            if (options.Appearance is { } appearance)
            {
                signatureOptions.PageNumber = appearance.PageNumber;
                signatureOptions.Rectangle = new PdfRectangle(
                    appearance.X,
                    appearance.Y,
                    appearance.X + appearance.Width,
                    appearance.Y + appearance.Height);
            }

            ProfileSteps[options.Profile].Prepare(options, signatureOptions);

            var adapter = new ExternalSignerAdapter(signer);
            var signed = PdfSigner.Sign(pdf, adapter, signatureOptions);
            signed = ProfileSteps[options.Profile].Finish(signed, options);

            byte[]? detached = null;
            if (options.Detached)
            {
                detached = CreateDetached(pdf, signer);
            }

            return new SignedDocument(signed, detached);
        }
        catch (RadixFailureException)
        {
            throw;
        }
        catch (Exception exception) when (exception is CryptographicException or InvalidOperationException or IOException)
        {
            throw new RadixFailureException(new RadixError(RadixErrorCode.Signing, "The PDF could not be signed.", IsTransient: exception is IOException));
        }
    }

    internal static VerificationResult Verify(byte[] pdf, VerificationOptions options)
    {
        try
        {
            if (options.DetachedSignature is { } detached)
            {
                return VerifyDetached(pdf, detached.ToArray(), options);
            }

            var validation = new SignatureValidationOptions
            {
                CheckCertificateChain = ShouldCheckChain(options)
            };
            if (options.TrustedRoots is not null)
            {
                foreach (var root in options.TrustedRoots)
                {
                    validation.TrustedRoots.Add(root);
                }
            }

            var results = PdfSignatureValidator.Validate(pdf, validation, password: null);
            if (results.Count == 0)
            {
                return new VerificationResult(false, false, null, null, "The document contains no signatures.");
            }

            var result = results[^1];
            var valid = result.IsIntegrityValid && result.CoversWholeDocument && !result.HasDisallowedChanges;
            if (options.CheckCertificateChain && result.IsCertificateTrusted == false)
            {
                valid = false;
            }

            return new VerificationResult(
                valid,
                result.CoversWholeDocument,
                result.IsCertificateTrusted,
                result.SignerName,
                valid ? "The signature is valid." : result.ToString());
        }
        catch (Exception exception) when (exception is not RadixFailureException)
        {
            throw new RadixFailureException(RadixErrorCode.Verification, "The PDF signature could not be verified.");
        }
    }

    internal static void EnsureEmbeddedFonts(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf, password: null);
        foreach (var page in document.Pages)
        {
            var fonts = page.Resources.GetDictionary(PdfName.Get("Font"));
            if (fonts is null)
            {
                continue;
            }

            foreach (var key in fonts.Keys)
            {
                var font = fonts.GetDictionary(key);
                if (font is null)
                {
                    continue;
                }

                var descriptor = font.GetDictionary(PdfName.Get("FontDescriptor"));
                if (descriptor is null)
                {
                    var descendants = font.GetArray(PdfName.Get("DescendantFonts"));
                    if (descendants is not null && descendants.Count > 0)
                    {
                        descriptor = descendants.GetDictionary(0)?.GetDictionary(PdfName.Get("FontDescriptor"));
                    }
                }

                if (descriptor is null ||
                    (!descriptor.ContainsKey(PdfName.Get("FontFile")) &&
                     !descriptor.ContainsKey(PdfName.Get("FontFile2")) &&
                     !descriptor.ContainsKey(PdfName.Get("FontFile3"))))
                {
                    throw new RadixFailureException(RadixErrorCode.FontUnavailable, "The compiled PDF contains a font that is not embedded.");
                }
            }
        }
    }

    internal static IRadixSigner LoadSigner(SigningOptions options)
    {
        if (options.Signer is not null)
        {
            return options.Signer;
        }

        if (options.Certificate is not null)
        {
            return new CertificateRadixSigner(options.Certificate, []);
        }

        if (options.Pkcs12 is { } pkcs12)
        {
            return LoadPkcs12Signer(pkcs12, options.Pkcs12Password);
        }

        throw new RadixFailureException(RadixErrorCode.Signing, "No signing certificate or signer was supplied.");
    }

    private static byte[] CreateDetached(byte[] pdf, IRadixSigner signer)
    {
        var content = new ContentInfo(pdf);
        var cms = new SignedCms(content, detached: true);
        var cmsSigner = new CmsSigner(signer.Certificate)
        {
            IncludeOption = X509IncludeOption.EndCertOnly,
            DigestAlgorithm = new Oid("2.16.840.1.101.3.4.2.1")
        };
        foreach (var certificate in signer.CertificateChain)
        {
            cmsSigner.Certificates.Add(certificate);
        }

        cms.ComputeSignature(cmsSigner);
        return cms.Encode();
    }

    private static IRadixSigner LoadPkcs12Signer(ReadOnlyMemory<byte> pkcs12, string? password)
    {
        var certificates = X509CertificateLoader.LoadPkcs12Collection(pkcs12.Span, password, X509KeyStorageFlags.EphemeralKeySet);
        X509Certificate2? leaf = null;
        var chain = new List<X509Certificate2>();
        foreach (var certificate in certificates)
        {
            if (leaf is null && certificate.HasPrivateKey)
            {
                leaf = certificate;
            }
            else
            {
                chain.Add(certificate);
            }
        }

        if (leaf is null)
        {
            throw new RadixFailureException(RadixErrorCode.Signing, "The PKCS#12 payload does not contain a certificate with a private key.");
        }

        return new CertificateRadixSigner(leaf, chain);
    }

    private static VerificationResult VerifyDetached(byte[] pdf, byte[] signature, VerificationOptions options)
    {
        var cms = new SignedCms(new ContentInfo(pdf), detached: true);
        cms.Decode(signature);
        try
        {
            cms.CheckSignature(verifySignatureOnly: true);
        }
        catch (CryptographicException)
        {
            return new VerificationResult(false, false, null, null, "The detached signature is not valid.");
        }

        var certificate = cms.SignerInfos[0].Certificate;
        var signerName = certificate?.GetNameInfo(X509NameType.SimpleName, false);
        if (!ShouldCheckChain(options))
        {
            return new VerificationResult(true, true, null, signerName, "The detached signature is valid.");
        }

        if (certificate is null)
        {
            return new VerificationResult(false, true, false, null, "The detached signature has no certificate.");
        }

        var trusted = IsTrusted(certificate, cms.Certificates, options);
        return new VerificationResult(
            trusted,
            true,
            trusted,
            signerName,
            trusted ? "The detached signature is valid." : "The detached signature certificate is not trusted.");
    }

    private static bool ShouldCheckChain(VerificationOptions options) =>
        options.CheckCertificateChain && (options.UseSystemTrustStore || options.TrustedRoots is not null);

    private static bool IsTrusted(X509Certificate2 certificate, X509Certificate2Collection extras, VerificationOptions options)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.VerificationFlags = X509VerificationFlags.NoFlag;

        if (!options.UseSystemTrustStore || options.TrustedRoots is not null)
        {
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            if (options.UseSystemTrustStore)
            {
                AddSystemRoots(chain.ChainPolicy.CustomTrustStore);
            }

            if (options.TrustedRoots is not null)
            {
                foreach (var root in options.TrustedRoots)
                {
                    chain.ChainPolicy.CustomTrustStore.Add(root);
                }
            }
        }

        foreach (var extra in extras)
        {
            chain.ChainPolicy.ExtraStore.Add(extra);
        }

        return chain.Build(certificate);
    }

    private static void RequireTimestamp(SigningOptions options, PdfSignatureOptions signatureOptions)
    {
        signatureOptions.TimestampClient = options.TimestampClient
            ?? throw new RadixFailureException(RadixErrorCode.Signing, "The requested PAdES profile requires a timestamp client.");
    }

    private static byte[] AddValidationData(byte[] signed, SigningOptions options)
    {
        var ltv = new LtvOptions { RevocationSource = options.RevocationSource! };
        return PdfLtv.AddValidationData(signed, ltv).Pdf;
    }

    private static byte[] MakeArchive(byte[] signed, SigningOptions options)
    {
        var ltv = new LtvOptions { RevocationSource = options.RevocationSource! };
        return PdfLtv.MakeLta(signed, options.TimestampClient!, ltv).Pdf;
    }

    private static void AddSystemRoots(X509Certificate2Collection roots)
    {
        foreach (var location in new[] { StoreLocation.CurrentUser, StoreLocation.LocalMachine })
        {
            using var store = new X509Store(StoreName.Root, location);
            store.Open(OpenFlags.ReadOnly);
            roots.AddRange(store.Certificates);
        }
    }
}

/// <summary>Signs with a certificate that contains a private key.</summary>
internal sealed class CertificateRadixSigner : IRadixSigner
{
    internal CertificateRadixSigner(X509Certificate2 certificate, IReadOnlyList<X509Certificate2> chain)
    {
        Certificate = certificate;
        CertificateChain = chain;
    }

    public X509Certificate2 Certificate { get; }

    public IReadOnlyList<X509Certificate2> CertificateChain { get; }

    public byte[] SignHash(byte[] hash, HashAlgorithmName hashAlgorithm)
    {
        using var rsa = Certificate.GetRSAPrivateKey();
        if (rsa is not null)
        {
            return rsa.SignHash(hash, hashAlgorithm, RSASignaturePadding.Pkcs1);
        }

        using var ecdsa = Certificate.GetECDsaPrivateKey();
        if (ecdsa is not null)
        {
            return ecdsa.SignHash(hash);
        }

        throw new RadixFailureException(RadixErrorCode.Signing, "The signing certificate does not contain a supported private key.");
    }
}
