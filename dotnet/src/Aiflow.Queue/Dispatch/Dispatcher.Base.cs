using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Dispatch;

/// <summary>The base branch: whether it is on origin, its CI (the header and the red-branch pause), and the CI runners.</summary>
public partial class Dispatcher
{
    /// <summary><c>BASE_RERUN_WAIT</c>: minutes to wait until GitHub shows the rerun build as running.</summary>
    public const double BaseRerunWait = 10;

    /// <summary><c>BASE_INFRA_RERUN_WAIT</c>: minutes between the reruns of a build that failed because of a runner or the network.</summary>
    public const double BaseInfraRerunWait = 15;

    /// <summary>
    /// <c>BASE_CI_MINUTES</c>: how often the CI of the base branch is read for the project header while nothing runs and
    /// <c>watch_integration</c> is off.
    /// </summary>
    public const double BaseCiMinutes = 2;

    /// <summary><c>RUNNERS_CHECK_MINUTES</c>: how often the list of CI runners is read while they are fine.</summary>
    public const double RunnersCheckMinutes = 3;

    /// <summary><c>RUNNERS_OFFLINE_MINUTES</c>: how long the runners must be offline in a row for the <c>runners_offline</c> pause.</summary>
    public const double RunnersOfflineMinutes = 5;

    // _BASE_SEEN: (project, base branch) → when it was checked and whether the branch is on origin (null: unknown).
    // It lives for the process, as in Python: each pass builds a new Dispatcher.
    private static readonly ConcurrentDictionary<(string Root, string Branch), (DateTimeOffset At, bool? Found)> BaseSeen = new();

    /// <summary>
    /// Records what <see cref="CheckBase"/> found for the branch of the project (<paramref name="found"/> null: it could
    /// not check), as the Python tests write <c>_BASE_SEEN</c>: a test runs without <c>git ls-remote</c>.
    /// </summary>
    public static void SeeBase(string root, string branch, bool? found, DateTimeOffset at) =>
        BaseSeen[(root, branch)] = (at, found);

    /// <summary>Empties the cache of <see cref="CheckBase"/> (<c>_BASE_SEEN</c>).</summary>
    public static void ForgetBaseSeen() => BaseSeen.Clear();

    /// <summary><c>check_base</c>: no base branch on origin: a pause, not sessions that run into it.</summary>
    public void CheckBase()
    {
        var @base = BaseBranch;
        var key = (Root, @base);
        var now = Now();

        // the branch is there: checked every 10 minutes; not there or unknown: every minute
        if (!BaseSeen.TryGetValue(key, out var cached)
            || (now - cached.At).TotalSeconds > (cached.Found == true ? 600 : 60))
        {
            bool? found;
            try
            {
                var p = ProcessRunner.Run(["git", "ls-remote", "--heads", "origin", BranchName.FullRef(@base)], Root, timeoutSeconds: 30);
                found = p.ExitCode == 0 ? p.Stdout.Trim().Length > 0 : null;
            }
            catch (AiflowError)
            {
                found = null;
            }

            cached = BaseSeen[key] = (Now(), found);
        }

        if (cached.Found is null)
        {
            return; // the network or the access: no reason to stop the queue
        }

        if (cached.Found == false)
        {
            Pause("base_missing", null, Lang.L($"базовой ветки {@base} нет на origin: поправьте base_branch "
                + "в .aiflow/config.json либо создайте ветку",
                $"the base branch {@base} is not on origin: fix base_branch "
                + "in .aiflow/config.json or create the branch"));
        }
        else
        {
            Unpause(["base_missing"], Lang.L($"базовая ветка {@base} есть на origin, очередь продолжает",
                $"the base branch {@base} is on origin, the queue continues"));
        }
    }

    /// <summary>
    /// <c>check_runners</c>: all self-hosted runners are offline: review and merge wait (the pause
    /// <c>runners_offline</c>), planning and code go on. The pause comes only when the runners are offline
    /// <see cref="RunnersOfflineMinutes"/> in a row. The list is read every <see cref="RunnersCheckMinutes"/>; while the
    /// runners are offline or the pause stands, every pass.
    /// </summary>
    public void CheckRunners()
    {
        var q = Q;
        var paused = (JsonRead.Or(q["pauses"], null) as JsonObject)?.ContainsKey("runners_offline") ?? false;
        if (!paused && !JsonRead.Truthy(q["runners_offline_since"]) && AgeMinutes(q["runners_checked_at"]) < RunnersCheckMinutes)
        {
            return;
        }

        q["runners_checked_at"] = Iso();
        if (Gh.Runners() is not var (online, offline))
        {
            return;
        }

        if (online != 0)
        {
            q.Remove("runners_offline_since");
        }
        else if (!paused && !q.ContainsKey("runners_offline_since"))
        {
            q["runners_offline_since"] = Iso();
        }

        if (online == 0 && !paused && AgeMinutes(q["runners_offline_since"]) >= RunnersOfflineMinutes)
        {
            var names = string.Join(", ", offline);
            var lift = TaskStates.PauseLifts["runners_offline"];
            Pause("runners_offline", null, Lang.L($"все раннеры CI офлайн ({names}): ревью и мерж ждут, задачи "
                + $"планируются и пишутся как обычно; {lift}",
                $"all CI runners are offline ({names}): review and merge wait, tasks "
                + $"are planned and written as usual; {lift}"));
        }
        else if (online != 0 && paused)
        {
            Unpause(["runners_offline"], Lang.L($"раннеры CI снова онлайн ({online}): ревью и мерж продолжают",
                $"CI runners are online again ({online}): review and merge continue"));
        }
    }

