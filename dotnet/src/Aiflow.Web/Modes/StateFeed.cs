using System.Buffers;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aiflow.Server.Modes;

/// <summary>
/// The state of the panel (<c>GET /api/state</c>) for the pages that stay connected: built once for all of them, then sent
/// as the parts that changed. At most one build runs at a time; what asks for one during a build shares the next one. A
/// build starts on a change of the queue (<see cref="ChangeFeed"/>), when a page asks and at an interval. Without
/// subscribers nothing is built.
/// </summary>
public sealed class StateFeed(Func<CancellationToken, Task<JsonObject>> build, ChangeFeed changes)
{
    private readonly object _gate = new();
    private readonly List<StateSubscriber> _subscribers = [];
    private bool _running;
    private TaskCompletionSource _wake = NewSignal();
    private CancellationTokenSource? _building;

    // the number of the last build that started, and of the last one that gave the state below
    private long _started;
    private long _done;

    // a published state is never modified: its messages are written from it later
    private JsonObject? _state;
    private long _rev;
    private byte[]? _full;
    private byte[]? _patch;

    /// <summary>The time between two builds while a page is visible.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The same while every page is hidden.</summary>
    public TimeSpan HiddenInterval { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>The same while the sessions of a project are still read in the background.</summary>
    public TimeSpan LoadingInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>A new reader; its first state is of a build that starts after this call.</summary>
    public StateSubscriber Subscribe(bool visible)
    {
        lock (_gate)
        {
            var subscriber = new StateSubscriber(this, _started + 1) { Visible = visible };
            _subscribers.Add(subscriber);
            Wake();
            return subscriber;
        }
    }

    internal void Show(StateSubscriber subscriber, bool visible)
    {
        lock (_gate)
        {
            subscriber.Visible = visible;
            if (visible)
            {
                Wake();
            }
        }
    }

    internal void Refresh(StateSubscriber subscriber, long id)
    {
        lock (_gate)
        {
            subscriber.Refreshes.Add((id, _started + 1));
            Wake();
        }
    }

    internal void Leave(StateSubscriber subscriber)
    {
        lock (_gate)
        {
            if (_subscribers.Remove(subscriber) && _subscribers.Count == 0)
            {
                _building?.Cancel();
                _wake.TrySetResult();
            }
        }
    }

    // what the subscriber has not got yet: the last state (a patch when it has the one before), then its answered refreshes
    internal List<byte[]> Take(StateSubscriber subscriber)
    {
        lock (_gate)
        {
            var messages = new List<byte[]>();
            if (subscriber.Error is { } error)
            {
                subscriber.Error = null;
                messages.Add(LiveJson.Bytes(new JsonObject { ["type"] = "error", ["message"] = error }));
            }

            if (_state is not null && _done >= subscriber.FirstBuild && subscriber.Rev != _rev)
            {
                messages.Add(_patch is not null && subscriber.Rev == _rev - 1 ? _patch : _full ??= StatePatch.Full(_state, _rev));
                subscriber.Rev = _rev;
            }

            foreach (var (id, _) in subscriber.Refreshes.Where(r => r.Build <= _done))
            {
                messages.Add(LiveJson.Bytes(new JsonObject { ["type"] = "refreshed", ["id"] = id }));
            }

            subscriber.Refreshes.RemoveAll(r => r.Build <= _done);
            return messages;
        }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    // in the lock
    private void Wake()
    {
        _wake.TrySetResult();
        if (!_running)
        {
            _running = true;
            _ = Task.Run(RunAsync);
        }
    }

    private async Task RunAsync()
    {
        while (true)
        {
            // before the build: a change during it starts the next one
            var gen = changes.Current;
            long number;
            JsonObject? before;
            CancellationTokenSource building;
            lock (_gate)
            {
                if (_subscribers.Count == 0)
                {
                    _running = false;
                    _state = null;
                    _full = _patch = null;
                    return;
                }

                number = ++_started;
                before = _state;
                _wake = NewSignal();
                building = _building = new CancellationTokenSource();
            }

            JsonObject? state = null;
            byte[]? patch = null;
            string? error = null;
            try
            {
                // a build blocks its thread: the store and the session cache are synchronous
                state = await Task.Run(() => build(building.Token));
                patch = before is null ? null : StatePatch.Between(before, state, _rev);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                state = null;
                error = e.Message;
            }

            TimeSpan interval;
            Task wake;
            lock (_gate)
            {
                _building = null;
                if (state is not null)
                {
                    // each build is a new revision, also without a change: the page sees that the service is there
                    (_state, _done, _patch, _full) = (state, number, patch, null);
                    _rev++;
                }

                foreach (var subscriber in _subscribers)
                {
                    if (error is null)
                    {
                        subscriber.Error = null;
                    }
                    else if (subscriber.FirstBuild <= number)
                    {
                        subscriber.Error = error;
                        subscriber.Refreshes.RemoveAll(r => r.Build <= number); // the error is their answer
                    }

                    subscriber.Signal();
                }

                interval = state is not null && SessionsLoading(state) ? LoadingInterval
                    : _subscribers.Exists(s => s.Visible) ? Interval : HiddenInterval;
                wake = _wake.Task;
            }

            building.Dispose();
            using var stop = new CancellationTokenSource();
            await Task.WhenAny(wake, changes.WaitAsync(gen, interval, stop.Token));
            await stop.CancelAsync();
        }
    }

    private static bool SessionsLoading(JsonObject state) =>
        state["projects"] is JsonArray projects && projects.OfType<JsonObject>()
            .Any(p => p["sessions_loading"] is JsonValue v && v.TryGetValue<bool>(out var loading) && loading);
}

/// <summary>One page that reads <see cref="StateFeed"/>. A page that does not keep up gets the last state, no queue of old ones.</summary>
public sealed class StateSubscriber : IDisposable
{
    private readonly StateFeed _feed;
    private readonly SemaphoreSlim _news = new(0, 1);

    internal StateSubscriber(StateFeed feed, long firstBuild) => (_feed, FirstBuild) = (feed, firstBuild);

    // all of these in the lock of the feed
    internal long FirstBuild { get; }

    internal long? Rev { get; set; }

    internal bool Visible { get; set; }

    internal string? Error { get; set; }

    internal List<(long Id, long Build)> Refreshes { get; } = [];

    /// <summary>The page is on screen or not; one that becomes visible starts a build at once.</summary>
    public void Show(bool visible) => _feed.Show(this, visible);

    /// <summary>Asks for a state whose build starts after this call; <c>refreshed</c> with <paramref name="id"/> follows it.</summary>
    public void Refresh(long id) => _feed.Refresh(this, id);

    /// <summary>The next messages for the page, in UTF-8.</summary>
    public async Task<IReadOnlyList<byte[]>> NextAsync(CancellationToken ct)
    {
        while (true)
        {
            var messages = _feed.Take(this);
            if (messages.Count > 0)
            {
                return messages;
            }

            await _news.WaitAsync(ct);
        }
    }

    public void Dispose()
    {
        _feed.Leave(this); // no signal comes after it
        _news.Dispose();
    }

    // in the lock of the feed
    internal void Signal()
    {
        if (_news.CurrentCount == 0)
        {
            _news.Release();
        }
    }
}

/// <summary>The JSON of the messages: Cyrillic as it is, not as <c>\u0000</c>; the page never puts it into HTML.</summary>
internal static class LiveJson
{
    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static byte[] Bytes(JsonNode message) => Write(w => message.WriteTo(w));

    public static byte[] Write(Action<Utf8JsonWriter> write)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            write(writer);
        }

        return buffer.WrittenSpan.ToArray();
    }
}

