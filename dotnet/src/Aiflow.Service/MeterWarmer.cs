using Aiflow.Tools;

namespace Aiflow.Service;

/// <summary>
/// The background compute of the session meter in the service (<see cref="SessionMeter.Defer"/>): the panel state never
/// parses a transcript; the sessions it finds stale come here, those of open tasks before those of final ones. One
/// thread parses them one by one (<see cref="SessionMeter.Refresh"/> skips a key computed already), stores each result
/// and calls <c>changed</c> after a batch, so the panel polls the new numbers.
/// </summary>
public sealed class MeterWarmer : IMeterQueue, IDisposable
{
    /// <summary>A long batch still wakes the panel at least this often.</summary>
    public static readonly TimeSpan NotifyEvery = TimeSpan.FromSeconds(2);

    private readonly object _gate = new();
    private readonly LinkedList<string> _active = new();
    private readonly LinkedList<string> _rest = new();
    private readonly Dictionary<string, (LinkedListNode<string> Node, bool Active)> _queued = new(StringComparer.Ordinal);
    private readonly Func<string, MeterRow?> _compute;
    private readonly Action<string, MeterRow>? _save;
    private readonly Action _changed;
    private readonly TimeProvider _clock;
    private Thread? _thread;
    private bool _stopping;

    /// <summary>
    /// <paramref name="compute"/>: the compute of one session (default <see cref="SessionMeter.Refresh"/>);
    /// <paramref name="save"/>: stores a computed session; <paramref name="changed"/>: the state changed.
    /// </summary>
    public MeterWarmer(Action<string, MeterRow>? save, Action changed, TimeProvider? clock = null,
        Func<string, MeterRow?>? compute = null)
    {
        _save = save;
        _changed = changed;
        _clock = clock ?? TimeProvider.System;
        _compute = compute ?? SessionMeter.Refresh;
    }

    /// <summary>The sessions waiting, in the order they will be computed (for tests).</summary>
    public List<string> Pending()
    {
        lock (_gate)
        {
            return [.. _active, .. _rest];
        }
    }

    public void Enqueue(string sessionId, bool active)
    {
        lock (_gate)
        {
            if (_queued.TryGetValue(sessionId, out var queued))
            {
                if (!active || queued.Active)
                {
                    return;
                }

                _rest.Remove(queued.Node); // a final task's session became an open task's: it moves forward
            }

            _queued[sessionId] = ((active ? _active : _rest).AddLast(sessionId), active);
            Monitor.Pulse(_gate);
        }
    }

    /// <summary>Starts the thread.</summary>
    public void Start()
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = "aiflow-meter", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    /// <summary>
    /// Computes the waiting sessions until none is left (the loop of the thread, also for tests). → how many were
    /// computed (parsed).
    /// </summary>
    public int Drain()
    {
        var computed = 0;
        var notified = _clock.GetUtcNow();
        while (Next() is { } sid)
        {
            MeterRow? row = null;
            try
            {
                row = _compute(sid);
            }
#pragma warning disable CA1031 // one bad transcript must not stop the others
            catch (Exception)
#pragma warning restore CA1031
            {
            }

            if (row is null)
            {
                continue;
            }

            computed++;
            try
            {
                _save?.Invoke(sid, row);
            }
#pragma warning disable CA1031 // the numbers are shown without the store too
            catch (Exception)
#pragma warning restore CA1031
            {
            }

            if (_clock.GetUtcNow() - notified >= NotifyEvery)
            {
                notified = _clock.GetUtcNow();
                _changed();
            }
        }

        if (computed > 0)
        {
            _changed();
        }

        return computed;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _stopping = true;
            Monitor.PulseAll(_gate);
        }
    }

    private string? Next()
    {
        lock (_gate)
        {
            if (_stopping)
            {
                return null;
            }

            var list = _active.Count > 0 ? _active : _rest.Count > 0 ? _rest : null;
            if (list?.First is not { } first)
            {
                return null;
            }

            list.RemoveFirst();
            _queued.Remove(first.Value);
            return first.Value;
        }
    }

    private void Loop()
    {
        while (true)
        {
            lock (_gate)
            {
                while (!_stopping && _active.Count == 0 && _rest.Count == 0)
                {
                    Monitor.Wait(_gate);
                }

                if (_stopping)
                {
                    return;
                }
            }

            Drain();
        }
    }
}
