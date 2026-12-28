using System.Collections.Concurrent;
using System.Text.Json;
using Radix.Jobs;
using Radix.Templates;

namespace Radix;

public sealed partial class RadixProcessor
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JobRecord>> _waiters = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ParsedTemplate> _parsedCache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task<ParsedTemplate>>> _parseFlights = new(StringComparer.Ordinal);

    private async Task<JobRecord> WaitForTerminalAsync(string jobId, CancellationToken cancellationToken)
    {
        var record = ReadJob(jobId);
        if (IsWaitComplete(record.State))
        {
            return record;
        }

        var waiter = _waiters.GetOrAdd(jobId, _ => new TaskCompletionSource<JobRecord>(TaskCreationOptions.RunContinuationsAsynchronously));
        record = ReadJob(jobId);
        if (IsWaitComplete(record.State))
        {
            return record;
        }

        await using var registration = cancellationToken.Register(() => waiter.TrySetCanceled(cancellationToken));
        return await waiter.Task.ConfigureAwait(false);
    }

    private static bool IsWaitComplete(JobState state) =>
        state is JobState.Completed or JobState.Failed or JobState.AwaitingSigner;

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

    private async Task<JobRecord> ReadJobAsync(string jobId, CancellationToken cancellationToken)
    {
        var stored = await _store.TryGetAsync("job/" + jobId, cancellationToken).ConfigureAwait(false);
        if (!stored.Found)
        {
            throw new RadixFailureException(RadixErrorCode.JobNotFound, $"The job '{jobId}' was not found.");
        }

        return JsonSerializer.Deserialize<JobRecord>(stored.Value, JsonOptions)
            ?? throw new RadixFailureException(RadixErrorCode.StorageCorruption, "A stored job record is invalid.");
    }

    private Task WriteJobAsync(JobRecord record, CancellationToken cancellationToken) =>
        _store.PutAsync("job/" + record.JobId, JsonSerializer.SerializeToUtf8Bytes(record, JsonOptions), cancellationToken);
}
