using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;

namespace Aiflow.View;

/// <summary>What one cached state build of a project did: the counting seam of the tests and the slow-build log line.</summary>
public sealed class StateBuildInfo
{
    /// <summary><c>task.json</c> files parsed (new or changed since the last build).</summary>
    public int TaskParses { get; internal set; }

    /// <summary><c>review.json</c> files parsed.</summary>
    public int ReviewParses { get; internal set; }

    /// <summary>Session meter reads (<see cref="SessionMeter.Read"/>).</summary>
    public int MeterReads { get; internal set; }

    /// <summary>Task rows built in this build.</summary>
    public int RowsBuilt { get; internal set; }

    /// <summary>Rows of finished tasks taken from the cache.</summary>
    public int RowsReused { get; internal set; }
}

/// <summary>
/// The long-lived cache of the panel state (<see cref="ViewState.BuildState"/>), by project key. A build parses only the
/// task and review files whose write time or length changed, and reuses the built row of a finished task (merged, done,
/// cancelled, answered; not a goal) while every input of that row is the same. Rows of open tasks, <c>stats</c> and the
/// rest of the state are built on every request from the cached parsed files. One build per project runs at a time: a
/// request that comes during a build waits for it and gets a copy of its result. A failed build is not kept: the next
/// request builds again.
/// </summary>
public sealed class StateCache
{
    /// <summary>
    /// The longest a finished row is reused. A transcript of a finished task's session that the meter has not recorded
    /// yet is not looked at for a reused row, so such a change shows up at the latest after this time.
    /// </summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(10);

    private readonly object _gate = new();
    private readonly Dictionary<string, ProjectCache> _projects = new(StringComparer.Ordinal);

    /// <summary>The counts of the last build of the project <paramref name="key"/>; null: not built yet.</summary>
    public StateBuildInfo? LastBuild(string key)
    {
        lock (_gate)
        {
            return _projects.TryGetValue(key, out var p) ? p.Last : null;
        }
    }

    /// <summary>The projects kept in the cache (for tests).</summary>
    public IReadOnlyList<string> Keys()
    {
        lock (_gate)
        {
            return [.. _projects.Keys];
        }
    }

    /// <summary>The calls that wait for the running build of the project <paramref name="key"/> (for tests).</summary>
    public int Waiting(string key)
    {
        var p = For(key);
        lock (p.RunGate)
        {
            return p.Waiters;
        }
    }

    /// <summary>Drops the projects that are not among <paramref name="keys"/>: a project removed from the list.</summary>
    public void Retain(IEnumerable<string> keys)
    {
        var keep = keys.ToHashSet(StringComparer.Ordinal);
        lock (_gate)
        {
            foreach (var key in _projects.Keys.Where(k => !keep.Contains(k)).ToList())
            {
                _projects.Remove(key);
            }
        }
    }

    /// <summary>
    /// Runs <paramref name="build"/> for the project <paramref name="key"/>, one at a time: a call that comes while a build
    /// runs waits and gets a copy of that build's result (or its exception). The caller may change the result it gets.
    /// </summary>
    public JsonObject Run(string key, Func<JsonObject> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        var p = For(key);
        TaskCompletionSource<JsonObject?>? mine = null;
        Task<JsonObject?>? running;
        lock (p.RunGate)
        {
            running = p.Running;
            if (running is not null)
            {
                p.Waiters++;
            }
            else
            {
                mine = new TaskCompletionSource<JsonObject?>(TaskCreationOptions.RunContinuationsAsynchronously);
                p.Running = mine.Task;
            }
        }

        if (mine is null)
        {
            var shared = running!.GetAwaiter().GetResult()!;
            lock (shared)
            {
                return (JsonObject)shared.DeepClone();
            }
        }

        JsonObject result;
        try
        {
            result = build();
        }
        catch (Exception e)
        {
            Finish(p, mine, null, e);
            throw;
        }

        Finish(p, mine, result, null);
        return result;
    }

    internal ProjectCache For(string key)
    {
        lock (_gate)
        {
            if (!_projects.TryGetValue(key, out var p))
            {
                _projects[key] = p = new ProjectCache();
            }

            return p;
        }
    }

