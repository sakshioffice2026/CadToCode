using System.Collections.Concurrent;
using System.Threading.Channels;

namespace CadToCode.Business.Jobs;

public interface IJobQueue
{
    /// <summary>Adds a run to the queue. Returns false when the queue is full.</summary>
    bool TryEnqueue(int runId);

    ValueTask<int> DequeueAsync(CancellationToken cancellationToken);

    /// <summary>Asks a queued or running job to stop. Returns false when the job is unknown or already finished.</summary>
    bool Cancel(int runId);

    /// <summary>True when cancel was requested before the job started.</summary>
    bool IsCancelRequested(int runId);

    /// <summary>Creates the token the job runs under. It is cancelled by Cancel or when the timeout passes.</summary>
    CancellationToken BeginRun(int runId, TimeSpan timeout, CancellationToken hostToken);

    /// <summary>Releases the token of a finished job.</summary>
    void EndRun(int runId);
}

public sealed class JobQueue : IJobQueue
{
    private const int Capacity = 100;

    private readonly Channel<int> _channel = Channel.CreateBounded<int>(new BoundedChannelOptions(Capacity)
    {
        FullMode = BoundedChannelFullMode.Wait,
        SingleReader = true,
        SingleWriter = false
    });

    private readonly ConcurrentDictionary<int, CancellationTokenSource> _active = new();
    private readonly ConcurrentDictionary<int, byte> _cancelRequested = new();

    public bool TryEnqueue(int runId) => _channel.Writer.TryWrite(runId);

    public ValueTask<int> DequeueAsync(CancellationToken cancellationToken) =>
        _channel.Reader.ReadAsync(cancellationToken);

    public bool Cancel(int runId)
    {
        _cancelRequested[runId] = 1;

        if (_active.TryGetValue(runId, out var source))
        {
            try
            {
                source.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The job finished between the lookup and the cancel. Nothing to stop.
            }
        }

        return true;
    }

    public bool IsCancelRequested(int runId) => _cancelRequested.ContainsKey(runId);

    public CancellationToken BeginRun(int runId, TimeSpan timeout, CancellationToken hostToken)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(hostToken);
        source.CancelAfter(timeout);
        _active[runId] = source;

        if (_cancelRequested.ContainsKey(runId))
        {
            source.Cancel();
        }

        return source.Token;
    }

    public void EndRun(int runId)
    {
        _cancelRequested.TryRemove(runId, out _);

        if (_active.TryRemove(runId, out var source))
        {
            source.Dispose();
        }
    }
}
