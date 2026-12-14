using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;
using Aiflow.Tools;
using P = Aiflow.Queue.Prompts.Prompts;

namespace Aiflow.Queue.Dispatch;

/// <summary>
/// The dependencies of a task, the token usage, the search-guard list and the end of a batch
/// (<c>aiflow_dispatcher.py</c>).
/// </summary>
public partial class Dispatcher
{
    /// <summary>
    /// <c>dep_status</c>: is the dependency ready: (<c>ok</c> | <c>wait</c> | <c>gone</c> | <c>failed</c>, a note). A
    /// task of a neighbour project is ready when it is merged and the workflows on its merge commit (where the package
    /// is published) finished.
    /// </summary>
    internal (string Status, string Note) DepStatus(JsonObject t, string d, Dictionary<string, JsonObject>? byId = null)
    {
        var (otherStore, other) = Deps.DepTask(Store, d, byId ?? ById);
        var st = Py.AsString(other?["state"]);
        if (st is null or "cancelled")
        {
            return ("gone", "");
        }

        if (!TaskStates.Finished.Contains(st))
        {
            return ("wait", "");
        }

        var published = Py.Or(t["deps_published"], null) as JsonArray ?? [];
        if (string.IsNullOrEmpty(Deps.SplitDep(d).Project) || st == "done" || !Py.Truthy(other!["pr"])
            || published.Any(x => Py.AsString(x) == d))
        {
            return ("ok", "");
        }

        var otherCfg = otherStore!.Config();
        if (otherCfg.ContainsKey("wait_workflows") && !Py.Truthy(otherCfg["wait_workflows"]))
        {
            return ("ok", "");
        }

        if (Py.Or((Py.Or(t["deps_checked"], null) as JsonObject)?[d], null) is JsonObject last && last.Count > 0
            && AgeMinutes(last["at"]) < 1)
        {
            return (Py.AsString(Py.Or(last["status"], null)) ?? "wait", Py.AsString(Py.Or(last["note"], null)) ?? "");
        }

        var (status, note) = MergeWorkflows.Check(otherStore.Root, other, clock: _clock);
        if (status == "ok")
        {
            SetDefaultArray(t, "deps_published").Add(d);
            (Py.Or(t["deps_checked"], null) as JsonObject)?.Remove(d);
        }
        else
        {
            SetDefaultObject(t, "deps_checked")[d] = new JsonObject { ["at"] = Iso(), ["status"] = status, ["note"] = note };
        }

        Store.SaveTask(t);
        return (status, note);
    }

    private static List<string> DependsOn(JsonObject t) =>
        [.. (Py.Or(t["depends_on"], null) as JsonArray ?? []).Select(x => Py.Str(x))];

    /// <summary>
    /// <c>deps_broken</c>: a dependency that will not be done by itself (cancelled), or whose publication failed:
    /// to a human.
    /// </summary>
    internal bool DepsBroken(JsonObject t)
    {
        var found = DependsOn(t).Select(d => (D: d, S: DepStatus(t, d))).ToList();
        var gone = found.Where(x => x.S.Status == "gone").Select(x => x.D).ToList();
        var failed = found.Where(x => x.S.Status == "failed").Select(x => $"{x.D}: {x.S.Note}").ToList();
        if (gone.Count > 0)
        {
            var names = string.Join(", ", gone);
            ToHuman(t, Lang.L($"зависимость снята или не найдена: {names}", $"dependency cancelled or not found: {names}"),
                "deps");
        }
        else if (failed.Count > 0)
        {
            ToHuman(t, string.Join("; ", failed) + Lang.L(" — пакет мог не опубликоваться",
                " — the package may not have been published"), "deps");
        }

        return gone.Count > 0 || failed.Count > 0;
    }

    /// <summary><c>deps_ok</c>: every dependency is ready.</summary>
    internal bool DepsOk(JsonObject t, Dictionary<string, JsonObject> byId) =>
        DependsOn(t).All(d => DepStatus(t, d, byId).Status == "ok");

