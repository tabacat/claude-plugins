using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Dispatch;

/// <summary>The worktree of a task: its setup after the first launch and its removal after the end.</summary>
public partial class Dispatcher
{
    /// <summary>After this many failed removals the worktree is kept and the user is told.</summary>
    public const int DropTries = 3;

    /// <summary>
    /// Prepares the worktree of the task with the <c>worktree_setup</c> commands, once, in the background. The launch
    /// of the first session creates the worktree; while the folder is not there, the next pass tries again.
    /// <c>aiflow setup-worktree</c> writes the result to <c>.aiflow/&lt;id&gt;/setup.json</c>; a failure is told once,
    /// and the task goes on without a prepared worktree.
    /// </summary>
    internal void SetupWorktree(JsonObject t)
    {
        if (JsonRead.Or(t["setup"], null) is not JsonObject setup || JsonRead.Truthy(setup["status"]))
        {
            return;
        }

        var id = JsonRead.Str(t["id"]);
        if (!setup.ContainsKey("at"))
        {
            // the setup is wanted (launch) but not started: wait for the worktree folder
            var wt = WorktreeOf(id);
            if (!Directory.Exists(wt))
            {
                if (AgeMinutes(setup["wanted"]) > 10)
                {
                    t.Remove("setup"); // still no worktree: the session does not work in .claude/worktrees
                }

                return;
            }

            var pid = Spawners.SpawnSetup(Store, t, wt);
            setup["pid"] = pid;
            setup["at"] = Iso();
            setup["dir"] = wt;
            if (pid is null or 0)
            {
                setup["status"] = "failed";
                Emit(t, "error", Lang.L($"{id}: подготовка рабочей копии не запустилась",
                    $"{id}: the worktree setup did not start"), key: "setup");
            }

            return;
        }

        var res = AiflowJson.Read(Path.Combine(Store.Runs, id, "setup.json")) as JsonObject ?? [];
        if (JsonRead.Truthy(res["status"]) && !Time.After(JsonRead.AsString(setup["at"]), JsonRead.AsString(res["at"])))
        {
            var status = JsonRead.Str(res["status"]);
            setup["status"] = status;
            setup["done_at"] = res["at"]?.DeepClone();
            if (status != "done")
            {
                var command = JsonRead.Truthy(res["command"]) ? JsonRead.Str(res["command"]) : "?";
                var code = JsonRead.Str(res["code"]);
                Emit(t, "error", Lang.L(
                    $"{id}: подготовка рабочей копии не удалась на команде «{command}» (код {code}). Задача идёт дальше; "
                    + $"журнал — .aiflow/{id}/setup.log",
                    $"{id}: the worktree setup failed on the command `{command}` (exit code {code}). The task goes on; "
                    + $"log: .aiflow/{id}/setup.log"), key: "setup");
            }
        }
        else if (ProcessInfo.OwnerAlive(setup) == 0 && AgeMinutes(setup["at"]) > 1)
        {
            setup["status"] = "lost"; // the process is gone without a result (the machine was off): no second start
        }
    }

    /// <summary>
    /// A removed worktree of a finished task is there again (a message in its chat restores it): the mark of the removal
    /// goes, so that it is removed once more, <c>worktree_keep_hours</c> after now. Returns whether the task changed.
    /// </summary>
    internal bool WorktreeReturned(JsonObject t)
    {
        var dropped = JsonRead.AsString(t["worktree_dropped"]);
        if (dropped is null or "kept" || !Directory.Exists(WorktreeOf(JsonRead.Str(t["id"]))))
        {
            return false;
        }

        t.Remove("worktree_dropped");
        t["worktree_back"] = Iso();
        return true;
    }

