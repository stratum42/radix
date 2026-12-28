using System.Collections.Concurrent;
using MiPdf.Signatures;
using Radix.Jobs;
using Radix.Signing;

namespace Radix;

public sealed partial class RadixProcessor
{
    private readonly ConcurrentDictionary<string, IRadixSigner> _signers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ITimestampClient> _timestampClients = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, IRevocationSource> _revocationSources = new(StringComparer.Ordinal);

    /// <summary>Registers a named signer for recovered and submitted jobs.</summary>
    /// <param name="name">The signer name stored on the job.</param>
    /// <param name="signer">The signer used for jobs that name it.</param>
    public void RegisterSigner(string name, IRadixSigner signer)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(signer);
        _signers[name] = signer;
        ResumeWaitingJobsAsync().GetAwaiter().GetResult();
    }

    /// <summary>Registers a named timestamp client for recovered and submitted jobs.</summary>
    /// <param name="name">The timestamp client name stored on the job.</param>
    /// <param name="client">The timestamp client used for jobs that name it.</param>
    public void RegisterTimestampClient(string name, ITimestampClient client)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(client);
        _timestampClients[name] = client;
        ResumeWaitingJobsAsync().GetAwaiter().GetResult();
    }

    /// <summary>Registers a named revocation source for recovered and submitted jobs.</summary>
    /// <param name="name">The revocation source name stored on the job.</param>
    /// <param name="source">The revocation source used for jobs that name it.</param>
    public void RegisterRevocationSource(string name, IRevocationSource source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(source);
        _revocationSources[name] = source;
        ResumeWaitingJobsAsync().GetAwaiter().GetResult();
    }

    private void BindSigningMaterial(JobRecord record, SigningOptions options, IRadixSigner? signer)
    {
        if (signer is not null && options.SignerName is null)
        {
            var ephemeral = "job:" + record.JobId;
            _signers[ephemeral] = signer;
            record.SignerName = ephemeral;
        }

        if (options.TimestampClient is not null && options.TimestampClientName is null)
        {
            var ephemeral = "timestamp:" + record.JobId;
            _timestampClients[ephemeral] = options.TimestampClient;
            record.TimestampClientName = ephemeral;
        }

        if (options.RevocationSource is not null && options.RevocationSourceName is null)
        {
            var ephemeral = "revocation:" + record.JobId;
            _revocationSources[ephemeral] = options.RevocationSource;
            record.RevocationSourceName = ephemeral;
        }
    }

    private async Task ResumeWaitingJobsAsync()
    {
        foreach (var jobId in _store.ScanKeys("job/"))
        {
            var record = ReadJob(jobId["job/".Length..]);
            if (record.State == JobState.AwaitingSigner && SigningMaterialReady(record))
            {
                // Signing material is held in memory, so a waiting job resumes only after it is registered again.
                record.State = JobState.Compiled;
                await WriteJobAsync(record, CancellationToken.None).ConfigureAwait(false);
                await _signPool.EnqueueAsync(record.JobId, _lifetime.Token).ConfigureAwait(false);
            }
        }
    }

    private bool SigningMaterialReady(JobRecord record)
    {
        if (record.SignerName is null || !_signers.ContainsKey(record.SignerName))
        {
            return false;
        }

        if (record.Profile is PadesProfile.BaselineT or PadesProfile.BaselineLT or PadesProfile.BaselineLTA &&
            (record.TimestampClientName is null || !_timestampClients.ContainsKey(record.TimestampClientName)))
        {
            return false;
        }

        if (record.Profile is PadesProfile.BaselineLT or PadesProfile.BaselineLTA &&
            (record.RevocationSourceName is null || !_revocationSources.ContainsKey(record.RevocationSourceName)))
        {
            return false;
        }

        return true;
    }

    private void ReleaseEphemeralSigningMaterial(JobRecord record)
    {
        if (record.SignerName == "job:" + record.JobId)
        {
            _signers.TryRemove(record.SignerName, out _);
        }

        if (record.TimestampClientName == "timestamp:" + record.JobId)
        {
            _timestampClients.TryRemove(record.TimestampClientName, out _);
        }

        if (record.RevocationSourceName == "revocation:" + record.JobId)
        {
            _revocationSources.TryRemove(record.RevocationSourceName, out _);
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
}