    // the build is over: later calls start their own; the waiters get one copy to clone from (the builder's caller
    // changes its result)
    private static void Finish(ProjectCache p, TaskCompletionSource<JsonObject?> done, JsonObject? result, Exception? error)
    {
        int waiters;
        lock (p.RunGate)
        {
            waiters = p.Waiters;
            p.Waiters = 0;
            p.Running = null;
        }

        if (waiters == 0)
        {
            return; // nobody waits: a faulted source would be an unobserved exception
        }

        if (error is not null)
        {
            done.SetException(error);
        }
        else
        {
            done.SetResult((JsonObject)result!.DeepClone());
        }
    }

    /// <summary>
    /// The states whose row the cache keeps: <see cref="TaskStates.Terminal"/> and an answered question or discussion
    /// (not terminal: a follow-up opens it again).
    /// </summary>
    internal static bool Final(string? state) =>
        state is not null && (TaskStates.Terminal.Contains(state) || state == "answered");

    /// <summary>The write time and length of a file, a stat without a read; <c>-</c> for a missing file.</summary>
    internal static string FileKey(string path)
    {
        var info = new FileInfo(path);
        return info.Exists ? $"{info.LastWriteTimeUtc.Ticks}:{info.Length}" : "-";
    }

    /// <summary>The cache of one project. Used only under <see cref="Gate"/>.</summary>
    internal sealed class ProjectCache
    {
        private readonly Dictionary<string, (string Key, JsonObject Task)> _tasks = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _taskKeys = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (string Key, JsonNode? Review)> _reviews = new(StringComparer.Ordinal);
        private readonly Dictionary<string, KeptRow> _rows = new(StringComparer.Ordinal);
        private (string Key, List<JsonNode?> Lines)? _events;
        private (string Key, List<JsonNode?> Lines)? _commands;
        private (string Key, JsonObject State)? _coordinator;

        public object Gate { get; } = new();

        public object RunGate { get; } = new();

        public Task<JsonObject?>? Running { get; set; }

        public int Waiters { get; set; }

        public StateBuildInfo? Last { get; set; }

