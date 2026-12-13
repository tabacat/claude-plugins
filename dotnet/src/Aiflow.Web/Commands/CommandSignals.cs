using System.Collections.Concurrent;

namespace Aiflow.Server.Commands;

/// <summary>
/// In-memory signals of one process: "a command for this node was created" (wakes its long-poll) and
/// "the result of this command arrived" (wakes the waiting <c>POST /api/action</c>).
/// </summary>
public sealed class CommandSignals
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource> _nodes = new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<Guid, TaskCompletionSource> _results = new();

    /// <summary>
    /// A task that completes on the next <see cref="NotifyNode"/> for the node. Take it before the database
    /// check, so a command created between the check and the wait is not missed.
    /// </summary>
    public Task NodeSignal(string nodeId) =>
        _nodes.GetOrAdd(nodeId, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

    public void NotifyNode(string nodeId)
    {
        if (_nodes.TryRemove(nodeId, out var signal))
        {
            signal.TrySetResult();
        }
    }

    /// <summary>Starts watching for the result of a command; register it before the node can receive the command.</summary>
    public ResultWatch WatchResult(Guid commandId)
    {
        var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _results[commandId] = signal;
        return new ResultWatch(this, commandId, signal.Task);
    }

    public void NotifyResult(Guid commandId)
    {
        if (_results.TryRemove(commandId, out var signal))
        {
            signal.TrySetResult();
        }
    }

    /// <summary>Waits for <paramref name="signal"/> up to <paramref name="timeout"/> of real time; false on timeout.</summary>
    public static async Task<bool> WaitAsync(Task signal, TimeSpan timeout, CancellationToken ct)
    {
        if (timeout <= TimeSpan.Zero)
        {
            return signal.IsCompleted;
        }

        try
        {
            await signal.WaitAsync(timeout, ct);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    public sealed class ResultWatch(CommandSignals owner, Guid commandId, Task signal) : IDisposable
    {
        public Task Signal { get; } = signal;

        public void Dispose() => owner._results.TryRemove(commandId, out _);
    }
}