    /// <summary>
    /// <c>wait_for_deps</c>: a task without a PR that has an unfinished dependency goes back to the queue and waits for
    /// it; the planner starts again when the dependency is merged. True: it went back.
    /// </summary>
    internal bool WaitForDeps(JsonObject t, string why)
    {
        var waits = DependsOn(t).Where(d => DepStatus(t, d).Status == "wait").ToList();
        if (Py.Truthy(t["pr"]) || waits.Count == 0)
        {
            return false;
        }

        var id = Py.Str(t["id"]);
        var names = string.Join(", ", waits);
        t["human_reason"] = null;
        t.Remove("human_action");
        t.Remove("human_watch");
        SetState(t, "new", Lang.L($"{why}: ждёт {names}", $"{why}: waits for {names}"));
        Settle(t, "planner"); // the question of the stopped planner no longer waits for anyone
        var published = waits.Any(d => !string.IsNullOrEmpty(Deps.SplitDep(d).Project));
        Emit(t, "deps", Lang.L($"{id}: ждёт задачу {names} — начнётся после её мержа" + (published ? " и публикации" : ""),
            $"{id}: waits for the task {names} — starts after it is merged" + (published ? " and published" : "")),
            key: $"deps_wait:{string.Join(",", waits)}");
        return true;
    }

