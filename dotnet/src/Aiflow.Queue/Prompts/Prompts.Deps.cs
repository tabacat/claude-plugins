using System.Text.Json.Nodes;
using Aiflow.Core;
using static Aiflow.Core.Deps;

namespace Aiflow.Queue.Prompts;

public static partial class Prompts
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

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

    /// <summary>
    /// <c>deps_note</c>: what the tasks this one waited for did, for the launch prompt: each by its real status
    /// (merged, merged but not published yet, in review). A dependency that is not merged (and published) yet keeps
    /// the planner from doing the task itself.
    /// </summary>
    public static string DepsNote(Store store, JsonObject t)
    {
        var lines = new List<string>();
        var early = false;
        foreach (var d in Items(t["depends_on"]).Select(JsonRead.Str))
        {
            var (otherStore, other) = DepTask(store, d);
            if (other is null || other.Count == 0 || !InReviewOrFinished(other))
            {
                continue;
            }

            var neighbour = SplitDep(d).Project is not null;
            var finished = IsIn(other["state"], TaskStates.Finished);
            var published = !neighbour || JsonRead.AsString(other["state"]) == "done" || !JsonRead.Truthy(other["pr"])
                || Items(t["deps_published"]).Any(x => JsonRead.AsString(x) == d)
                || (otherStore!.Config().ContainsKey("wait_workflows") && !JsonRead.Truthy(otherStore.Config()["wait_workflows"]));
            var rep = JsonRead.Or(otherStore!.Report(JsonRead.Str(other["id"])), null) as JsonObject ?? [];
            var pr = JsonRead.Str(other["pr"]);
            var where = neighbour ? $", repository {otherStore.Root}" : string.Empty;
            var line = $"- {d}: {StrOr(other["title"])}";
            if (finished && published)
            {
                line += JsonRead.Truthy(other["pr"]) ? $" (merged PR #{pr}{where})" : string.Empty;
            }
            else if (finished)
            {
                early = true;
                line += $" (merged PR #{pr}{where}; its publish workflows are still running)";
            }
            else
            {
                early = true;
                line += JsonRead.Truthy(other["pr"])
                    ? $" (not merged yet, PR #{pr} in review{where})"
                    : $" (not merged yet, in review{where})";
                if (!neighbour && JsonRead.Truthy(other["pr"]))
                {
                    line += $". Read its plan and diff: gh pr view {pr}, gh pr diff {pr}";
                }
            }

            if (JsonRead.Truthy(rep["summary"]))
            {
                line += $". Result: {JsonRead.Str(rep["summary"])}";
            }

            lines.Add(line);
        }

        if (lines.Count == 0)
        {
            return string.Empty;
        }

        if (!early)
        {
            return "\nThis task was queued after other tasks, and they are finished. Their result is already in the base "
                + "branch (for another repository: merged and published there):\n" + string.Join("\n", lines) + "\n";
        }

        return "\nThis task was queued after other tasks. Not all of them are merged (and published) yet: planning starts "
            + "when they go to review, the work starts after the merge (and publish). Their status:\n"
            + string.Join("\n", lines) + "\n"
            + "Do not do this task yourself (no self_execute, no ready_for_review from this session): write a plan or "
            + "delegate it. Build the plan on what the dependency adds in its PR; the worker starts after the merge (and "
            + "publish) and reads the merged code.\n";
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
        foreach (var name in TextTools.Sorted(others.Keys))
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
            + $"aiflow after <name>/<id> {tid}): it waits in its queue; that repository's planner starts when this "
            + "task goes to review, and its work starts after this task is merged and published.\n";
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
                var at = deps.FindIndex(x => JsonRead.AsString(x) == dep);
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
            var names = deps.Select(JsonRead.AsString).ToHashSet();
            t["deps_published"] = new JsonArray([.. Items(t["deps_published"]).Where(d => names.Contains(JsonRead.AsString(d)))
                .Select(d => d?.DeepClone())]);
            t.Remove("deps_checked");
            t.Remove("deps_wait_merge"); // the planner stopped for another set of dependencies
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
        var first = JsonRead.Truthy(t["split_of"]) ? store.Task(JsonRead.Str(t["split_of"])) : null;
        if (first is null || first.Count == 0)
        {
            return string.Empty;
        }

        return $"This task is a part of task {JsonRead.Str(first["id"])}: the user decided to split it into several PRs"
            + (JsonRead.Truthy(first["pr"]) ? $" (its plan is PR #{JsonRead.Str(first["pr"])})" : string.Empty) + ". The task text already carries "
            + "the decisions of that plan for this part: keep them, and do not plan the other parts again.\n";
    }

    private static void CheckNewDep(Store store, JsonObject t, string tid, string dep, List<JsonNode?> deps)
    {
        var state = JsonRead.AsString(t["state"]);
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

        if (JsonRead.AsString(other["state"]) == "cancelled")
        {
            throw new AiflowError(Lang.L($"{dep} снята — она не выполнится", $"{dep} is cancelled, it will not be done"));
        }

        if (deps.Any(x => JsonRead.AsString(x) == dep))
        {
            throw new AiflowError(Lang.L($"{tid} уже ждёт {dep}", $"{tid} already waits for {dep}"));
        }

        var cycle = Lang.L($"{dep} сама ждёт {tid}: получится круг", $"{dep} itself waits for {tid}: that is a cycle");
        if (project is not null)
        {
            if (Items(other["depends_on"]).Any(x => JsonRead.AsString(x) == $"{Name(store.Root)}/{tid}"))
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

            todo.AddRange(Items(store.Task(cur)?["depends_on"]).Select(JsonRead.Str).Where(x => SplitDep(x).Project is null));
        }
    }

    private static AiflowError NoProject(Store store, string project) =>
        new(Lang.L($"нет проекта {project} в службе aiflow. Есть: ", $"no project {project} in the aiflow service. There are: ")
            + (string.Join(", ", TextTools.Sorted(Neighbours(store.Root).Keys)) is { Length: > 0 } names
                ? names
                : Lang.L("других проектов нет", "no other projects")));

    private static bool IsIn(JsonNode? state, IReadOnlySet<string> states) =>
        JsonRead.AsString(state) is { } s && states.Contains(s);

    // Path(s).name: the last part; "." and a root have none
    private static string Name(string path)
    {
        var pure = RealPath.Pure(path);
        return pure == "." ? string.Empty : Path.GetFileName(pure);
    }

    // Path == Path: the pure paths, without case on Windows
    private static bool SameRoot(string a, string b) => string.Equals(RealPath.Pure(a), RealPath.Pure(b), PathComparison);
}
