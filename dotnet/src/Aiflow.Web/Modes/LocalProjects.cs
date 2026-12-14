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
/// </summary>
public sealed class LocalProjects(Func<IEnumerable<string>> roots, TimeProvider time, IPanelLinks? links = null,
    ISessionCache? sessions = null) : IProjectSource
{
    /// <summary>The stores of the projects by key, in the order of <c>roots</c>.</summary>
    public IReadOnlyList<KeyValuePair<string, Store>> Stores()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var stores = new List<KeyValuePair<string, Store>>();
        foreach (var root in roots())
        {
            var key = PanelLinks.ProjectKey(root);
            if (seen.Add(key))
            {
                stores.Add(new(key, new Store(root, time)));
            }
        }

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
        var root = PyPath.Pure(store.Root);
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
            var state = ViewState.BuildState(store, known, repoUrl, clock: time, links: links);
            state["sessions_loading"] = !loaded;
            foreach (var (k, v) in baseKeys)
            {
                state[k] = v?.DeepClone();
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

    private static JsonObject ErrorEntry(JsonObject baseKeys, string error)
    {
        baseKeys["error"] = error;
        baseKeys["tasks"] = new JsonArray();
        baseKeys["events"] = new JsonArray();
        return baseKeys;
    }
}