        /// <summary>
        /// <see cref="Store.Tasks"/> from the cache: a <c>task.json</c> is parsed only when its file key changed. A file
        /// that does not parse (written right now) is not kept and its task is left out, as <see cref="Store.Tasks"/>
        /// does; the next build tries again. The objects are shared between builds: nobody may change them.
        /// </summary>
        public List<JsonObject> Tasks(Store store, StateBuildInfo info)
        {
            _taskKeys.Clear();
            if (!Directory.Exists(store.Runs))
            {
                _tasks.Clear();
                return [];
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var output = new List<JsonObject>();
            foreach (var dir in Directory.GetDirectories(store.Runs).Order(StringComparer.Ordinal))
            {
                var path = Path.Combine(dir, "task.json");
                var key = FileKey(path); // before the read: a write after it changes the key of the next build
                if (key == "-")
                {
                    continue;
                }

                if (!_tasks.TryGetValue(dir, out var hit) || hit.Key != key)
                {
                    info.TaskParses++;
                    if (AiflowJson.Read(path) is not JsonObject t || !JsonRead.Truthy(t["id"]))
                    {
                        _tasks.Remove(dir);
                        continue;
                    }

                    _tasks[dir] = hit = (key, t);
                }

                seen.Add(dir);
                output.Add(hit.Task);
                _taskKeys[JsonRead.Str(hit.Task["id"])] = key;
            }

            foreach (var gone in _tasks.Keys.Where(d => !seen.Contains(d)).ToList())
            {
                _tasks.Remove(gone);
            }

            return output
                .OrderBy(t => JsonRead.Truthy(t["created_at"]) ? JsonRead.Str(t["created_at"]) : string.Empty, StringComparer.Ordinal)
                .ThenBy(t => JsonRead.Str(t["id"]), StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>The file key of the task <paramref name="id"/> as <see cref="Tasks"/> read it.</summary>
        public string TaskKey(string id) => _taskKeys.GetValueOrDefault(id) ?? "-";

        /// <summary><see cref="Store.Review"/> from the cache: parsed only when its file key changed.</summary>
        public JsonNode? Review(Store store, string id, StateBuildInfo info)
        {
            var path = Path.Combine(store.Runs, id, "review.json");
            var key = FileKey(path);
            if (_reviews.TryGetValue(id, out var hit) && hit.Key == key)
            {
                return hit.Review;
            }

            if (key == "-")
            {
                _reviews[id] = (key, null);
                return null;
            }

            info.ReviewParses++;
            var review = AiflowJson.Read(path);
            if (review is null)
            {
                _reviews.Remove(id); // being written: read again next time
            }
            else
            {
                _reviews[id] = (key, review);
            }

            return review;
        }

        /// <summary><see cref="Store.Events"/>, read again only when <c>events.jsonl</c> changed; a new list each call.</summary>
        public List<JsonNode?> Events(Store store, int limit)
        {
            var key = FileKey(Path.Combine(store.Runs, "events.jsonl")) + "#" + limit;
            if (_events is not { } hit || hit.Key != key)
            {
                _events = hit = (key, store.Events(limit));
            }

            return [.. hit.Lines];
        }

        /// <summary><see cref="Store.PendingCommands"/>, read again only when <c>commands.jsonl</c> changed.</summary>
        public List<JsonNode?> PendingCommands(Store store)
        {
            var key = FileKey(Path.Combine(store.Runs, "commands.jsonl"));
            if (_commands is not { } hit || hit.Key != key)
            {
                _commands = hit = (key, store.PendingCommands());
            }

            return hit.Lines;
        }

        /// <summary>
        /// <see cref="Usage.CoordinatorState"/>, computed again only when <c>coordinator.json</c> or the prices changed; a
        /// copy each call (the caller changes it).
        /// </summary>
        public JsonObject Coordinator(Store store, IReadOnlyDictionary<string, Price> prices, string pricesKey)
        {
            var key = FileKey(Path.Combine(store.Runs, "coordinator.json")) + "#" + pricesKey;
            if (_coordinator is not { } hit || hit.Key != key)
            {
                _coordinator = hit = (key, Usage.CoordinatorState(store, prices));
            }

            return (JsonObject)hit.State.DeepClone();
        }

        /// <summary>The kept row of <paramref name="id"/> when its inputs and meter generations are the same and it is not too old.</summary>
        public JsonObject? Row(string id, string inputs, string meter, DateTimeOffset now) =>
            _rows.TryGetValue(id, out var hit) && hit.Inputs == inputs && hit.Meter == meter && now < hit.Expires ? hit.Value : null;

        /// <summary>
        /// Keeps a built row. It expires after <see cref="MaxAge"/> at the latest, between half of it and all of it by the
        /// task id: the rows built by one request do not all expire on one later request.
        /// </summary>
        public void Keep(string id, string inputs, string meter, JsonObject row, DateTimeOffset now)
        {
            var spread = 0.5 + (0.5 * (Spread(id) % 1000) / 1000.0);
            _rows[id] = new KeptRow(inputs, meter, row, now + (MaxAge * spread));
        }

        /// <summary>Drops the kept row of a task that is open now.</summary>
        public void Drop(string id) => _rows.Remove(id);

        /// <summary>Drops the rows and reviews of the tasks that are gone.</summary>
        public void Prune(IEnumerable<JsonObject> tasks)
        {
            var ids = tasks.Select(t => JsonRead.Str(t["id"])).ToHashSet(StringComparer.Ordinal);
            foreach (var gone in _rows.Keys.Where(k => !ids.Contains(k)).ToList())
            {
                _rows.Remove(gone);
            }

            foreach (var gone in _reviews.Keys.Where(k => !ids.Contains(k)).ToList())
            {
                _reviews.Remove(gone);
            }
        }

        // FNV-1a of the id: the same number in every process, unlike string.GetHashCode
        private static uint Spread(string id)
        {
            var h = 2166136261;
            foreach (var c in id)
            {
                h = (h ^ c) * 16777619;
            }

            return h;
        }

        private sealed record KeptRow(string Inputs, string Meter, JsonObject Value, DateTimeOffset Expires);
    }
}