/// <summary>The messages <c>state</c> and <c>patch</c> of <see cref="LiveRoutes"/>.</summary>
internal static class StatePatch
{
    public static byte[] Full(JsonObject state, long rev) => LiveJson.Write(w =>
    {
        w.WriteStartObject();
        w.WriteString("type", "state");
        w.WriteNumber("rev", rev);
        w.WritePropertyName("state");
        state.WriteTo(w);
        w.WriteEndObject();
    });

    /// <summary>
    /// What turns <paramref name="before"/> (revision <paramref name="from"/>) into <paramref name="after"/>. Null: its
    /// projects or tasks have no unique names, then only the full state helps.
    /// </summary>
    public static byte[]? Between(JsonObject before, JsonObject after, long from)
    {
        if (Rows(before["projects"], "key") is not { } oldProjects || Rows(after["projects"], "key") is not { } newProjects)
        {
            return null;
        }

        var tasks = new Dictionary<string, (List<(string Id, JsonObject Row)> Old, List<(string Id, JsonObject Row)> New)>(StringComparer.Ordinal);
        var old = oldProjects.ToDictionary(p => p.Id, p => p.Row, StringComparer.Ordinal);
        foreach (var (key, project) in newProjects)
        {
            // rows are compared one by one only when both sides have a list; else `tasks` is a field like the others
            if (old.TryGetValue(key, out var was) && was["tasks"] is JsonArray && project["tasks"] is JsonArray)
            {
                if (Rows(was["tasks"], "id") is not { } a || Rows(project["tasks"], "id") is not { } b)
                {
                    return null;
                }

                tasks[key] = (a, b);
            }
        }

        return LiveJson.Write(w =>
        {
            w.WriteStartObject();
            w.WriteString("type", "patch");
            w.WriteNumber("from", from);
            w.WriteNumber("rev", from + 1);
            Fields(w, before, after, "projects");
            w.WriteStartArray("projects");
            foreach (var (key, project) in newProjects)
            {
                var was = old.GetValueOrDefault(key);
                if (was is not null && JsonNode.DeepEquals(was, project))
                {
                    continue;
                }

                w.WriteStartObject();
                w.WriteString("key", key);
                if (tasks.TryGetValue(key, out var rows))
                {
                    Fields(w, was!, project, "tasks");
                    Tasks(w, rows.Old, rows.New);
                }
                else
                {
                    Fields(w, was ?? [], project, except: null);
                }

                w.WriteEndObject();
            }

            w.WriteEndArray();
            Order(w, oldProjects, newProjects);
            w.WriteEndObject();
        });
    }

