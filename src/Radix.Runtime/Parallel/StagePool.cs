using System.Threading.Channels;

namespace Radix.Runtime.Parallel;

/// <summary>Runs a fixed number of dedicated workers over a bounded queue. Each worker runs one stage at a time.</summary>
/// <typeparam name="T">The work item type.</typeparam>
internal sealed class StagePool<T> : IAsyncDisposable
{
    private readonly Channel<T> _channel;
    private readonly Thread[] _workers;
    private readonly Func<T, CancellationToken, Task> _handler;
    private readonly CancellationTokenSource _stop = new();
    private int _disposed;

    internal StagePool(string name, int workerCount, int capacity, Func<T, CancellationToken, Task> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workerCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        ArgumentNullException.ThrowIfNull(handler);

        _handler = handler;
        _channel = Channel.CreateBounded<T>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = workerCount == 1,
            SingleWriter = false,
            AllowSynchronousContinuations = false
        });

        _workers = new Thread[workerCount];
        for (var i = 0; i < workerCount; i++)
        {
            var worker = new Thread(Run)
            {
                IsBackground = true,
                Name = $"{name}-{i}"
            };
            _workers[i] = worker;
            worker.Start();
        }
    }

    /// <summary>Enqueues an item, waiting when the queue is full.</summary>
    internal ValueTask EnqueueAsync(T item, CancellationToken cancellationToken) =>
        _channel.Writer.WriteAsync(item, cancellationToken);

    private void Run()
    {
        // Each dedicated worker blocks here until its current stage finishes. Stage work stays off the thread pool.
        var reader = _channel.Reader;
        var token = _stop.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (!reader.WaitToReadAsync(token).AsTask().GetAwaiter().GetResult())
                {
                    break;
                }

                while (reader.TryRead(out var item))
                {
                    try
                    {
                        _handler(item, token).GetAwaiter().GetResult();
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception)
                    {
                        // The handler records the failure on the job. The worker continues.
                    }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _channel.Writer.TryComplete();
        await _stop.CancelAsync().ConfigureAwait(false);
        foreach (var worker in _workers)
        {
            worker.Join(TimeSpan.FromSeconds(10));
        }

        _stop.Dispose();
    }
}
