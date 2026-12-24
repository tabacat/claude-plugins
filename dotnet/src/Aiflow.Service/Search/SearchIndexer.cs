using Aiflow.Core;
using Aiflow.Tools.Sessions;

namespace Aiflow.Service.Search;

/// <summary>How the indexer reads a session (tests give their own).</summary>
public interface IChatLogs
{
    /// <summary>The key of the log and when it was written; null without a log.</summary>
    (string Key, DateTimeOffset Written)? State(string sessionId);

    /// <summary>The messages of the session.</summary>
    IReadOnlyList<ChatMessage> Messages(string sessionId, bool coordinator, CancellationToken stop);
}

/// <summary>The logs of this machine (<see cref="ChatLog"/>).</summary>
public sealed class ChatLogs : IChatLogs
{
    public (string Key, DateTimeOffset Written)? State(string sessionId) => ChatLog.State(sessionId);

    public IReadOnlyList<ChatMessage> Messages(string sessionId, bool coordinator, CancellationToken stop) =>
        ChatLog.Messages(sessionId, coordinator, stop);
}

/// <summary>
/// Keeps the search index of the service (<see cref="SearchStore"/>) up to date on a thread of its own with a low
/// priority: the queue passes and the panel never wait for it. A pass takes the texts of all tasks first, then the changed
/// sessions, the newest tasks first. Nothing is deleted because a session or a folder went away, only because its project
/// left the registry of the service.
/// </summary>
public sealed class SearchIndexer : IDisposable
{
    /// <summary>The pause between two passes.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(10);

    /// <summary>A changed session is indexed when nothing was added to it for this long…</summary>
    public static readonly TimeSpan Quiet = TimeSpan.FromSeconds(10);

    /// <summary>…and at the latest after this long while it works.</summary>
    public static readonly TimeSpan Latest = TimeSpan.FromMinutes(5);

    // a long pass ends after this and the next one starts at once: new tasks do not wait for the first fill
    private static readonly TimeSpan Stretch = TimeSpan.FromSeconds(30);

    private readonly Func<SearchStore?> _open;
    private readonly Func<IReadOnlyList<string>?> _roots;
    private readonly Action<string> _log;
    private readonly TimeProvider _clock;
    private readonly IChatLogs _logs;
    private readonly CancellationTokenSource _stop = new();

    // what this process knows of the projects
    private readonly Dictionary<string, Project> _projects = new(StringComparer.Ordinal);
    private Thread? _thread;
    private string _lastError = string.Empty;
    private DateTimeOffset _touched;

    /// <param name="open">Opens the index; called on the thread of the indexer.</param>
    /// <param name="roots">The roots in the registry; null: it cannot be read, and nothing is deleted.</param>
    /// <param name="log">The log of the service.</param>
    /// <param name="clock">The clock; it must fit the write times of the files.</param>
    /// <param name="logs">The reader of the sessions; null: <see cref="ChatLogs"/>.</param>
    public SearchIndexer(Func<SearchStore?> open, Func<IReadOnlyList<string>?> roots, Action<string> log, TimeProvider? clock = null,
        IChatLogs? logs = null)
    {
        _open = open;
        _roots = roots;
        _log = log;
        _clock = clock ?? TimeProvider.System;
        _logs = logs ?? new ChatLogs();
    }

    /// <summary>Starts the thread.</summary>
    public void Start()
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = "aiflow-search", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    /// <summary>Stops the thread; a session it reads is left where it is and indexed after the next start.</summary>
    public void Dispose()
    {
        _stop.Cancel();
        if (_thread is null || _thread.Join(TimeSpan.FromSeconds(10)))
        {
            _stop.Dispose();
        }
    }

    /// <summary>One pass (the loop of the thread, also for tests). → false: it was long and something is left.</summary>
    public bool Pass(SearchStore store)
    {
        if (_roots() is not { } roots)
        {
            return true;
        }

        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var root in roots)
        {
            keys.TryAdd(PanelLinks.ProjectKey(root), root);
        }

