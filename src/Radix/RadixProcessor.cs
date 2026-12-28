using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Radix.Compilation;
using Radix.Jobs;
using Radix.Runtime.Parallel;
using Radix.Runtime.Storage;
using Radix.Signing;
using Radix.Templates;

namespace Radix;

/// <summary>Fills LaTeX templates, compiles them, and signs the resulting PDFs.</summary>
public sealed class RadixProcessor : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };
    private readonly RadixOptions _options;
    private readonly DurableStore _store;
    private readonly TexCompiler _compiler;
    private readonly ConcurrentDictionary<string, IRadixSigner> _signers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JobRecord>> _waiters = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ParsedTemplate> _parsedCache = new(StringComparer.Ordinal);
    private readonly StagePool<string> _parsePool;
    private readonly StagePool<string> _fillPool;
    private readonly StagePool<string> _compilePool;
    private readonly StagePool<string> _signPool;
    private readonly CancellationTokenSource _lifetime = new();
    private int _disposed;

    private RadixProcessor(RadixOptions options, DurableStore store)
    {
        _options = options;
        _store = store;
        _compiler = new TexCompiler(options.Compilation, options.Limits.MaxPdfBytes, options.Limits.MaxLogBytes, options.Parallelism.MaxConcurrentCompilations);
        _parsePool = new StagePool<string>("radix-parse", options.Parallelism.ParseWorkers, options.Parallelism.QueueCapacity, (jobId, token) => RunStageAsync(jobId, JobState.Accepted, ParseAsync, token));
        _fillPool = new StagePool<string>("radix-fill", options.Parallelism.FillWorkers, options.Parallelism.QueueCapacity, (jobId, token) => RunStageAsync(jobId, JobState.Parsed, FillAsync, token));
        _compilePool = new StagePool<string>("radix-compile", options.Parallelism.CompileWorkers, options.Parallelism.QueueCapacity, (jobId, token) => RunStageAsync(jobId, JobState.Filled, CompileAsync, token));
        _signPool = new StagePool<string>("radix-sign", options.Parallelism.SignWorkers, options.Parallelism.QueueCapacity, (jobId, token) => RunStageAsync(jobId, JobState.Compiled, SignAsync, token));
    }

    /// <summary>Opens a processor and recovers unfinished jobs.</summary>
    public static async Task<RadixProcessor> OpenAsync(RadixOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        var store = new DurableStore(options.DataDirectory, options.StorageKey, options.Limits.MaxStorageBytes);
        var processor = new RadixProcessor(options, store);
        await processor.RecoverAsync(cancellationToken).ConfigureAwait(false);
        return processor;
    }

    /// <summary>Registers a named signer for recovered and submitted jobs.</summary>
    public void RegisterSigner(string name, IRadixSigner signer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(signer);
        _signers[name] = signer;
        foreach (var jobId in _store.ScanKeys("job/"))
        {
            var record = ReadJob(jobId["job/".Length..]);
            if (record.State == JobState.AwaitingSigner && string.Equals(record.SignerName, name, StringComparison.Ordinal))
            {
                record.State = JobState.Compiled;
                WriteJob(record);
                _ = _signPool.EnqueueAsync(record.JobId, _lifetime.Token);
            }
        }
    }

    /// <summary>Inspects a template and returns its placeholder schema.</summary>
    public Task<RadixResult<TemplateSchema>> InspectAsync(RadixTemplate template, CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var parsed = ParseTemplate(template);
            return Task.FromResult(parsed.Schema);
        });
    }

    /// <summary>Fills a template and returns the expanded LaTeX source.</summary>
    public Task<RadixResult<byte[]>> FillAsync(RadixTemplate template, IReadOnlyDictionary<string, RadixValue> values, CancellationToken cancellationToken = default)
    {
        return ExecuteAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var parsed = ParseTemplate(template);
            var filled = TemplateEngine.Fill(
                parsed,
                values,
                _options.Compilation.DefaultLanguage,
                _options.Limits.MaxExpandedBytes,
                _options.Limits.MaxFieldBytes,
                _options.Limits.MaxIterations);
            return Task.FromResult(filled);
        });
    }

    /// <summary>Submits a document for durable processing.</summary>
    public async Task<RadixResult<string>> SubmitAsync(DocumentRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(request);
            ValidateValues(request.Values);
            var jobId = Guid.NewGuid().ToString("N");
            var compilation = request.Compilation ?? _options.Compilation;
            compilation.Validate();
            var signer = ResolveSigner(request.Signing, required: false);
            var record = new JobRecord
            {
                JobId = jobId,
                State = JobState.Accepted,
                TemplateBlob = await _store.PutBlobAsync(PackTemplate(request.Template), cancellationToken).ConfigureAwait(false),
                ValuesBlob = await _store.PutBlobAsync(ValueCodec.Encode(request.Values), cancellationToken).ConfigureAwait(false),
                SignerName = request.Signing.SignerName,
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
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow
            };

            if (signer is not null && request.Signing.SignerName is null)
            {
                var ephemeral = "job:" + jobId;
                _signers[ephemeral] = signer;
                record.SignerName = ephemeral;
            }

            await WriteJobAsync(record, cancellationToken).ConfigureAwait(false);
            await _parsePool.EnqueueAsync(jobId, cancellationToken).ConfigureAwait(false);
            return RadixResult<string>.Success(jobId);
        }
        catch (Exception exception)
        {
            return RadixResult<string>.Failure(ToError(exception));
        }
    }

    /// <summary>Waits until a job completes or fails.</summary>
    public async Task<RadixResult<DocumentResult>> WaitAsync(string jobId, CancellationToken cancellationToken = default)
    {
        try
        {
            var record = await WaitForTerminalAsync(jobId, cancellationToken).ConfigureAwait(false);
            if (record.State == JobState.Failed)
            {
                return RadixResult<DocumentResult>.Failure(record.Error ?? new RadixError(RadixErrorCode.Internal, "The job failed."));
            }

            if (record.SignedBlob is null)
            {
                return RadixResult<DocumentResult>.Failure(RadixErrorCode.InvalidJobState, "The job has no signed result.");
            }

            var pdf = _store.GetBlob(record.SignedBlob);
            var detached = record.DetachedBlob is null ? null : _store.GetBlob(record.DetachedBlob);
            return RadixResult<DocumentResult>.Success(new DocumentResult(jobId, pdf, detached));
        }
        catch (Exception exception)
        {
            return RadixResult<DocumentResult>.Failure(ToError(exception));
        }
    }

    /// <summary>Fills, compiles, and signs a document.</summary>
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
    public async Task<RadixResult<bool>> AcknowledgeAsync(string jobId, CancellationToken cancellationToken = default)
    {
        try
        {
            var record = ReadJob(jobId);
            if (record.State is not (JobState.Completed or JobState.Failed))
            {
                return RadixResult<bool>.Failure(RadixErrorCode.InvalidJobState, "Only completed or failed jobs can be acknowledged.");
            }

            foreach (var blob in new[] { record.TemplateBlob, record.ValuesBlob, record.FilledBlob, record.PdfBlob, record.SignedBlob, record.DetachedBlob })
            {
                if (!string.IsNullOrEmpty(blob))
                {
                    await _store.DeleteBlobAsync(blob, cancellationToken).ConfigureAwait(false);
                }
            }

            await _store.DeleteAsync("job/" + jobId, cancellationToken).ConfigureAwait(false);
            return RadixResult<bool>.Success(true);
        }
        catch (Exception exception)
        {
            return RadixResult<bool>.Failure(ToError(exception));
        }
    }

    /// <summary>Verifies a signed PDF or a detached signature.</summary>
    public RadixResult<VerificationResult> Verify(byte[] pdf, VerificationOptions? options = null)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(pdf);
            return RadixResult<VerificationResult>.Success(DocumentSigner.Verify(pdf, options ?? new VerificationOptions()));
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

    private async Task RecoverAsync(CancellationToken cancellationToken)
    {
        CleanupTemporaryDirectories();
        foreach (var key in _store.ScanKeys("job/"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var record = ReadJob(key["job/".Length..]);
            if (record.IsTerminal || record.State == JobState.AwaitingSigner)
            {
                continue;
            }

            await EnqueueAsync(record, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task EnqueueAsync(JobRecord record, CancellationToken cancellationToken)
    {
        var pool = record.State switch
        {
            JobState.Accepted => _parsePool,
            JobState.Parsed => _fillPool,
            JobState.Filled => _compilePool,
            JobState.Compiled => _signPool,
            _ => null
        };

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
            record = ReadJob(jobId);
        }
        catch (RadixFailureException)
        {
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

    private async Task ParseAsync(JobRecord record, CancellationToken cancellationToken)
    {
        var template = UnpackTemplate(_store.GetBlob(record.TemplateBlob));
        var parsed = ParseTemplate(template);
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

    private async Task FillAsync(JobRecord record, CancellationToken cancellationToken)
    {
        var template = UnpackTemplate(_store.GetBlob(record.TemplateBlob));
        var parsed = ParseTemplate(template);
        var values = ValueCodec.Decode(_store.GetBlob(record.ValuesBlob));
        var filled = TemplateEngine.Fill(
            parsed,
            values,
            record.DefaultLanguage,
            _options.Limits.MaxExpandedBytes,
            _options.Limits.MaxFieldBytes,
            _options.Limits.MaxIterations);
        var languages = new List<string> { record.DefaultLanguage };
        languages.AddRange(parsed.Schema.Placeholders.Select(field => field.Language).Where(language => language is not null)!);
        var source = SourceInjector.InjectLanguages(filled, record.DefaultLanguage, languages!);
        record.FilledBlob = await _store.PutBlobAsync(source, cancellationToken).ConfigureAwait(false);
        record.Languages = languages.Distinct(StringComparer.Ordinal).ToList();
        record.State = JobState.Filled;
        record.UpdatedAt = DateTimeOffset.UtcNow;
        await WriteJobAsync(record, cancellationToken).ConfigureAwait(false);
        await _compilePool.EnqueueAsync(record.JobId, cancellationToken).ConfigureAwait(false);
    }

    private async Task CompileAsync(JobRecord record, CancellationToken cancellationToken)
    {
        var template = UnpackTemplate(_store.GetBlob(record.TemplateBlob));
        var source = _store.GetBlob(record.FilledBlob!);
        var cacheKey = "cache/pdf/" + Convert.ToHexString(SHA256.HashData(source)) + "/" + record.Engine + "/" + record.UseLatexmk;
        byte[] pdf;
        if (_store.TryGet(cacheKey, out var cachedId))
        {
            pdf = _store.GetBlob(Encoding.UTF8.GetString(cachedId));
        }
        else
        {
            var compilation = new CompilationOptions
            {
                TexDirectory = record.TexDirectory ?? _options.Compilation.TexDirectory,
                Engine = record.Engine,
                UseLatexmk = record.UseLatexmk,
                Timeout = _options.Compilation.Timeout,
                DefaultLanguage = record.DefaultLanguage,
                RequireEmbeddedFonts = record.RequireEmbeddedFonts
            };
            pdf = await _compiler.CompileAsync(source, template.Assets, record.Languages, compilation, cancellationToken).ConfigureAwait(false);
            var blob = await _store.PutBlobAsync(pdf, cancellationToken).ConfigureAwait(false);
            await _store.PutAsync(cacheKey, Encoding.UTF8.GetBytes(blob), cancellationToken).ConfigureAwait(false);
        }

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

    private async Task SignAsync(JobRecord record, CancellationToken cancellationToken)
    {
        if (record.SignerName is null || !_signers.TryGetValue(record.SignerName, out var signer))
        {
            record.State = JobState.AwaitingSigner;
            record.UpdatedAt = DateTimeOffset.UtcNow;
            await WriteJobAsync(record, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (record.CertificateThumbprint is not null &&
            !string.Equals(record.CertificateThumbprint, signer.Certificate.Thumbprint, StringComparison.OrdinalIgnoreCase))
        {
            throw new RadixFailureException(RadixErrorCode.Signing, "The registered signer does not match the certificate recorded for this job.");
        }

        var pdf = _store.GetBlob(record.PdfBlob!);
        var options = new SigningOptions
        {
            Signer = signer,
            Profile = record.Profile,
            Detached = record.Detached,
            Reason = record.Reason,
            Location = record.Location,
            Appearance = record.Appearance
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
        CompleteWaiters(record);
    }

    private ParsedTemplate ParseTemplate(RadixTemplate template)
    {
        if (template.Source.Length > _options.Limits.MaxTemplateBytes)
        {
            throw new RadixFailureException(RadixErrorCode.ResourceLimit, "The template exceeds the maximum size.");
        }

        var hash = Convert.ToHexString(SHA256.HashData(template.Source.Span));
        return _parsedCache.GetOrAdd(hash, _ => TemplateEngine.Parse(template.Source.ToArray(), _options.Limits.MaxNestingDepth));
    }

    private void ValidateValues(IReadOnlyDictionary<string, RadixValue> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count > _options.Limits.MaxFields)
        {
            throw new RadixFailureException(RadixErrorCode.ResourceLimit, "The request contains too many fields.");
        }
    }

    private IRadixSigner? ResolveSigner(SigningOptions options, bool required)
    {
        if (options.SignerName is not null)
        {
            if (_signers.TryGetValue(options.SignerName, out var registered))
            {
                return registered;
            }

            if (required)
            {
                throw new RadixFailureException(RadixErrorCode.Signing, $"The signer '{options.SignerName}' is not registered.");
            }

            return null;
        }

        if (options.Signer is not null || options.Certificate is not null || options.Pkcs12 is not null)
        {
            return DocumentSigner.LoadSigner(options);
        }

        if (required)
        {
            throw new RadixFailureException(RadixErrorCode.Signing, "No signing certificate or signer was supplied.");
        }

        return null;
    }

    private async Task<JobRecord> WaitForTerminalAsync(string jobId, CancellationToken cancellationToken)
    {
        var record = ReadJob(jobId);
        if (record.State is JobState.Completed or JobState.Failed)
        {
            return record;
        }

        var waiter = _waiters.GetOrAdd(jobId, _ => new TaskCompletionSource<JobRecord>(TaskCreationOptions.RunContinuationsAsynchronously));
        record = ReadJob(jobId);
        if (record.State is JobState.Completed or JobState.Failed)
        {
            return record;
        }

        await using var registration = cancellationToken.Register(() => waiter.TrySetCanceled(cancellationToken));
        return await waiter.Task.ConfigureAwait(false);
    }

    private void CompleteWaiters(JobRecord record)
    {
        if (_waiters.TryRemove(record.JobId, out var waiter))
        {
            waiter.TrySetResult(record);
        }
    }

    private JobRecord ReadJob(string jobId)
    {
        if (!_store.TryGet("job/" + jobId, out var data))
        {
            throw new RadixFailureException(RadixErrorCode.JobNotFound, $"The job '{jobId}' was not found.");
        }

        return JsonSerializer.Deserialize<JobRecord>(data, JsonOptions)
            ?? throw new RadixFailureException(RadixErrorCode.StorageCorruption, "A stored job record is invalid.");
    }

    private void WriteJob(JobRecord record) =>
        WriteJobAsync(record, CancellationToken.None).GetAwaiter().GetResult();

    private Task WriteJobAsync(JobRecord record, CancellationToken cancellationToken) =>
        _store.PutAsync("job/" + record.JobId, JsonSerializer.SerializeToUtf8Bytes(record, JsonOptions), cancellationToken);

    private static byte[] PackTemplate(RadixTemplate template)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(template.RootName);
            writer.Write(template.Source.Length);
            writer.Write(template.Source.Span);
            writer.Write(template.Assets.Count);
            foreach (var asset in template.Assets.OrderBy(asset => asset.Key, StringComparer.Ordinal))
            {
                writer.Write(asset.Key);
                writer.Write(asset.Value.Length);
                writer.Write(asset.Value);
            }
        }

        return stream.ToArray();
    }

    private static RadixTemplate UnpackTemplate(byte[] data)
    {
        using var stream = new MemoryStream(data, writable: false);
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        var root = reader.ReadString();
        var sourceLength = reader.ReadInt32();
        var source = reader.ReadBytes(sourceLength);
        var assetCount = reader.ReadInt32();
        var assets = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        for (var i = 0; i < assetCount; i++)
        {
            var name = reader.ReadString();
            var length = reader.ReadInt32();
            assets[name] = reader.ReadBytes(length);
        }

        var template = RadixTemplate.FromUtf8(source);
        if (assets.Count == 0)
        {
            return template;
        }

        return RadixTemplate.FromZip(CreateArchive(root, source, assets), new RadixLimits(), root);
    }

    private static byte[] CreateArchive(string root, byte[] source, IReadOnlyDictionary<string, byte[]> assets)
    {
        using var stream = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(zip, root, source);
            foreach (var asset in assets)
            {
                WriteEntry(zip, asset.Key, asset.Value);
            }
        }

        return stream.ToArray();
    }

    private static void WriteEntry(System.IO.Compression.ZipArchive zip, string name, byte[] data)
    {
        var entry = zip.CreateEntry(name);
        using var output = entry.Open();
        output.Write(data);
    }

    private static void CleanupTemporaryDirectories()
    {
        foreach (var directory in Directory.EnumerateDirectories(Path.GetTempPath(), "radix-compile-*"))
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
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
