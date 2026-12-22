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
        var st = JsonRead.AsString(other?["state"]);
        if (st is null or "cancelled")
        {
            return ("gone", "");
        }

        if (!TaskStates.Finished.Contains(st))
        {
            return ("wait", "");
        }

        var published = JsonRead.Or(t["deps_published"], null) as JsonArray ?? [];
        if (string.IsNullOrEmpty(Deps.SplitDep(d).Project) || st == "done" || !JsonRead.Truthy(other!["pr"])
            || published.Any(x => JsonRead.AsString(x) == d))
        {
            return ("ok", "");
        }

        var otherCfg = otherStore!.Config();
        if (otherCfg.ContainsKey("wait_workflows") && !JsonRead.Truthy(otherCfg["wait_workflows"]))
        {
            return ("ok", "");
        }

        if (JsonRead.Or((JsonRead.Or(t["deps_checked"], null) as JsonObject)?[d], null) is JsonObject last && last.Count > 0
            && AgeMinutes(last["at"]) < 1)
        {
            return (JsonRead.AsString(JsonRead.Or(last["status"], null)) ?? "wait", JsonRead.AsString(JsonRead.Or(last["note"], null)) ?? "");
        }

        var (status, note) = _mergeWorkflows(otherStore.Root, other);
        if (status == "ok")
        {
            SetDefaultArray(t, "deps_published").Add(d);
            (JsonRead.Or(t["deps_checked"], null) as JsonObject)?.Remove(d);
        }
        else
        {
            SetDefaultObject(t, "deps_checked")[d] = new JsonObject { ["at"] = Iso(), ["status"] = status, ["note"] = note };
        }

        Store.SaveTask(t);
        return (status, note);
    }

    private static List<string> DependsOn(JsonObject t) =>
        [.. (JsonRead.Or(t["depends_on"], null) as JsonArray ?? []).Select(x => JsonRead.Str(x))];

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

    /// <summary><c>deps_ok</c>: every dependency is ready (the work gate: merged, and published for a neighbour).</summary>
    internal bool DepsOk(JsonObject t, Dictionary<string, JsonObject> byId) =>
        DependsOn(t).All(d => DepStatus(t, d, byId).Status == "ok");

    /// <summary>
    /// The gate of the task in <see cref="Schedule"/>: the planning gate (every dependency in review or finished) for
    /// a planner or a talk, the work gate (<see cref="DepsOk"/>) for everything that starts work.
    /// </summary>
    internal bool StartGateOpen(JsonObject t, Dictionary<string, JsonObject> byId) =>
        Deps.PlansEarly(t) ? Deps.ReachedReview(Store, t, byId) : DepsOk(t, byId);

    /// <summary>
    /// <c>wait_for_deps</c>: a task without a PR that has an unfinished dependency goes back to the queue and waits for
    /// it; the planner starts again when the dependency is merged (<c>deps_wait_merge</c>: not at its review). True:
    /// it went back.
    /// </summary>
    internal bool WaitForDeps(JsonObject t, string why)
    {
        var waits = DependsOn(t).Where(d => DepStatus(t, d).Status == "wait").ToList();
        if (JsonRead.Truthy(t["pr"]) || waits.Count == 0)
        {
            return false;
        }

        t["deps_wait_merge"] = true;
        BackToQueue(t, why, waits, early: false);
        return true;
    }

    /// <summary>
    /// A retry of a task without a PR in <c>new</c> or <c>planning</c>: the planner starts again by the planning gate
    /// (<c>deps_wait_merge</c> is removed). While the gate is closed, the task waits in <c>new</c>. True: it went back.
    /// </summary>
    internal bool RetryWaitsForDeps(JsonObject t, string why)
    {
        if (JsonRead.Truthy(t["pr"]))
        {
            return false;
        }

        t.Remove("deps_wait_merge");
        var early = Deps.PlansEarly(t);
        var waits = early
            ? DependsOn(t).Where(d => Deps.DepTask(Store, d, ById).Task is { } o
                && JsonRead.AsString(o["state"]) is not (null or "cancelled") && !Deps.InReviewOrFinished(o)).ToList()
            : DependsOn(t).Where(d => DepStatus(t, d).Status == "wait").ToList();
        if (waits.Count == 0)
        {
            return false;
        }

        BackToQueue(t, why, waits, early);
        return true;
    }

    // the task waits in the queue for its dependencies: the state new and the event
    private void BackToQueue(JsonObject t, string why, List<string> waits, bool early)
    {
        var id = JsonRead.Str(t["id"]);
        var names = string.Join(", ", waits);
        t["human_reason"] = null;
        t.Remove("human_action");
        t.Remove("human_watch");
        SetState(t, "new", Lang.L($"{why}: ждёт {names}", $"{why}: waits for {names}"));
        Settle(t, "planner"); // the question of the stopped planner no longer waits for anyone
        var published = waits.Any(d => !string.IsNullOrEmpty(Deps.SplitDep(d).Project));
        var text = early
            ? Lang.L($"{id}: ждёт задачу {names} — планирование начнётся, когда она пойдёт на ревью",
                $"{id}: waits for the task {names} — planning starts when it goes to review")
            : Lang.L($"{id}: ждёт задачу {names} — начнётся после её мержа" + (published ? " и публикации" : ""),
                $"{id}: waits for the task {names} — starts after it is merged" + (published ? " and published" : ""));
        Emit(t, "deps", text, key: $"deps_wait:{string.Join(",", waits)}");
    }

    /// <summary>
    /// The work gate is closed for a planner that wants to do the task itself: its report goes back to the session.
    /// True: refused (the task stays in planning).
    /// </summary>
    internal bool RefuseSelfWork(JsonObject t, JsonObject rep)
    {
        if (DepsOk(t, ById))
        {
            return false;
        }

        var id = JsonRead.Str(t["id"]);
        var waits = DependsOn(t).Where(d => DepStatus(t, d).Status != "ok").ToList();
        var names = string.Join(", ", waits);
        var published = waits.Any(d => !string.IsNullOrEmpty(Deps.SplitDep(d).Project));
        var text = $"The report {JsonRead.Str(rep["status"])} for task {id} was refused: the dependency {names} is not merged"
            + (published ? " and published" : string.Empty) + " yet, so this task cannot be done now. Do not do it "
            + "yourself: write a plan (a draft PR with the plan, report plan_ready; a change you already made can stay "
            + "in its branch) or delegate it (report delegate). The work starts after the merge"
            + (published ? " and publish" : string.Empty) + ".";
        Store.Log(id, new JsonObject { ["report_rejected"] = $"dependency not merged: {names}" });
        var counts = SetDefaultObject(t, "bounced");
        counts["planner"] = Count(counts, "planner") + 1;
        if (Count(counts, "planner") > 2 || !Wake(t, "planner", text, why: "report"))
        {
            ToHuman(t, Lang.L($"планировщик хотел сделать задачу сам, а зависимость {names} ещё не смержена",
                $"the planner wanted to do the task itself, but the dependency {names} is not merged yet"), "report");
            return true;
        }

        Touch(t, "planner");
        Emit(t, "report_rejected", Lang.L($"{id}: отчёт planner не принят — зависимость {names} ещё не смержена",
            $"{id}: the planner report was rejected — the dependency {names} is not merged yet"),
            key: $"rejected:{JsonRead.Str(rep["rid"])}");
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
            if (TaskStates.Terminal.Contains(JsonRead.AsString(t["state"]) ?? string.Empty))
            {
                continue;
            }

            foreach (var role in new[] { "planner", "worker" })
            {
                var entry = Cur(t, role);
                var sid = SessionUuid(entry);
                if (sid is not null && SidPattern().IsMatch(sid))
                {
                    var root = JsonRead.AsString(JsonRead.Or(entry?["cwd"], JsonRead.Or(Sess(entry)?["cwd"], null))) ?? mine;
                    var cli = Aiflow.Tools.Sessions.SessionClis.EntryTool(entry);
                    var info = new JsonObject
                    {
                        ["project"] = mine,
                        ["task"] = t["id"]?.DeepClone(),
                        ["role"] = role,
                        // a CLI without LSP and subagents searches itself: only the write fence and the test command
                        ["mode"] = cli == Aiflow.Core.CliTools.CliCatalog.Claude ? mode : "off",
                        ["explorer"] = P.ExplorerMode(Cfg),
                        ["root"] = root,
                    };
                    if (cli != Aiflow.Core.CliTools.CliCatalog.Claude)
                    {
                        info["cli"] = cli;
                    }

                    if (!string.IsNullOrEmpty(tests))
                    {
                        info["test_command"] = tests;
                    }

                    var writeRoots = AttachedFolders.WriteRoots(Cfg, role);
                    if (writeRoots.Count > 0)
                    {
                        info["write_roots"] = new JsonArray([.. writeRoots.Select(r => (JsonNode?)r)]);
                    }

                    // the launch window: the limit of the context
                    if (JsonRead.Int(entry?["window"]) is { } window && window > 0)
                    {
                        info["window"] = window;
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
                        info = AiflowJson.Read(p) as JsonObject ?? [];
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
                if (JsonRead.AsString(info["project"]) == mine && !want.ContainsKey(sid))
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
                    AiflowJson.Write(Path.Combine(folder, $"{sid}.json"), info);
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
            if (JsonRead.Truthy(t["cleaned"]))
            {
                continue;
            }

            var entries = (t["sessions"] as JsonObject ?? [])
                .SelectMany(kv => (kv.Value as JsonArray ?? []).OfType<JsonObject>()
                    .Where(e => JsonRead.Truthy(e["session_id"]))
                    .Select(e => (At: JsonRead.AsString(JsonRead.Or(e["started_at"], null)) ?? "", Role: kv.Key, E: e)))
                .OrderBy(x => x.At, StringComparer.Ordinal)
                .ToList();
            var seen = new HashSet<string>();
            var counted = new HashSet<string>();
            var step = TaskStates.StepFinder(t, _clock); // the board step of the task at the time of the cycle
            foreach (var (_, role, e) in entries) // by time: the shared history goes to the session where it appeared
            {
                var sid = JsonRead.Str(e["session_id"]);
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
        if (Usage.ReviewerUsage(Store, JsonRead.Str(t["id"]), TaskStates.StepFinder(t, _clock)) is { Count: > 0 } u)
        {
            SetDefaultObject(t, "usage")["reviewer"] = u;
        }
    }

    /// <summary><c>collect_coordinator_usage</c>: the tokens of the coordinator sessions of the project.</summary>
    internal void CollectCoordinatorUsage() => Usage.CollectCoordinatorUsage(Store, _clock);

    /// <summary><c>check_batch_done</c>: nothing is left to do, and some tasks finished: the batch is announced once.</summary>
    internal void CheckBatchDone(List<JsonObject> tasks)
    {
        string State(JsonObject t) => JsonRead.AsString(t["state"]) ?? string.Empty;
        var live = tasks.Where(t => !TaskStates.Terminal.Contains(State(t)) && State(t) is not ("needs_human" or "answered")
            && !(TaskStates.TalkKinds.Contains(JsonRead.AsString(t["kind"]) ?? "\0") || JsonRead.AsString(t["kind"]) == "session"));
        var unannounced = tasks.Where(t => TaskStates.Finished.Contains(State(t)) && !JsonRead.Truthy(t["batch_announced"]))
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

        var human = tasks.Where(t => State(t) == "needs_human").Select(t => JsonRead.Str(t["id"])).ToList();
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
