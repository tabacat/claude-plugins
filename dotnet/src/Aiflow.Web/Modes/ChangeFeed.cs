namespace Aiflow.Server.Modes;

/// <summary>
/// <c>changed</c> and <c>wait_changed</c> of <c>aiflow_service.py</c>: a counter of queue changes for the long poll
/// <c>/api/wait</c>. The service moves it after a pass with events, so the panel does not lag behind a desktop
/// notification by its own poll interval.
/// </summary>
public sealed class ChangeFeed
{
    private readonly object _gate = new();
    private int _gen;
    private TaskCompletionSource _next = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The counter now.</summary>
    public int Current
    {
        get
        {
            lock (_gate)
            {
                return _gen;
            }
        }
    }

    /// <summary><c>changed</c>: the queue changed; wakes every waiter.</summary>
    public void Changed()
    {
        TaskCompletionSource woken;
        lock (_gate)
        {
            _gen++;
            woken = _next;
            _next = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        woken.TrySetResult();
    }

    /// <summary>
    /// <c>wait_changed</c>: waits until the counter differs from <paramref name="gen"/>, but not longer than
    /// <paramref name="timeout"/>; returns the counter then.
    /// </summary>
    public async Task<int> WaitAsync(int gen, TimeSpan timeout, CancellationToken ct = default)
    {
        Task next;
        lock (_gate)
        {
            if (_gen != gen || timeout <= TimeSpan.Zero)
            {
                return _gen;
            }

            next = _next.Task;
        }

        try
        {
            await next.WaitAsync(timeout, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // no change in time: the same counter
        }

        return Current;
    }

    /// <summary>The blocking form of <see cref="WaitAsync"/>.</summary>
    public int Wait(int gen, TimeSpan timeout) => WaitAsync(gen, timeout).GetAwaiter().GetResult();
}

/// <summary>
/// The sessions and the repository address of one project for the local panel (<c>_Cache</c> of <c>aiflow_ui.py</c>):
/// the service gives a cache that reads <c>claude agents</c> in the background; without one the panel shows no sessions.
/// </summary>
public interface ISessionCache
{
    /// <summary>The sessions (null: none known), the repository address and whether the sessions are loaded.</summary>
    (System.Text.Json.Nodes.JsonObject? Sessions, string RepoUrl, bool Loaded) Get(string key, Aiflow.Core.Store store);
}

/// <summary>
/// Where <c>POST /api/notify</c> of the service panel puts external events (<c>submit_event</c>), and the token it
/// checks (<c>notify_token</c>).
/// </summary>
public interface IEventSink
{
    /// <summary>The notify token, different from the panel token.</summary>
    string NotifyToken();

    /// <summary><c>submit_event</c>: the result of one event (<c>{"ok": …}</c>).</summary>
    System.Text.Json.Nodes.JsonObject Submit(System.Text.Json.Nodes.JsonObject ev);
}
