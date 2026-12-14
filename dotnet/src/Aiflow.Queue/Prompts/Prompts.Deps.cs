using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Prompts;

public static partial class Prompts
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
        var data = Py.Or(PyJson.Read(Path.Combine(AiflowPaths.Home(), "projects.json")), null) as JsonObject;
        var me = PyPath.Resolve(root);
        var output = new Dictionary<string, string>();
        foreach (var e in Items(data?["projects"]))
        {
            var r = PathOf(Py.Str(Py.Or((e as JsonObject)?["root"], string.Empty)));
            try
            {
                if (!Directory.Exists(r) || string.Equals(PyPath.Resolve(r), me, PathComparison))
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
    /// <c>task_ref</c>: the task of a command: <c>"id"</c> of this project, <c>"project/id"</c> of a neighbour (or of
    /// this one by its name). Throws <see cref="AiflowError"/> for a project that is not in the service.
    /// </summary>
    public static (Store Store, string Id) TaskRef(Store store, string reference)
    {
        var (project, tid) = SplitDep(reference);
        if (project is null || project == Name(store.Root))
        {
            return (store, tid);
        }

        if (!Neighbours(store.Root).TryGetValue(project, out var root))
        {
            throw NoProject(store, project);
        }

        return (new Store(root), tid);
    }

    /// <summary><c>dep_from</c>: a dependency named in project <paramref name="here"/>, as project <paramref name="there"/> writes it.</summary>
    public static string DepFrom(Store here, Store there, string dep)
    {
        var (project, did) = SplitDep(dep);
        if (SameRoot(here.Root, there.Root))
        {
            return dep;
        }

        project ??= Name(here.Root);
        return project == Name(there.Root) ? did : $"{project}/{did}";
    }

    /// <summary><c>waiting_deps</c>: the dependencies the task still waits for, for the panel.</summary>
    public static List<string> WaitingDeps(Store store, JsonObject t, IReadOnlyDictionary<string, JsonObject> byId)
    {
        var output = new List<string>();
        foreach (var d in Items(t["depends_on"]).Select(Py.Str))
        {
            var (_, other) = DepTask(store, d, byId);
            var st = other?["state"];
            if (!IsIn(st, TaskStates.Finished))
            {
                var gone = st is null || Py.AsString(st) == "cancelled";
                output.Add(d + (gone ? Lang.L(" (снята)", " (cancelled)") : string.Empty));
            }
            else if (SplitDep(d).Project is not null && !Items(t["deps_published"]).Any(x => Py.AsString(x) == d))
            {
                var note = ((Py.Or(t["deps_checked"], null) as JsonObject)?[d] as JsonObject)?["note"];
                if (Py.Truthy(note))
                {
                    output.Add($"{d} ({Py.Str(note)})");
                }
            }
        }

        return output;
    }

    /// <summary><c>deps_note</c>: what the tasks this one waited for did, for the launch prompt.</summary>
    public static string DepsNote(Store store, JsonObject t)
    {
        var lines = new List<string>();
        foreach (var d in Items(t["depends_on"]).Select(Py.Str))
        {
            var (otherStore, other) = DepTask(store, d);
            if (other is null || other.Count == 0 || !IsIn(other["state"], TaskStates.Finished))
            {
                continue;
            }

            var rep = Py.Or(otherStore!.Report(Py.Str(other["id"])), null) as JsonObject ?? [];
            var line = $"- {d}: {StrOr(other["title"])}";
            if (Py.Truthy(other["pr"]))
            {
                line += $" (merged PR #{Py.Str(other["pr"])}"
                    + (SplitDep(d).Project is not null ? $", repository {otherStore.Root}" : string.Empty) + ")";
            }

            if (Py.Truthy(rep["summary"]))
            {
                line += $". Result: {Py.Str(rep["summary"])}";
            }

            lines.Add(line);
        }

        if (lines.Count == 0)
        {
            return string.Empty;
        }

        return "\nThis task was queued after other tasks, and they are finished. Their result is already in the base "
            + "branch (for another repository: merged and published there):\n" + string.Join("\n", lines) + "\n";
    }

    /// <summary><c>neighbours_note</c>: the other projects of the service, for the planner: where a task goes that is not about this repository.</summary>
    public static string NeighboursNote(Store store, string tid)
    {
        var others = Neighbours(store.Root);
        if (others.Count == 0)
        {
            return string.Empty;
        }

        var items = new List<string>();
        foreach (var name in Py.Sorted(others.Keys))
        {
            var about = StrOr(new Store(others[name]).Config()["description"]).Trim();
            items.Add(about.Length > 0 ? $"{name} ({HeadCodePoints(about, 160)})" : name);
        }

        return "\nOther repositories in this aiflow queue: " + string.Join("; ", items) + ". You cannot change them from this "
            + "session. If the task needs a change there, queue a task for that repository: "
            + $"aiflow enqueue --project <name> --then {tid} (JSON on stdin: id, title, text; write in the text what to "
            + "change, why, and the contract that this task expects). A task there that is already queued: see it with "
            + "aiflow status --project <name>, and add to it with aiflow amend <name>/<id> --file <file>. This task then waits for it: write the plan for the "
            + "part in this repository (route complex, do not do it yourself); the worker starts when that task is merged "
            + "and its publish workflows are complete. The other direction: a task there must start after THIS task is "
            + "merged and published (it uses what this task adds). Then queue it without --then and with "
            + $"\"depends_on\": [\"{Name(store.Root)}/{tid}\"] in its JSON (queued without it: "
            + $"aiflow after <name>/<id> {tid}): it waits in its queue, and that repository's "
            + "planner starts when this task is merged.\n";
    }

    /// <summary>
    /// <c>set_after</c>: makes task <paramref name="tid"/> wait for <paramref name="dep"/> (<c>"id"</c> or
    /// <c>"project/id"</c>), or removes that dependency. Under the queue lock <c>tick.lock</c>, as a queue pass.
    /// </summary>
    public static JsonObject SetAfter(Store store, string tid, string dep, bool remove = false, TimeProvider? clock = null)
    {
        var lockFile = new FileLock(Path.Combine(store.Runs, "tick.lock"), staleMinutes: 15, clock);
        if (!lockFile.Acquire(waitSeconds: 120))
        {
            throw new AiflowError(Lang.L("очередь занята дольше 2 минут, повторите позже",
                "the queue is busy for more than 2 minutes, try again later"));
        }

        try
        {
            var t = store.Task(tid);
            if (t is null || t.Count == 0)
            {
                throw new AiflowError(Lang.L($"нет задачи {tid}", $"no task {tid}"));
            }

            var deps = Items(t["depends_on"]).Select(x => x?.DeepClone()).ToList();
            string note;
            if (remove)
            {
                var at = deps.FindIndex(x => Py.AsString(x) == dep);
                if (at == -1)
                {
                    throw new AiflowError(Lang.L($"{tid} не зависит от {dep}", $"{tid} does not depend on {dep}"));
                }

                deps.RemoveAt(at);
                note = Lang.L($"{tid}: больше не ждёт {dep}", $"{tid}: no longer waits for {dep}");
            }
            else
            {
                CheckNewDep(store, t, tid, dep, deps);
                deps.Add(dep);
                note = Lang.L($"{tid}: поставлена после {dep}", $"{tid}: waits for {dep}");
            }

            t["depends_on"] = new JsonArray([.. deps]);
            var names = deps.Select(Py.AsString).ToHashSet();
            t["deps_published"] = new JsonArray([.. Items(t["deps_published"]).Where(d => names.Contains(Py.AsString(d)))
                .Select(d => d?.DeepClone())]);
            t.Remove("deps_checked");
            store.SaveTask(t);
            store.Event("deps", tid, note);
            return t;
        }
        finally
        {
            lockFile.Release();
        }
    }

    /// <summary><c>split_note</c>: the task is a part of another one that the user split: where it comes from.</summary>
    public static string SplitNote(Store store, JsonObject t)
    {
        var first = Py.Truthy(t["split_of"]) ? store.Task(Py.Str(t["split_of"])) : null;
        if (first is null || first.Count == 0)
        {
            return string.Empty;
        }

        return $"This task is a part of task {Py.Str(first["id"])}: the user decided to split it into several PRs"
            + (Py.Truthy(first["pr"]) ? $" (its plan is PR #{Py.Str(first["pr"])})" : string.Empty) + ". The task text already carries "
            + "the decisions of that plan for this part: keep them, and do not plan the other parts again.\n";
    }

    private static void CheckNewDep(Store store, JsonObject t, string tid, string dep, List<JsonNode?> deps)
    {
        var state = Py.AsString(t["state"]);
        if (state is not null && TaskStates.Terminal.Contains(state))
        {
            throw new AiflowError(Lang.L($"{tid} уже завершена", $"{tid} is already finished"));
        }

        if (state is "in_progress" or "ready" or "in_review")
        {
            throw new AiflowError(Lang.L($"{tid}: исполнитель уже работает, поставить её после другой задачи поздно",
                $"{tid}: the worker is already working, it is too late to make it wait for another task"));
        }

        var (project, did) = SplitDep(dep);
        if (project is null && did == tid)
        {
            throw new AiflowError(Lang.L("задача не может ждать саму себя", "a task cannot wait for itself"));
        }

        var (otherStore, other) = DepTask(store, dep);
        if (project is not null && otherStore is null)
        {
            throw NoProject(store, project);
        }

        if (other is null || other.Count == 0)
        {
            throw new AiflowError(Lang.L($"нет задачи {dep}", $"no task {dep}"));
        }

        if (Py.AsString(other["state"]) == "cancelled")
        {
            throw new AiflowError(Lang.L($"{dep} снята — она не выполнится", $"{dep} is cancelled, it will not be done"));
        }

        if (deps.Any(x => Py.AsString(x) == dep))
        {
            throw new AiflowError(Lang.L($"{tid} уже ждёт {dep}", $"{tid} already waits for {dep}"));
        }

        var cycle = Lang.L($"{dep} сама ждёт {tid}: получится круг", $"{dep} itself waits for {tid}: that is a cycle");
        if (project is not null)
        {
            if (Items(other["depends_on"]).Any(x => Py.AsString(x) == $"{Name(store.Root)}/{tid}"))
            {
                throw new AiflowError(cycle);
            }

            return;
        }

        var seen = new HashSet<string>();
        var todo = new List<string> { did };
        while (todo.Count > 0)
        {
            var cur = todo[^1];
            todo.RemoveAt(todo.Count - 1);
            if (cur == tid)
            {
                throw new AiflowError(cycle);
            }

            if (!seen.Add(cur))
            {
                continue;
            }

            todo.AddRange(Items(store.Task(cur)?["depends_on"]).Select(Py.Str).Where(x => SplitDep(x).Project is null));
        }
    }

    private static AiflowError NoProject(Store store, string project) =>
        new(Lang.L($"нет проекта {project} в службе aiflow. Есть: ", $"no project {project} in the aiflow service. There are: ")
            + (string.Join(", ", Py.Sorted(Neighbours(store.Root).Keys)) is { Length: > 0 } names
                ? names
                : Lang.L("других проектов нет", "no other projects")));

    private static bool IsIn(JsonNode? state, IReadOnlySet<string> states) =>
        Py.AsString(state) is { } s && states.Contains(s);

    // Path(s): an empty string is "."
    private static string PathOf(string s) => s.Length == 0 ? "." : PyPath.Pure(s);

    // Path(s).name: the last part; "." and a root have none
    private static string Name(string path)
    {
        var pure = PyPath.Pure(path);
        return pure == "." ? string.Empty : Path.GetFileName(pure);
    }

    // Path == Path: the pure paths, without case on Windows
    private static bool SameRoot(string a, string b) => string.Equals(PyPath.Pure(a), PyPath.Pure(b), PathComparison);
}
