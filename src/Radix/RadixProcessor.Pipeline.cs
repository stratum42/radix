using System.Security.Cryptography;
using Radix.Compilation;
using Radix.Jobs;
using Radix.Signing;
using Radix.Templates;

namespace Radix;

public sealed partial class RadixProcessor
{
    private async Task RecoverAsync(CancellationToken cancellationToken)
    {
        TexCompiler.Cleanup(Path.Combine(_options.DataDirectory, "compile"));
        var recovered = new List<JobRecord>();
        foreach (var key in _store.ScanKeys("job/"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var record = ReadJob(key["job/".Length..]);
            if (record.IsTerminal || record.State == JobState.AwaitingSigner)
            {
                continue;
            }

            recovered.Add(record);
        }

        await Parallel.ForEachAsync(
            recovered,
            new ParallelOptions
            {
                MaxDegreeOfParallelism = _options.Parallelism.QueueCapacity,
                CancellationToken = cancellationToken
            },
            async (record, token) => await EnqueueAsync(record, token).ConfigureAwait(false)).ConfigureAwait(false);
    }

    private async Task EnqueueAsync(JobRecord record, CancellationToken cancellationToken)
    {
        var pool = StagePoolFor(record.State);
        if (pool is not null)
        {
            await pool.EnqueueAsync(record.JobId, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task RunStageAsync(string jobId, JobState expected, Func<JobRecord, CancellationToken, Task> stage, CancellationToken cancellationToken)
    {
        JobRecord record;
        try
        {
            record = await ReadJobAsync(jobId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            var failed = new JobRecord
            {
                JobId = jobId,
                State = JobState.Failed,
                Error = ToError(exception),
                UpdatedAt = DateTimeOffset.UtcNow
            };
            try
            {
                if ((await _store.TryGetAsync("job/" + jobId, CancellationToken.None).ConfigureAwait(false)).Found)
                {
                    await WriteJobAsync(failed, CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                // The waiter still receives the failure when the job record cannot be rewritten.
            }

            CompleteWaiters(failed);
            return;
        }

        if (record.State != expected)
        {
            return;
        }

        try
        {
            await stage(record, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            var error = ToError(exception);
            record.Attempts++;
            if (error.IsTransient && record.Attempts < _options.MaxTransientAttempts)
            {
                record.UpdatedAt = DateTimeOffset.UtcNow;
                await WriteJobAsync(record, CancellationToken.None).ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromMilliseconds(50 * record.Attempts), CancellationToken.None).ConfigureAwait(false);
                await EnqueueAsync(record, CancellationToken.None).ConfigureAwait(false);
                return;
            }

            record.State = JobState.Failed;
            record.Error = error;
            record.UpdatedAt = DateTimeOffset.UtcNow;
            await WriteJobAsync(record, CancellationToken.None).ConfigureAwait(false);
            CompleteWaiters(record);
        }
    }

    private async Task ParseJobAsync(JobRecord record, CancellationToken cancellationToken)
    {
        var template = TemplateArchive.Unpack(await _store.GetBlobAsync(record.TemplateBlob, cancellationToken).ConfigureAwait(false));
        record.ParseHash = Convert.ToHexString(SHA256.HashData(template.Source.Span));
        var parsed = await ParseTemplateAsync(record.ParseHash, template, cancellationToken).ConfigureAwait(false);
        record.Languages = parsed.Languages.ToList();
        if (!record.Languages.Contains(record.DefaultLanguage, StringComparer.Ordinal))
        {
            record.Languages.Insert(0, record.DefaultLanguage);
        }

        record.State = JobState.Parsed;
        record.UpdatedAt = DateTimeOffset.UtcNow;
        await WriteJobAsync(record, cancellationToken).ConfigureAwait(false);
        await _fillPool.EnqueueAsync(record.JobId, cancellationToken).ConfigureAwait(false);
    }

    private async Task FillJobAsync(JobRecord record, CancellationToken cancellationToken)
    {
        var template = TemplateArchive.Unpack(await _store.GetBlobAsync(record.TemplateBlob, cancellationToken).ConfigureAwait(false));
        ParsedTemplate parsed;
        if (record.ParseHash is not null && _parsedCache.TryGetValue(record.ParseHash, out var reused))
        {
            Interlocked.Increment(ref _parseCacheHits);
            parsed = reused;
        }
        else
        {
            parsed = await ParseTemplateAsync(template, cancellationToken).ConfigureAwait(false);
        }

        var values = ValueCodec.Decode(await _store.GetBlobAsync(record.ValuesBlob, cancellationToken).ConfigureAwait(false));
        var filled = TemplateEngine.Fill(
            parsed,
            values,
            record.DefaultLanguage,
            _options.Limits.MaxExpandedBytes,
            _options.Limits.MaxFieldBytes,
            _options.Limits.MaxIterations);
        var languages = new List<string> { record.DefaultLanguage };
        languages.AddRange(parsed.Schema.Placeholders.Select(field => field.Language).Where(language => language is not null)!);

        // The line map lets a later compilation error name the original template line and column.
        var injected = SourceInjector.InjectLanguages(filled.Source, filled.LineMap, record.DefaultLanguage, languages!);
        record.FilledBlob = await _store.PutBlobAsync(injected.Source, cancellationToken).ConfigureAwait(false);
        record.MapBlob = await _store.PutBlobAsync(LineMapCodec.Encode(injected.LineMap), cancellationToken).ConfigureAwait(false);
        record.Languages = languages.Distinct(StringComparer.Ordinal).ToList();
        record.State = JobState.Filled;
        record.UpdatedAt = DateTimeOffset.UtcNow;
        await WriteJobAsync(record, cancellationToken).ConfigureAwait(false);
        await _compilePool.EnqueueAsync(record.JobId, cancellationToken).ConfigureAwait(false);
    }

    private async Task CompileJobAsync(JobRecord record, CancellationToken cancellationToken)
    {
        var template = TemplateArchive.Unpack(await _store.GetBlobAsync(record.TemplateBlob, cancellationToken).ConfigureAwait(false));
        var source = await _store.GetBlobAsync(record.FilledBlob!, cancellationToken).ConfigureAwait(false);
        var pdf = await CompileOrReuseAsync(record, template, source, cancellationToken).ConfigureAwait(false);

        if (record.RequireEmbeddedFonts)
        {
            DocumentSigner.EnsureEmbeddedFonts(pdf);
        }

        record.PdfBlob = await _store.PutBlobAsync(pdf, cancellationToken).ConfigureAwait(false);
        record.State = JobState.Compiled;
        record.UpdatedAt = DateTimeOffset.UtcNow;
        await WriteJobAsync(record, cancellationToken).ConfigureAwait(false);
        await _signPool.EnqueueAsync(record.JobId, cancellationToken).ConfigureAwait(false);
    }

    private async Task SignJobAsync(JobRecord record, CancellationToken cancellationToken)
    {
        if (!SigningMaterialReady(record) || record.SignerName is null || !_signers.TryGetValue(record.SignerName, out var signer))
        {
            record.State = JobState.AwaitingSigner;
            record.UpdatedAt = DateTimeOffset.UtcNow;
            await WriteJobAsync(record, cancellationToken).ConfigureAwait(false);
            CompleteWaiters(record);
            return;
        }

        if (record.CertificateThumbprint is not null &&
            !string.Equals(record.CertificateThumbprint, signer.Certificate.Thumbprint, StringComparison.OrdinalIgnoreCase))
        {
            throw new RadixFailureException(RadixErrorCode.Signing, "The registered signer does not match the certificate recorded for this job.");
        }

        var pdf = await _store.GetBlobAsync(record.PdfBlob!, cancellationToken).ConfigureAwait(false);
        var options = new SigningOptions
        {
            Signer = signer,
            Profile = record.Profile,
            Detached = record.Detached,
            Reason = record.Reason,
            Location = record.Location,
            Appearance = record.Appearance,
            TimestampClient = record.TimestampClientName is not null && _timestampClients.TryGetValue(record.TimestampClientName, out var timestamp) ? timestamp : null,
            RevocationSource = record.RevocationSourceName is not null && _revocationSources.TryGetValue(record.RevocationSourceName, out var revocation) ? revocation : null
        };
        var signed = DocumentSigner.Sign(pdf, options, signer);
        record.SignedBlob = await _store.PutBlobAsync(signed.Pdf, cancellationToken).ConfigureAwait(false);
        if (signed.DetachedSignature is not null)
        {
            record.DetachedBlob = await _store.PutBlobAsync(signed.DetachedSignature, cancellationToken).ConfigureAwait(false);
        }

        record.State = JobState.Completed;
        record.UpdatedAt = DateTimeOffset.UtcNow;
        await WriteJobAsync(record, cancellationToken).ConfigureAwait(false);
        ReleaseEphemeralSigningMaterial(record);
        CompleteWaiters(record);
    }
}