        var changed = store.Keep(keys.Keys.ToHashSet(StringComparer.Ordinal)).Count > 0;
        foreach (var gone in _projects.Keys.Where(k => !keys.ContainsKey(k)).ToList())
        {
            _projects.Remove(gone);
        }

        // a project whose folder is away for now keeps its rows
        foreach (var (key, root) in keys.Where(p => Directory.Exists(Store.StateDir(p.Value))))
        {
            if (!_projects.TryGetValue(key, out var project))
            {
                _projects[key] = project = new Project(key, root, store.Indexed(key));
            }

            changed |= Heads(store, project);
        }

        var until = _clock.GetUtcNow() + Stretch;
        var due = _projects.Values.SelectMany(Due).OrderByDescending(d => d.Newest, StringComparer.Ordinal).ToList();
        Progress(store);
        foreach (var (project, unit, key, _) in due)
        {
            _stop.Token.ThrowIfCancellationRequested();
            if (_clock.GetUtcNow() >= until)
            {
                Progress(store);
                store.Touch(_clock.GetUtcNow());
                return false;
            }

            changed |= Index(store, project, unit, key);
        }

        Progress(store);
        // every pass brings the index up to date; the file is written for it once a minute
        if (changed || _clock.GetUtcNow() - _touched >= TimeSpan.FromMinutes(1))
        {
            _touched = _clock.GetUtcNow();
            store.Touch(_touched);
        }

