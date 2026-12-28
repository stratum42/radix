using Radix.Compilation;
using Radix.Jobs;
using Radix.Runtime.Parallel;
using Radix.Runtime.Storage;
using Radix.Signing;
using Radix.Templates;

namespace Radix;

/// <summary>Fills LaTeX templates, compiles them, and signs the resulting PDFs.</summary>
public sealed partial class RadixProcessor : IAsyncDisposable
{
    private readonly RadixConfiguration _options;
    private readonly DurableStore _store;
    private readonly TexCompiler _compiler;
    private readonly StagePool<string> _parsePool;
    private readonly StagePool<string> _fillPool;
    private readonly StagePool<string> _compilePool;
    private readonly StagePool<string> _signPool;
    private readonly StagePool<string>?[] _stagePools;
    private readonly CancellationTokenSource _lifetime = new();
    private int _disposed;
    private int _pdfCacheHits;
    private int _parseCacheHits;

    /// <summary>Gets the number of compilations served from the durable PDF cache.</summary>
    internal int PdfCacheHits => Volatile.Read(ref _pdfCacheHits);

    /// <summary>Gets the number of parsed templates served from the in-memory or durable parse cache.</summary>
    internal int ParseCacheHits => Volatile.Read(ref _parseCacheHits);

    private RadixProcessor(RadixConfiguration options, DurableStore store)
    {
        _options = options;
        _store = store;
        _compiler = new TexCompiler(
            Path.Combine(options.DataDirectory, "compile"),
            options.Limits.MaxPdfBytes,
            options.Limits.MaxLogBytes,
            options.Parallelism.MaxConcurrentCompilations);
        _parsePool = new StagePool<string>("radix-parse", options.Parallelism.ParseWorkers, options.Parallelism.QueueCapacity, (jobId, token) => RunStageAsync(jobId, JobState.Accepted, ParseJobAsync, token));
        _fillPool = new StagePool<string>("radix-fill", options.Parallelism.FillWorkers, options.Parallelism.QueueCapacity, (jobId, token) => RunStageAsync(jobId, JobState.Parsed, FillJobAsync, token));
        _compilePool = new StagePool<string>("radix-compile", options.Parallelism.CompileWorkers, options.Parallelism.QueueCapacity, (jobId, token) => RunStageAsync(jobId, JobState.Filled, CompileJobAsync, token));
        _signPool = new StagePool<string>("radix-sign", options.Parallelism.SignWorkers, options.Parallelism.QueueCapacity, (jobId, token) => RunStageAsync(jobId, JobState.Compiled, SignJobAsync, token));
        _stagePools =
        [
            _parsePool,
            _fillPool,
            _compilePool,
            _signPool,
            null,
            null,
            null
        ];
    }

    private StagePool<string>? StagePoolFor(JobState state)
    {
        var index = (int)state;
        return (uint)index < (uint)_stagePools.Length ? _stagePools[index] : null;
    }

    /// <summary>Opens a processor and recovers unfinished jobs.</summary>
    /// <param name="configuration">Storage, limits, parallelism, compilation, and verification settings.</param>
    /// <param name="cancellationToken">Cancels recovery of unfinished jobs.</param>
    public static async Task<RadixProcessor> OpenAsync(RadixConfiguration configuration, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        configuration.Validate();
        var store = new DurableStore(configuration.DataDirectory, configuration.StorageKey, configuration.Limits.MaxStorageBytes);
        var processor = new RadixProcessor(configuration, store);
        await processor.RecoverAsync(cancellationToken).ConfigureAwait(false);
        return processor;
    }