    /// <summary>
    /// <c>sync_search_guard</c>: the sessions of the tasks for the search hook: <c>~/.aiflow/guard/&lt;session id&gt;.json</c>.
    /// The hook runs in every Claude Code session of the machine and learns from this list the main session of an
    /// aiflow task, the mode and the root of its worktree. The files of finished tasks are removed.
    /// </summary>
    internal void SyncSearchGuard(List<JsonObject> tasks)
    {
        var folder = Path.Combine(AiflowPaths.Home(), "guard");
        var mine = Store.Root;
        var mode = P.GuardMode(Cfg);
        var tests = P.TestCommand(Cfg);
        var want = new Dictionary<string, JsonObject>();
        // the list is always needed: by it the hook also keeps a task session from writing outside its worktree
        foreach (var t in tasks)
        {
            if (TaskStates.Terminal.Contains(Py.AsString(t["state"]) ?? string.Empty))
            {
                continue;
            }

            foreach (var role in new[] { "planner", "worker" })
            {
                var entry = Cur(t, role);
                var sid = SessionUuid(entry);
                if (sid is not null && SidPattern().IsMatch(sid))
                {
                    var root = Py.AsString(Py.Or(entry?["cwd"], Py.Or(Sess(entry)?["cwd"], null))) ?? mine;
                    var info = new JsonObject
                    {
                        ["project"] = mine,
                        ["task"] = t["id"]?.DeepClone(),
                        ["role"] = role,
                        ["mode"] = mode,
                        ["explorer"] = P.ExplorerMode(Cfg),
                        ["root"] = root,
                    };
                    if (!string.IsNullOrEmpty(tests))
                    {
                        info["test_command"] = tests;
                    }

                    want[sid] = info;
                }
            }
        }

        try
        {
            var have = new Dictionary<string, JsonObject>();
            if (Directory.Exists(folder))
            {
                foreach (var p in Directory.EnumerateFiles(folder, "*.json"))
                {
                    JsonObject info;
                    try
                    {
                        info = PyJson.Read(p) as JsonObject ?? [];
                    }
                    catch (Exception e) when (e is System.Text.Json.JsonException or AiflowError)
                    {
                        info = [];
                    }

                    have[Path.GetFileNameWithoutExtension(p)] = info;
                }
            }

            foreach (var (sid, info) in have)
            {
                if (Py.AsString(info["project"]) == mine && !want.ContainsKey(sid))
                {
                    File.Delete(Path.Combine(folder, $"{sid}.json"));
                    File.Delete(Path.Combine(folder, $"{sid}.count"));
                }
            }

            foreach (var (sid, info) in want)
            {
                if (!have.TryGetValue(sid, out var old) || !JsonNode.DeepEquals(old, info))
                {
                    Directory.CreateDirectory(folder);
                    PyJson.Write(Path.Combine(folder, $"{sid}.json"), info);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // the list is a hint to the hook: without it the work goes on as before
        }
    }

    [GeneratedRegex("^[0-9A-Za-z-]{8,64}$")]
    private static partial Regex SidPattern();

    /// <summary><c>collect_usage</c>: the tokens of the sessions of each task, by the board step of each cycle.</summary>
    internal void CollectUsage(List<JsonObject> tasks)
    {
        foreach (var t in tasks)
        {
            if (Py.Truthy(t["cleaned"]))
            {
                continue;
            }

            var entries = (t["sessions"] as JsonObject ?? [])
                .SelectMany(kv => (kv.Value as JsonArray ?? []).OfType<JsonObject>()
                    .Where(e => Py.Truthy(e["session_id"]))
                    .Select(e => (At: Py.AsString(Py.Or(e["started_at"], null)) ?? "", Role: kv.Key, E: e)))
                .OrderBy(x => x.At, StringComparer.Ordinal)
                .ToList();
            var seen = new HashSet<string>();
            var counted = new HashSet<string>();
            var step = TaskStates.StepFinder(t, _clock); // the board step of the task at the time of the cycle
            foreach (var (_, role, e) in entries) // by time: the shared history goes to the session where it appeared
            {
                var sid = Py.Str(e["session_id"]);
                if (!counted.Add(sid))
                {
                    continue; // one session in two roles (the planner did the task itself): counted once
                }

                if (Transcripts.Usage(sid, seen, step) is { Count: > 0 } u)
                {
                    var row = new JsonObject { ["role"] = role };
                    foreach (var (k, v) in u)
                    {
                        row[k] = v?.DeepClone();
                    }

                    SetDefaultObject(t, "usage")[sid] = row;
                }
            }

            AddReviewerUsage(t);
            Store.SaveTask(t);
        }
    }

    /// <summary><c>add_reviewer_usage</c>: the tokens of the AI review of the task.</summary>
    internal void AddReviewerUsage(JsonObject t)
    {
        if (Usage.ReviewerUsage(Store, Py.Str(t["id"]), TaskStates.StepFinder(t, _clock)) is { Count: > 0 } u)
        {
            SetDefaultObject(t, "usage")["reviewer"] = u;
        }
    }

    /// <summary><c>collect_coordinator_usage</c>: the tokens of the coordinator sessions of the project.</summary>
    internal void CollectCoordinatorUsage() => Usage.CollectCoordinatorUsage(Store, _clock);

    /// <summary><c>check_batch_done</c>: nothing is left to do, and some tasks finished: the batch is announced once.</summary>
    internal void CheckBatchDone(List<JsonObject> tasks)
    {
        string State(JsonObject t) => Py.AsString(t["state"]) ?? string.Empty;
        var live = tasks.Where(t => !TaskStates.Terminal.Contains(State(t)) && State(t) is not ("needs_human" or "answered")
            && !(TaskStates.TalkKinds.Contains(Py.AsString(t["kind"]) ?? "\0") || Py.AsString(t["kind"]) == "session"));
        var unannounced = tasks.Where(t => TaskStates.Finished.Contains(State(t)) && !Py.Truthy(t["batch_announced"]))
            .ToList();
        if (live.Any() || unannounced.Count == 0)
        {
            return;
        }

        foreach (var t in unannounced)
        {
            t["batch_announced"] = true;
            Store.SaveTask(t);
        }

        var human = tasks.Where(t => State(t) == "needs_human").Select(t => Py.Str(t["id"])).ToList();
        var merged = unannounced.Count(t => State(t) == "merged");
        var parts = new List<string>();
        if (merged > 0)
        {
            parts.Add(Lang.L($"смержено {merged}", $"merged {merged}"));
        }

        if (unannounced.Count > merged)
        {
            var done = unannounced.Count - merged;
            parts.Add(Lang.L($"выполнено без PR {done}", $"done without a PR {done}"));
        }

        var text = Lang.L("пачка завершена: ", "batch finished: ") + string.Join(", ", parts);
        if (human.Count > 0)
        {
            var names = string.Join(", ", human);
            text += Lang.L($", ждут вас: {names}", $", need you: {names}");
        }

        Emit(null, "batch_done", text);
    }
}