    private static void Tasks(Utf8JsonWriter w, List<(string Id, JsonObject Row)> before, List<(string Id, JsonObject Row)> after)
    {
        var old = before.ToDictionary(t => t.Id, t => t.Row, StringComparer.Ordinal);
        var changed = after.Where(t => !JsonNode.DeepEquals(old.GetValueOrDefault(t.Id), t.Row)).ToList();
        if (changed.Count > 0)
        {
            w.WriteStartArray("tasks");
            foreach (var (_, row) in changed)
            {
                row.WriteTo(w);
            }

            w.WriteEndArray();
        }

        Order(w, before, after);
    }

    // all names, only when the list or its order changed
    private static void Order(Utf8JsonWriter w, List<(string Id, JsonObject Row)> before, List<(string Id, JsonObject Row)> after)
    {
        if (before.Select(r => r.Id).SequenceEqual(after.Select(r => r.Id), StringComparer.Ordinal))
        {
            return;
        }

        w.WriteStartArray("order");
        foreach (var (id, _) in after)
        {
            w.WriteStringValue(id);
        }

        w.WriteEndArray();
    }

    private static void Fields(Utf8JsonWriter w, JsonObject before, JsonObject after, string? except)
    {
        var changed = after.Where(f => f.Key != except
            && !(before.TryGetPropertyValue(f.Key, out var was) && JsonNode.DeepEquals(was, f.Value))).ToList();
        if (changed.Count > 0)
        {
            w.WriteStartObject("set");
            foreach (var (name, value) in changed)
            {
                w.WritePropertyName(name);
                if (value is null)
                {
                    w.WriteNullValue();
                }
                else
                {
                    value.WriteTo(w);
                }
            }

            w.WriteEndObject();
        }

        var gone = before.Where(f => f.Key != except && !after.ContainsKey(f.Key)).Select(f => f.Key).ToList();
        if (gone.Count > 0)
        {
            w.WriteStartArray("unset");
            foreach (var name in gone)
            {
                w.WriteStringValue(name);
            }

            w.WriteEndArray();
        }
    }

    // the rows with their names, null when a name is missing or repeats
    private static List<(string Id, JsonObject Row)>? Rows(JsonNode? list, string name)
    {
        var rows = new List<(string, JsonObject)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in list as JsonArray ?? [])
        {
            if (item is not JsonObject row || row[name] is not JsonValue v || !v.TryGetValue<string>(out var id) || !seen.Add(id))
            {
                return null;
            }

            rows.Add((id, row));
        }

        return rows;
    }
}