    /// <summary>Inspects a template and returns its placeholder schema.</summary>
    /// <param name="template">The template to inspect.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    public Task<RadixResult<TemplateSchema>> InspectAsync(RadixTemplate template, CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var parsed = await ParseTemplateAsync(template, cancellationToken).ConfigureAwait(false);
            return parsed.Schema;
        });
    }

    /// <summary>Fills a template, injects language setup, and returns the compilation source.</summary>
    /// <param name="template">The template to fill.</param>
    /// <param name="values">The field values to insert.</param>
    /// <param name="cancellationToken">Cancels the operation.</param>
    public Task<RadixResult<byte[]>> FillAsync(RadixTemplate template, IReadOnlyDictionary<string, RadixValue> values, CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            ValidateValues(values);
            var parsed = await ParseTemplateAsync(template, cancellationToken).ConfigureAwait(false);
            var filled = TemplateEngine.Fill(
                parsed,
                values,
                _options.Compilation.DefaultLanguage,
                _options.Limits.MaxExpandedBytes,
                _options.Limits.MaxFieldBytes,
                _options.Limits.MaxIterations);
            var languages = new List<string> { _options.Compilation.DefaultLanguage };
            languages.AddRange(parsed.Schema.Placeholders.Select(field => field.Language).Where(language => language is not null)!);
            return SourceInjector.InjectLanguages(filled.Source, filled.LineMap, _options.Compilation.DefaultLanguage, languages!).Source;
        });
    }

    /// <summary>Submits a document for durable processing.</summary>
    /// <param name="request">The template, values, compilation options, and signing options.</param>
    /// <param name="cancellationToken">Cancels submission before the job is stored.</param>
    /// <returns>The job identifier, returned only after the job has been stored.</returns>
    public async Task<RadixResult<string>> SubmitAsync(DocumentRequest request, CancellationToken cancellationToken = default)
    {
        string? templateBlob = null;
        string? valuesBlob = null;
        try
        {
            ArgumentNullException.ThrowIfNull(request);
            ValidateValues(request.Values);
            var jobId = Guid.NewGuid().ToString("N");
            var compilation = request.Compilation ?? _options.Compilation;
            compilation.Validate();
            var signer = ResolveSigner(request.Signing, required: false);
            templateBlob = await _store.PutBlobAsync(TemplateArchive.Pack(request.Template), cancellationToken).ConfigureAwait(false);
            valuesBlob = await _store.PutBlobAsync(ValueCodec.Encode(request.Values), cancellationToken).ConfigureAwait(false);
            var record = new JobRecord
            {
                JobId = jobId,
                State = JobState.Accepted,
                TemplateBlob = templateBlob,
                ValuesBlob = valuesBlob,
                SignerName = request.Signing.SignerName,
                TimestampClientName = request.Signing.TimestampClientName,
                RevocationSourceName = request.Signing.RevocationSourceName,
                CertificateThumbprint = signer?.Certificate.Thumbprint,
                Profile = request.Signing.Profile,
                Detached = request.Signing.Detached,
                Reason = request.Signing.Reason,
                Location = request.Signing.Location,
                Appearance = request.Signing.Appearance,
                DefaultLanguage = compilation.DefaultLanguage,
                Engine = compilation.Engine,
                UseLatexmk = compilation.UseLatexmk,
                RequireEmbeddedFonts = compilation.RequireEmbeddedFonts,
                TexDirectory = compilation.TexDirectory,
                Timeout = compilation.Timeout,
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            };

            BindSigningMaterial(record, request.Signing, signer);

            // The job identifier is returned only after the accepted job is durable.
            await WriteJobAsync(record, cancellationToken).ConfigureAwait(false);
            await _parsePool.EnqueueAsync(jobId, cancellationToken).ConfigureAwait(false);
            return RadixResult<string>.Success(jobId);
        }
        catch (Exception exception)
        {
            await DeleteBlobIfPresentAsync(templateBlob).ConfigureAwait(false);
            await DeleteBlobIfPresentAsync(valuesBlob).ConfigureAwait(false);
            return RadixResult<string>.Failure(ToError(exception));
        }
    }

    /// <summary>Waits until a job completes, fails, or needs signing material.</summary>
    /// <param name="jobId">The job identifier returned by <see cref="SubmitAsync"/>.</param>
    /// <param name="cancellationToken">Cancels the wait. The job itself continues.</param>
    public async Task<RadixResult<DocumentResult>> WaitAsync(string jobId, CancellationToken cancellationToken = default)
    {
        try
        {
            var record = await WaitForTerminalAsync(jobId, cancellationToken).ConfigureAwait(false);
            if (record.State == JobState.Failed)
            {
                return RadixResult<DocumentResult>.Failure(record.Error ?? new RadixError(RadixErrorCode.Internal, "The job failed."));
            }

            if (record.State == JobState.AwaitingSigner)
            {
                return RadixResult<DocumentResult>.Failure(
                    RadixErrorCode.AwaitingSigner,
                    "The job is waiting for its signer, timestamp client, or revocation source to be registered.");
            }

            if (record.SignedBlob is null)
            {
                return RadixResult<DocumentResult>.Failure(RadixErrorCode.InvalidJobState, "The job has no signed result.");
            }

            var pdf = await _store.GetBlobAsync(record.SignedBlob, cancellationToken).ConfigureAwait(false);
            var detached = record.DetachedBlob is null ? null : await _store.GetBlobAsync(record.DetachedBlob, cancellationToken).ConfigureAwait(false);
            return RadixResult<DocumentResult>.Success(new DocumentResult(jobId, pdf, detached));
        }
        catch (Exception exception)
        {
            return RadixResult<DocumentResult>.Failure(ToError(exception));
        }
    }

    /// <summary>Fills, compiles, and signs a document.</summary>
    /// <param name="request">The template, values, compilation options, and signing options.</param>
    /// <param name="cancellationToken">Cancels submission or the wait for the result.</param>
    public async Task<RadixResult<DocumentResult>> ProduceAsync(DocumentRequest request, CancellationToken cancellationToken = default)
    {
        var submitted = await SubmitAsync(request, cancellationToken).ConfigureAwait(false);
        if (!submitted.IsSuccess)
        {
            return RadixResult<DocumentResult>.Failure(submitted.Error);
        }

        return await WaitAsync(submitted.Value, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Processes a batch of documents and yields results in submission order.</summary>
    /// <param name="requests">The documents to produce.</param>
    /// <param name="cancellationToken">Cancels submission of later documents and the wait for results.</param>
    public async IAsyncEnumerable<RadixResult<DocumentResult>> ProduceBatchAsync(
        IAsyncEnumerable<DocumentRequest> requests,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var pending = new List<Task<RadixResult<DocumentResult>>>();
        await foreach (var request in requests.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            pending.Add(ProduceAsync(request, cancellationToken));
            if (pending.Count >= _options.Parallelism.QueueCapacity)
            {
                yield return await pending[0].ConfigureAwait(false);
                pending.RemoveAt(0);
            }
        }

        foreach (var task in pending)
        {
            yield return await task.ConfigureAwait(false);
        }
    }

    /// <summary>Gets the current state of a stored job.</summary>
    /// <param name="jobId">The job identifier.</param>
    public RadixResult<JobSnapshot> GetJob(string jobId)
    {
        try
        {
            var record = ReadJob(jobId);
            return RadixResult<JobSnapshot>.Success(new JobSnapshot(record.JobId, record.State, record.Error, record.CreatedAt, record.UpdatedAt));
        }
        catch (Exception exception)
        {
            return RadixResult<JobSnapshot>.Failure(ToError(exception));
        }
    }

    /// <summary>Lists stored jobs.</summary>
    public IReadOnlyList<JobSnapshot> ListJobs()
    {
        var jobs = new List<JobSnapshot>();
        foreach (var key in _store.ScanKeys("job/"))
        {
            var record = ReadJob(key["job/".Length..]);
            jobs.Add(new JobSnapshot(record.JobId, record.State, record.Error, record.CreatedAt, record.UpdatedAt));
        }

        return jobs;
    }

    /// <summary>Acknowledges a completed or failed job and releases its stored data.</summary>
    /// <param name="jobId">The job identifier.</param>
    /// <param name="cancellationToken">Cancels deletion of the stored job data.</param>
    public async Task<RadixResult<bool>> AcknowledgeAsync(string jobId, CancellationToken cancellationToken = default)
    {
        try
        {
            var record = ReadJob(jobId);
            if (record.State is not (JobState.Completed or JobState.Failed))
            {
                return RadixResult<bool>.Failure(RadixErrorCode.InvalidJobState, "Only completed or failed jobs can be acknowledged.");
            }

            foreach (var blob in new[] { record.TemplateBlob, record.ValuesBlob, record.FilledBlob, record.MapBlob, record.PdfBlob, record.SignedBlob, record.DetachedBlob })
            {
                if (!string.IsNullOrEmpty(blob))
                {
                    await _store.DeleteBlobAsync(blob, cancellationToken).ConfigureAwait(false);
                }
            }

            await _store.DeleteAsync("job/" + jobId, cancellationToken).ConfigureAwait(false);
            ReleaseEphemeralSigningMaterial(record);
            return RadixResult<bool>.Success(true);
        }
        catch (Exception exception)
        {
            return RadixResult<bool>.Failure(ToError(exception));
        }
    }

    /// <summary>Verifies a signed PDF or a detached signature.</summary>
    /// <param name="pdf">The signed PDF, or the compiled PDF bytes covered by a detached signature.</param>
    /// <param name="detachedSignature">The detached signature bytes, when verifying a detached signature.</param>
    public RadixResult<VerificationResult> Verify(byte[] pdf, ReadOnlyMemory<byte>? detachedSignature = null)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(pdf);
            var options = new VerificationOptions
            {
                CheckCertificateChain = _options.Verification.CheckCertificateChain,
                UseSystemTrustStore = _options.Verification.UseSystemTrustStore,
                TrustedRoots = _options.Verification.TrustedRoots,
                DetachedSignature = detachedSignature
            };
            return RadixResult<VerificationResult>.Success(DocumentSigner.Verify(pdf, options));
        }
        catch (Exception exception)
        {
            return RadixResult<VerificationResult>.Failure(ToError(exception));
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _lifetime.CancelAsync().ConfigureAwait(false);
        await _parsePool.DisposeAsync().ConfigureAwait(false);
        await _fillPool.DisposeAsync().ConfigureAwait(false);
        await _compilePool.DisposeAsync().ConfigureAwait(false);
        await _signPool.DisposeAsync().ConfigureAwait(false);
        _store.Dispose();
        _lifetime.Dispose();
    }

    private void ValidateValues(IReadOnlyDictionary<string, RadixValue> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count > _options.Limits.MaxFields)
        {
            throw new RadixFailureException(RadixErrorCode.ResourceLimit, "The request contains too many fields.");
        }

        if (ValueCodec.Encode(values).Length > _options.Limits.MaxValuesBytes)
        {
            throw new RadixFailureException(RadixErrorCode.ResourceLimit, "The field values exceed the maximum size.");
        }
    }

    private async Task DeleteBlobIfPresentAsync(string? blobId)
    {
        if (!string.IsNullOrEmpty(blobId))
        {
            await _store.DeleteBlobAsync(blobId, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static async Task<RadixResult<T>> ExecuteAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return RadixResult<T>.Success(await action().ConfigureAwait(false));
        }
        catch (Exception exception)
        {
            return RadixResult<T>.Failure(ToError(exception));
        }
    }

    private static RadixError ToError(Exception exception) => exception switch
    {
        RadixFailureException failure => failure.Error,
        OperationCanceledException => new RadixError(RadixErrorCode.Cancelled, "The operation was cancelled."),
        ArgumentException argument => new RadixError(RadixErrorCode.InvalidValue, argument.Message),
        _ => new RadixError(RadixErrorCode.Internal, "An unexpected internal failure occurred.")
    };
}
