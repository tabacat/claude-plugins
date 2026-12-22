using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.View;

namespace Aiflow.Server.Modes;

/// <summary>
/// The projects of this machine for the local panel. <paramref name="roots"/> gives the project folders (the service's
/// list); a folder whose key (<see cref="PanelLinks.ProjectKey"/>) repeats an earlier one is dropped.
/// <paramref name="links"/>: the panel of the running service (default: read on this machine).
/// <paramref name="sessions"/>: the sessions and repository addresses of the projects (the service's cache); null:
/// none, and <c>sessions_loading</c> is false.
/// <paramref name="cache"/>: the state cache (the service gives one to its panel and its node); null: an own one.
/// <paramref name="log"/>: the service log; a state build slower than <see cref="SlowBuild"/> writes a line there.
/// </summary>
public sealed class LocalProjects(Func<IEnumerable<string>> roots, TimeProvider time, IPanelLinks? links = null,
    ISessionCache? sessions = null, StateCache? cache = null, Action<string>? log = null) : IProjectSource
{
    // the stores by root and state folder: kept between requests, a new one when the project moves runs/ to .aiflow/
    private readonly ConcurrentDictionary<string, Store> _stores = new(StringComparer.Ordinal);

    /// <summary>The state cache of these projects.</summary>
    public StateCache Cache { get; } = cache ?? new StateCache();

    /// <summary>A state build that takes at least so long writes a line to the log.</summary>
    public TimeSpan SlowBuild { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>The stores of the projects by key, in the order of <c>roots</c>.</summary>
    public IReadOnlyList<KeyValuePair<string, Store>> Stores()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);
        var stores = new List<KeyValuePair<string, Store>>();
        foreach (var root in roots())
        {
            var key = PanelLinks.ProjectKey(root);
            if (seen.Add(key))
            {
                var id = root + "\n" + Store.StateDir(root);
                used.Add(id);
                stores.Add(new(key, _stores.GetOrAdd(id, _ => new Store(root, time))));
            }
        }

        foreach (var gone in _stores.Keys.Where(k => !used.Contains(k)))
        {
            _stores.TryRemove(gone, out _);
        }

        Cache.Retain(seen);
        return stores;
    }

    /// <summary>The store of the project <paramref name="key"/>.</summary>
    public bool TryGetStore(string key, out Store store)
    {
        foreach (var (k, s) in Stores())
        {
            if (k == key)
            {
                store = s;
                return true;
            }
        }

        store = null!;
        return false;
    }

    public Task<IReadOnlyList<JsonObject>> ProjectsAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<JsonObject>>([.. Stores().Select(p => ProjectState(p.Key, p.Value))]);

    /// <summary>
    /// <c>build_project_state</c>: the state of one project with its <c>key</c>, <c>name</c> and <c>root</c>; a project
    /// that is not initialized or cannot be read is an entry with <c>error</c> and no tasks.
    /// </summary>
    public JsonObject ProjectState(string key, Store store)
    {
        var root = RealPath.Pure(store.Root);
        var baseKeys = new JsonObject { ["key"] = key, ["name"] = Path.GetFileName(root), ["root"] = root };
        if (!store.Initialized)
        {
            return ErrorEntry(baseKeys, Lang.L(
                "проект не инициализирован или удалён (нет .aiflow/config.json)",
                "project is not initialized or was removed (no .aiflow/config.json)"));
        }

        try
        {
            var (known, repoUrl, loaded) = sessions?.Get(key, store) ?? (null, string.Empty, true);
            var state = Cache.Run(key, () => Build(key, store, known, repoUrl));
            state["sessions_loading"] = !loaded;
            foreach (var (k, v) in baseKeys)
            {
                state[k] = v?.DeepClone();
            }

            // outside the cache: a folder outside the repository changes without an event of the project
            if (AttachedFolders.StateEntries(store.Config(), time) is { } folders)
            {
                state["folders"] = folders;
            }
            else
            {
                state.Remove("folders");
            }

            return state;
        }
#pragma warning disable CA1031 // one broken project must not take the whole panel down, as in Python
        catch (Exception e)
#pragma warning restore CA1031
        {
            return ErrorEntry(baseKeys, Lang.L($"не удалось прочитать состояние: {e.Message}", $"could not read the state: {e.Message}"));
        }
    }

    private JsonObject Build(string key, Store store, JsonObject? known, string repoUrl)
    {
        var watch = Stopwatch.StartNew();
        var state = ViewState.BuildState(store, known, repoUrl, clock: time, links: links, cache: Cache);
        var took = watch.Elapsed;
        if (log is not null && took >= SlowBuild)
        {
            var rows = Cache.LastBuild(key)?.RowsBuilt ?? 0;
            log(string.Create(CultureInfo.InvariantCulture, $"state {key}: {(long)took.TotalMilliseconds} ms, {rows} rows rebuilt"));
        }

        return state;
    }

    private static JsonObject ErrorEntry(JsonObject baseKeys, string error)
    {
        baseKeys["error"] = error;
        baseKeys["tasks"] = new JsonArray();
        baseKeys["events"] = new JsonArray();
        return baseKeys;
    }
}