    /// <summary>
    /// <c>check_base_ci</c>: the CI of the base branch for the project header (<c>q["base_ci"]</c>) and, with
    /// <c>watch_integration</c>, for the pause <c>integration_red</c>: one <c>gh run list</c> a pass feeds both.
    /// Without <c>watch_integration</c> it is read at most every <see cref="BaseCiMinutes"/>, and every pass while
    /// something runs. A failure of gh keeps the old value.
    /// </summary>
    public void CheckBaseCi()
    {
        var q = Q;
        var branch = BaseBranch;
        var cur = JsonRead.Or(q["base_ci"], null) as JsonObject;
        if (cur is not null && JsonRead.AsString(cur["branch"]) != branch)
        {
            // the base branch was renamed: the old value is not about it
            q.Remove("base_ci");
            q.Remove("base_ci_read_at");
            cur = null;
        }

        var watch = JsonRead.Truthy(Cfg["watch_integration"]);
        if (!watch && !(cur is not null && JsonRead.AsString(cur["state"]) == "run")
            && AgeMinutes(q["base_ci_read_at"]) < BaseCiMinutes)
        {
            return;
        }

        q["base_ci_read_at"] = Iso();
        List<JsonObject>? runs;
        try
        {
            runs = Gh.PushRuns(branch);
        }
        catch (Exception e) when (e is AiflowError or IOException)
        {
            runs = null;
        }

        if (runs is null)
        {
            return;
        }

        var summary = Ci.BaseSummary(branch, new JsonArray([.. runs.Select(r => (JsonNode)r.DeepClone())]), Iso());
        if (summary is not null)
        {
            q["base_ci"] = summary;
        }
        else
        {
            q.Remove("base_ci");
        }

        if (watch)
        {
            CheckIntegration(Gh.LastPushRun(branch, runs));
        }
    }

    /// <summary>
    /// The CD label of the project (<c>q["cd"]</c>): the workflows started by the merge of the last merged task. The
    /// record is the cache: a settled result (<c>ok</c>, or no runs for a project that does not wait for them) stays until
    /// the next merge, an unsettled one is read every minute, a failed one every 10 minutes (a later run can clear it).
    /// A failure of gh keeps the old record.
    /// </summary>
    public void CheckCd()
    {
        var q = Q;
        var last = LastMerged();
        if (last is null)
        {
            return;
        }

        var id = JsonRead.Str(last["id"]);
        var pr = JsonRead.Str(last["pr"]);
        var cur = JsonRead.Or(q["cd"], null) as JsonObject;
        var same = cur is not null && JsonRead.AsString(cur["task"]) == id && JsonRead.Str(cur["pr"]) == pr;
        if (same)
        {
            var state = JsonRead.AsString(cur!["state"]);
            var due = state switch
            {
                "fail" => AgeMinutes(cur["at"]) >= 10,
                "ok" => false,
                _ => !JsonRead.Truthy(cur["settled"]) && AgeMinutes(cur["at"]) >= 1,
            };
            if (!due)
            {
                return;
            }
        }

        if (AgeMinutes(q["cd_tried_at"]) < 1)
        {
            return; // the last read failed: not every pass
        }

        MergeCheck c;
        try
        {
            c = _mergeInspect(Root, last);
        }
        catch (Exception e) when (e is AiflowError or IOException)
        {
            q["cd_tried_at"] = Iso();
            return;
        }

        if (c.Unread)
        {
            q["cd_tried_at"] = Iso(); // the old record stays
            return;
        }

        q.Remove("cd_tried_at");
        var waits = !Cfg.ContainsKey("wait_workflows") || JsonRead.Truthy(Cfg["wait_workflows"]);
        var (st, settled) = c.Runs == 0 && !waits
            ? ("none", c.State != "wait")
            : c.State switch
            {
                "failed" => ("fail", true),
                "wait" => ("running", false),
                _ => ("ok", true),
            };
        q["cd"] = new JsonObject
        {
            ["task"] = id,
            ["pr"] = last["pr"]?.DeepClone(),
            ["state"] = st,
            ["note"] = c.Note,
            ["at"] = Iso(),
            ["settled"] = settled,
        };
    }

    // the task in "merged" with a PR that entered it last (the latest "to": "merged" of its history)
    private JsonObject? LastMerged()
    {
        JsonObject? best = null;
        var bestAt = string.Empty;
        foreach (var t in Tasks)
        {
            if (JsonRead.AsString(t["state"]) != "merged" || !JsonRead.Truthy(t["pr"]))
            {
                continue;
            }

            var at = (JsonRead.Or(t["history"], null) as JsonArray ?? [])
                .OfType<JsonObject>().Where(h => JsonRead.AsString(h["to"]) == "merged")
                .Select(h => JsonRead.AsString(h["at"]) ?? string.Empty).DefaultIfEmpty(JsonRead.AsString(t["state_at"]) ?? string.Empty).Max()!;
            if (best is null || string.CompareOrdinal(at, bestAt) >= 0)
            {
                best = t;
                bestAt = at;
            }
        }

        return best;
    }