        return true;
    }

    // the tasks whose files changed since the last pass
    private bool Heads(SearchStore store, Project project)
    {
        var changed = false;
        foreach (var dir in Directory.EnumerateDirectories(project.Store.Runs))
        {
            _stop.Token.ThrowIfCancellationRequested();
            var stamp = $"{Written(Path.Combine(dir, "task.json"))}|{Written(Path.Combine(dir, "report.json"))}";
            var folder = Path.GetFileName(dir);
            if (stamp == "|" || (project.Tasks.TryGetValue(folder, out var known) && known.Stamp == stamp)
                || project.Store.Task(folder) is not { } t || !JsonRead.Truthy(t["id"]))
            {
                continue;
            }

            var (source, rows, key) = SearchSources.Head(project.Name, t, project.Store.Report(folder));
            project.Tasks[folder] = new Task(stamp, JsonRead.AsString(t["created_at"]) ?? string.Empty, SearchSources.OfTask(t));
            if (!project.Indexed.TryGetValue(source.Id, out var had) || had.Key != key)
            {
                Save(store, project, source, key, rows);
                changed = true;
            }
        }

        return changed;
    }

    // the sessions to index now
    private List<(Project Project, SearchUnit Unit, string Key, string Newest)> Due(Project project)
    {
        var output = new List<(Project, SearchUnit, string, string)>();
        var (done, left) = (0, 0);
        var units = project.Tasks.Values.SelectMany(t => t.Units.Select(u => (Unit: u, Newest: t.CreatedAt)))
            .Concat(SearchSources.Coordinators(project.Store).Select(u => (Unit: u, Newest: u.Source.StartedAt ?? string.Empty)));
        var now = _clock.GetUtcNow();
        foreach (var (unit, newest) in units)
        {
            var indexed = project.Indexed.TryGetValue(unit.Source.Id, out var had);
            done += indexed ? 1 : 0;
            if (_logs.State(unit.Source.Id) is not { } state)
            {
                continue;
            }

            var key = unit.Before is { } before ? $"{state.Key}<{SearchStore.Stamp(before)}" : state.Key;
            if ((indexed && had.Key == key) || project.Failed.GetValueOrDefault(unit.Source.Id) == key)
            {
                continue; // an unreadable session waits for its next change
            }

            left += indexed ? 0 : 1;
            if (!project.Seen.TryGetValue(unit.Source.Id, out var seen))
            {
                project.Seen[unit.Source.Id] = seen = now;
            }

            if (now - state.Written >= Quiet || now - seen >= Latest)
            {
                output.Add((project, unit, key, newest));
            }
        }

        (project.Done, project.Left) = (done, left);
        return output;
    }

    private bool Index(SearchStore store, Project project, SearchUnit unit, string key)
    {
        var id = unit.Source.Id;
        IReadOnlyList<ChatMessage> messages;
        try
        {
            messages = _logs.Messages(id, unit.Coordinator, _stop.Token);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
#pragma warning disable CA1031 // one bad log must not stop the others
        catch (Exception e)
#pragma warning restore CA1031
        {
            _log($"{SearchStore.FileName}: session {id} is not indexed: {e.Message}");
            project.Failed[id] = key;
            project.Left -= project.Indexed.ContainsKey(id) ? 0 : 1;
            return false;
        }

        // the queue removed the session between the two reads: what is stored stays
        if (messages.Count == 0 && _logs.State(id) is null)
        {
            return false;
        }

        if (!project.Indexed.ContainsKey(id))
        {
            project.Done++;
            project.Left--;
        }

        Save(store, project, unit.Source, key, SearchSources.Rows(unit, messages));
        project.Failed.Remove(id);
        project.Seen.Remove(id);
        return true;
    }

    private void Save(SearchStore store, Project project, SearchSource source, string key, IEnumerable<SearchRow> rows)
    {
        var now = _clock.GetUtcNow();
        store.Save(project.Key, source, key, rows, now);
        project.Indexed[source.Id] = (key, now);
    }

    private void Progress(SearchStore store)
    {
        foreach (var p in _projects.Values)
        {
            var row = new SearchProject(p.Key, p.Store.Root, p.Name, p.Done, p.Left);
            if (row != p.Stored)
            {
                store.SetProject(row);
                p.Stored = row;
            }
        }
    }

    private void Loop()
    {
        SearchStore? store = null;
        try
        {
            store = _open();
            while (store is not null && !_stop.IsCancellationRequested)
            {
                var ended = true;
                try
                {
                    ended = Pass(store);
                    _lastError = string.Empty;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
#pragma warning disable CA1031 // the service works on without the search
                catch (Exception e)
#pragma warning restore CA1031
                {
                    if (e.Message != _lastError)
                    {
                        _lastError = e.Message;
                        _log($"{SearchStore.FileName}: {e.Message}");
                    }

                    _projects.Clear(); // read again what the index has
                }

                if (ended)
                {
                    _stop.Token.WaitHandle.WaitOne(Every);
                }
            }
        }
#pragma warning disable CA1031 // for example the native library of SQLite is missing
        catch (Exception e)
#pragma warning restore CA1031
        {
            _log($"{SearchStore.FileName}: {e.Message}, the chats are not indexed");
        }
        finally
        {
            store?.Dispose();
        }
    }

    private static string Written(string path) =>
        new FileInfo(path) is { Exists: true } f ? $"{f.LastWriteTimeUtc.Ticks}:{f.Length}" : string.Empty;

    private sealed record Task(string Stamp, string CreatedAt, List<SearchUnit> Units);

    private sealed class Project(string key, string root, Dictionary<string, (string Key, DateTimeOffset At)> indexed)
    {
        public string Key { get; } = key;

        public Store Store { get; } = new(root);

        public string Name { get; } = Path.GetFileName(root.TrimEnd('/', '\\'));

        public Dictionary<string, (string Key, DateTimeOffset At)> Indexed { get; } = indexed;

        // by folder
        public Dictionary<string, Task> Tasks { get; } = new(StringComparer.Ordinal);

        // the key a session could not be read with
        public Dictionary<string, string> Failed { get; } = new(StringComparer.Ordinal);

        // when the change that is not indexed yet was seen first
        public Dictionary<string, DateTimeOffset> Seen { get; } = new(StringComparer.Ordinal);

        public int Done { get; set; }

        public int Left { get; set; }

        public SearchProject? Stored { get; set; }
    }
}