    /// <summary>
    /// Removes the worktree of a finished task (<c>.claude/worktrees/&lt;id&gt;</c>) <c>worktree_keep_hours</c> after
    /// its end or its return (<see cref="WorktreeReturned"/>), when no session of the task works or waits for the user's answer and no review runs; by
    /// a background process, one worktree at a time in the project. The branch stays, uncommitted work goes to <c>git stash</c>. Returns whether the task changed.
    /// </summary>
    internal bool DropWorktree(JsonObject t)
    {
        var id = JsonRead.Str(t["id"]);
        var job = JsonRead.Or(t["worktree_drop"], null) as JsonObject;
        if (job is not null && JsonRead.Truthy(job["at"]))
        {
            var res = AiflowJson.Read(Path.Combine(Store.Runs, id, "worktree.json")) as JsonObject ?? [];
            var status = JsonRead.AsString(res["status"]);
            if (status is "done" or "failed" && !Time.After(JsonRead.AsString(job["at"]), JsonRead.AsString(res["at"])))
            {
                if (status == "done")
                {
                    t.Remove("worktree_drop");
                    t.Remove("worktree_back");
                    t["worktree_dropped"] = Iso();
                    Store.Log(id, new JsonObject { ["worktree_dropped"] = res.DeepClone() });
                    Dropping = false; // the next worktree can start in this pass
                    return true;
                }

                return DropFailed(t, JsonRead.Truthy(res["error"])
                    ? JsonRead.Str(res["error"])
                    : Lang.L("ошибка без текста", "error with no message"));
            }

            if (ProcessInfo.OwnerAlive(job) == 0 && AgeMinutes(job["at"]) > 2)
            {
                return DropFailed(t, Lang.L("процесс удаления пропал без итога",
                    "the removal process disappeared without a result"));
            }

            Dropping = true;
            return false;
        }

        var wt = WorktreeOf(id);
        if (!Directory.Exists(wt))
        {
            t.Remove("worktree_drop");
            t.Remove("worktree_back");
            t["worktree_dropped"] = Iso(); // no worktree (the task ran without one, or it was removed by hand)
            return true;
        }

        var hours = Cfg.TryGetPropertyValue("worktree_keep_hours", out var h) ? h is null ? 1.0 : JsonRead.Float(h) ?? 1.0 : 1.0;
        if (hours < 0 || Dropping || AgeMinutes(t["state_at"]) < hours * 60
            || (t["worktree_back"] is { } back && AgeMinutes(back) < hours * 60))
        {
            return false;
        }

        if (job is not null && JsonRead.Truthy(job["next_at"]) && !Time.After(Iso(), JsonRead.AsString(job["next_at"])))
        {
            return false; // the last try failed: wait until the processes let the files go
        }

        foreach (var (_, list) in JsonRead.Or(t["sessions"], null) as JsonObject ?? [])
        {
            if ((list as JsonArray ?? []).Any(e => SState(e as JsonObject) == "working"))
            {
                return false; // a session still works in the worktree: its files are open
            }
        }

        var holders = WorktreeHolders(t, wt);
        if (holders.Any(s => JsonRead.AsString(s["state"]) == "working"))
        {
            return false; // another session works in the worktree: wait for it
        }

        if (holders.Any(s => AsksUser(t, s)))
        {
            return false; // the stop would take the question away while the user answers it
        }

        if (ReviewRunning(t) || ProcessInfo.OwnerAlive(t["auto_review"]) != 0)
        {
            return false;
        }

        if (holders.Count > 0)
        {
            // An idle session is alive and holds the worktree as its current folder: the removal failed with
            // "file in use". Stopping does not erase the conversation; the removal runs in the next pass, when the
            // processes have exited.
            foreach (var s in holders)
            {
                Clis.Of(JsonRead.Str(s["id"])).Stop(JsonRead.Str(s["id"]));
            }

            return false;
        }

        if (StopOldSessions(t))
        {
            return true; // an idle background session of an older aiflow can hold the folder too: removed in the next pass
        }

        if (job is null)
        {
            // a new removal, not a retry: the result of an earlier one (the task was back at work since) says nothing
            // about the files that are there now
            ForgetDropResult(id);
        }

        var pid = Spawners.SpawnDrop(Store, t, wt);
        if (pid is null or 0)
        {
            return DropFailed(t, Lang.L("процесс удаления не запустился", "the removal process did not start"));
        }

        var next = job?.DeepClone() as JsonObject ?? [];
        next["pid"] = pid;
        next["at"] = Iso();
        next.Remove("next_at");
        t["worktree_drop"] = next;
        Dropping = true;
        return true;
    }

