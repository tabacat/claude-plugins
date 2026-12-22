using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>
/// The dependencies of a task on tasks of this project and of its neighbours (<c>neighbours</c>, <c>split_dep</c>,
/// <c>dep_task</c>, <c>waiting_deps</c> of <c>aiflow_prompts.py</c>): the queue and the panel both read them.
/// </summary>
public static class Deps
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>
    /// <c>neighbours</c>: the other projects of the aiflow service on this machine (<c>projects.json</c> of the aiflow
    /// home): folder name → repository root. The first project of a name wins; a folder that is gone, this project
    /// and a folder without <c>.aiflow/config.json</c> are skipped.
    /// </summary>
    public static Dictionary<string, string> Neighbours(string root)
    {
        var data = JsonRead.Or(AiflowJson.Read(Path.Combine(AiflowPaths.Home(), "projects.json")), null) as JsonObject;
        var me = RealPath.Resolve(root);
        var output = new Dictionary<string, string>();
        foreach (var e in Items(data?["projects"]))
        {
            var r = PathOf(JsonRead.Str(JsonRead.Or((e as JsonObject)?["root"], string.Empty)));
            try
            {
                if (!Directory.Exists(r) || string.Equals(RealPath.Resolve(r), me, PathComparison))
                {
                    continue;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                or NotSupportedException)
            {
                continue;
            }

            if (File.Exists(Path.Combine(Store.StateDir(r), "config.json")))
            {
                output.TryAdd(Name(r), r);
            }
        }

        return output;
    }

    /// <summary><c>split_dep</c>: a dependency <c>"id"</c> is a task of this project, <c>"project/id"</c> of a neighbour.</summary>
    public static (string? Project, string Id) SplitDep(string d)
    {
        var at = d.LastIndexOf('/');
        return at == -1 ? (null, d) : (at == 0 ? null : d[..at], d[(at + 1)..]);
    }

    /// <summary>
    /// <c>dep_task</c>: the store and the task of a dependency. A task of this project is looked up in
    /// <paramref name="byId"/> when it is given; a neighbour that is not in the service has no store.
    /// </summary>
    public static (Store? Store, JsonObject? Task) DepTask(Store store, string d, IReadOnlyDictionary<string, JsonObject>? byId = null)
    {
        var (project, tid) = SplitDep(d);
        if (project is null)
        {
            return (store, byId is not null ? byId.GetValueOrDefault(tid) : store.Task(tid));
        }

        var other = Neighbours(store.Root).TryGetValue(project, out var root) ? new Store(root) : null;
        return (other, other?.Task(tid));
    }

    /// <summary>
    /// The task waits for its dependencies only until they reach review (the planning gate): its planner or talk
    /// starts then and reads their PRs. A goal, a task without a plan, an interactive session, a task whose planner
    /// stopped for an unmerged dependency (<c>deps_wait_merge</c>) and an approved task start work, so they wait
    /// for the merge (and the publish of a neighbour's task).
    /// </summary>
    public static bool PlansEarly(JsonObject t)
    {
        var kind = JsonRead.AsString(t["kind"]);
        if (JsonRead.Truthy(t["deps_wait_merge"]) || JsonRead.AsString(t["state"]) == "approved")
        {
            return false;
        }

        return (kind is not null && TaskStates.TalkKinds.Contains(kind))
            || (kind is not ("goal" or "session") && !TaskStates.IsDirect(t));
    }

    /// <summary>
    /// The planning gate: every dependency is in review or finished (<see cref="TaskStates.ReviewedOrFinished"/>),
    /// in this project and in the neighbours; publish workflows are not checked.
    /// </summary>
    public static bool ReachedReview(Store store, JsonObject t, IReadOnlyDictionary<string, JsonObject>? byId = null) =>
        Items(t["depends_on"]).Select(JsonRead.Str).All(d => InReviewOrFinished(DepTask(store, d, byId).Task));

    /// <summary>The dependency task is in review or finished.</summary>
    public static bool InReviewOrFinished(JsonObject? other) =>
        JsonRead.AsString(other?["state"]) is { } s && TaskStates.ReviewedOrFinished.Contains(s);

    /// <summary>
    /// <c>waiting_deps</c>: the dependencies the task still waits for, for the panel; by the same gate as the queue
    /// (<see cref="PlansEarly"/>).
    /// </summary>
    public static List<string> WaitingDeps(Store store, JsonObject t, IReadOnlyDictionary<string, JsonObject> byId)
    {
        var output = new List<string>();
        var early = PlansEarly(t);
        foreach (var d in Items(t["depends_on"]).Select(JsonRead.Str))
        {
            var (_, other) = DepTask(store, d, byId);
            var st = other?["state"];
            var passed = early ? TaskStates.ReviewedOrFinished : TaskStates.Finished;
            if (!(JsonRead.AsString(st) is { } s && passed.Contains(s)))
            {
                var gone = st is null || JsonRead.AsString(st) == "cancelled";
                output.Add(d + (gone ? Lang.L(" (снята)", " (cancelled)") : string.Empty));
            }
            else if (!early && SplitDep(d).Project is not null && !Items(t["deps_published"]).Any(x => JsonRead.AsString(x) == d))
            {
                var note = ((JsonRead.Or(t["deps_checked"], null) as JsonObject)?[d] as JsonObject)?["note"];
                if (JsonRead.Truthy(note))
                {
                    output.Add($"{d} ({JsonRead.Str(note)})");
                }
            }
        }

        return output;
    }

    // the items of a list setting; a value that is not a list is no items
    private static IEnumerable<JsonNode?> Items(JsonNode? node) => JsonRead.Or(node, null) as JsonArray ?? [];

    // Path(s): an empty string is "."
    private static string PathOf(string s) => s.Length == 0 ? "." : RealPath.Pure(s);

    // Path(s).name: the last part; "." and a root have none
    private static string Name(string path)
    {
        var pure = RealPath.Pure(path);
        return pure == "." ? string.Empty : Path.GetFileName(pure);
    }
}