    /// <summary>
    /// <c>check_integration</c>: a finished build of the base branch. Red: the pause <c>integration_red</c> (unless the
    /// user continued on this very build) and the repair by <see cref="FixBase"/>; green: the pause and the repair
    /// records go.
    /// </summary>
    public void CheckIntegration(JsonObject? r)
    {
        if (r is null || JsonRead.AsString(r["status"]) != "completed")
        {
            return;
        }

        var @base = BaseBranch;
        if (JsonRead.AsString(r["conclusion"]) is "failure" or "timed_out" or "startup_failure")
        {
            var mode = TaskStates.BaseFixMode(Cfg);
            var sha = RunSha(r);
            var url = JsonRead.AsString(JsonRead.Or(r["url"], null)) ?? string.Empty;
            Q["base_red"] = new JsonObject { ["sha"] = sha, ["url"] = url };

            // the build URL is a spare key: the decision could be made when the commit was not recorded yet
            var ok = JsonRead.AsString((JsonRead.Or(Q["base_red_ok"], null) as JsonObject)?["sha"]);
            if (ok is not null && (ok == sha || ok == (url.Length > 0 ? url : sha)))
            {
                return; // the user continued review and merge on top of this red build (accept_red)
            }

            Q.Remove("base_red_ok"); // another commit is red: the former "continue" is not about it
            var fixing = mode != "off" || JsonRead.Truthy((JsonRead.Or(Q["base_fix"], null) as JsonObject)?["wanted"]);
            var fix = fixing ? BaseFixFor(r) : [];
            if (fixing)
            {
                ReadBaseInfra(r, fix); // the cause first: the pause text and the runner gate depend on it
            }

            if (mode != "off" && RunnerNeverComes(r, fix))
            {
                return; // no runner comes for the failed jobs: a pause would wait for nothing, and the human was told
            }

            var at = Get(r, "url");
            var lift = TaskStates.PauseLifts["integration_red"];
            var how = mode switch
            {
                "auto" => Lang.L(". Чиню сам: перезапускаю упавшие задания, а если упадут снова — ставлю задачу на починку",
                    ". I fix it myself: I rerun the failed jobs, and if they fail again, I add a task to fix it"),
                "ask" => Lang.L(". Перезапускаю упавшие задания, а если упадут снова — спрошу вас, что делать",
                    ". I rerun the failed jobs, and if they fail again, I ask you what to do"),
                _ => string.Empty,
            };
            if (mode != "off" && JsonRead.AsString(fix["infra_kind"]) == "network" && !JsonRead.Truthy(fix["wanted"]) && !FixTaskBusy(fix))
            {
                var every = IntText(BaseInfra.Minutes(Cfg));
                how = Lang.L($". Это сбой сети GitHub: перезапускаю упавшие задания раз в {every} мин, пока сборка не пройдёт",
                    $". This is a GitHub network failure: I rerun the failed jobs every {every} min until the build passes");
            }

            // the note is the address of the red build: the panel links to it
            Pause("integration_red", null, Lang.L($"ветка {@base} покраснела после мержа: "
                    + $"{at}. Задачи планируются и пишутся как обычно; {lift}",
                    $"the branch {@base} turned red after a merge: "
                    + $"{at}. Tasks are planned and written as usual; {lift}") + how,
                note: url);
            if (fixing)
            {
                FixBase(r, fix);
            }
        }
        else
        {
            foreach (var key in new[] { "base_fix", "base_red", "base_red_ok" })
            {
                Q.Remove(key);
            }

            if (JsonRead.AsString(r["conclusion"]) == "success")
            {
                CiInfraRecord.Forget(Store.Root); // every job passed: the count of reruns without a runner starts over
            }

            Unpause(["integration_red"], Lang.L($"ветка {@base} снова зелёная: ревью и мерж продолжают",
                $"the branch {@base} is green again: review and merge continue"));
        }
    }

    // str(r.get("headSha") or r.get("url") or "")
    private static string RunSha(JsonObject r) => JsonRead.Str(JsonRead.Or(r["headSha"], JsonRead.Or(r["url"], string.Empty)));

    // r.get(key, "") in an f-string: "" without the key, the value as Python prints it otherwise
    private static string Get(JsonObject r, string key) => r.ContainsKey(key) ? TextOf(r[key]) : string.Empty;

    private static string TextOf(JsonNode? v) => v is null ? "None" : JsonRead.Str(v);

    // x == n of Python for a JSON value and an int: only a number equals a number
    private static bool SameNumber(JsonNode? x, long n) =>
        x is JsonValue v && v.GetValueKind() == JsonValueKind.Number
        && (v.TryGetValue<long>(out var l) ? l == n : v.TryGetValue<double>(out var d) && d == n);
}