    /// <summary>
    /// The live session processes that sit in the worktree: the sessions of the task and any session whose folder is in
    /// the worktree.
    /// </summary>
    internal List<JsonObject> WorktreeHolders(JsonObject t, string wt)
    {
        var own = new HashSet<string>();
        foreach (var (_, list) in JsonRead.Or(t["sessions"], null) as JsonObject ?? [])
        {
            foreach (var e in list as JsonArray ?? [])
            {
                own.Add(JsonRead.Str(e?["id"]));
            }
        }

        var @base = NormPath(wt);
        var sep = Path.DirectorySeparatorChar.ToString();
        var found = new List<JsonObject>();
        foreach (var (sid, s) in Sessions)
        {
            if (!JsonRead.Truthy(s["pid"]))
            {
                continue; // no process: it holds no folder
            }

            var cwd = JsonRead.Truthy(s["cwd"]) ? NormPath(JsonRead.Str(s["cwd"])) : string.Empty;
            if (own.Contains(sid) || (cwd.Length > 0 && (cwd == @base || cwd.StartsWith(@base + sep, StringComparison.Ordinal))))
            {
                found.Add(s);
            }
        }

        return found;
    }

    /// <summary>
    /// A removal failed. After <see cref="DropTries"/> tries the worktree is kept and the user is told; before that the
    /// next try is <c>30 × tries</c> minutes later.
    /// </summary>
    internal bool DropFailed(JsonObject t, string why)
    {
        var id = JsonRead.Str(t["id"]);
        var job = JsonRead.Or(t["worktree_drop"], null) as JsonObject;
        var tries = (JsonRead.Int(JsonRead.Or(job?["tries"], null)) ?? 0) + 1;
        if (tries >= DropTries)
        {
            t.Remove("worktree_drop");
            t["worktree_dropped"] = "kept"; // no more tries: the worktree stays, the user is told
            var reason = HumanCodes.ShortReason(why, 160);
            Emit(t, "error", Lang.L(
                $"{id}: рабочую копию .claude/worktrees/{id} удалить не удалось ({reason}). Удалите её сами, когда "
                + $"закроете программы, которые держат её файлы: git worktree remove --force .claude/worktrees/{id}",
                $"{id}: could not remove the worktree .claude/worktrees/{id} ({reason}). Remove it yourself after you "
                + $"close the programs that hold its files: git worktree remove --force .claude/worktrees/{id}"),
                key: "worktree_drop");
        }
        else
        {
            t["worktree_drop"] = new JsonObject
            {
                ["tries"] = tries,
                ["next_at"] = Time.Iso(Now() + TimeSpan.FromMinutes(30 * tries)),
                ["error"] = why,
            };
        }

        Store.Log(id, new JsonObject { ["worktree_drop_failed"] = why, ["tries"] = tries });
        return true;
    }

    private string WorktreeOf(string id) => Path.Combine(Root, ".claude", "worktrees", id);

    private void ForgetDropResult(string id)
    {
        var path = Path.Combine(Store.Runs, id, "worktree.json");
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    // the full path to compare: one separator, no "." and "..", none at the end, and on Windows in lower case
    private static string NormPath(string p)
    {
        string full;
        try
        {
            full = Path.GetFullPath(p);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            full = p;
        }

        full = Path.TrimEndingDirectorySeparator(full);
        return OperatingSystem.IsWindows() ? full.ToLowerInvariant() : full;
    }
}
