using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;
using Aiflow.Queue.Prompts;
using Aiflow.Tools;

namespace Aiflow.Queue.Dispatch;

/// <summary>The red base branch: the user's choices (continue, a fix task) and the repair without a human.</summary>
public partial class Dispatcher
{
    /// <summary>
    /// The red build of the base branch that holds review and merge: {sha, url}. The record <c>base_red</c> comes with
    /// the check of the build; before it (a queue written by an earlier version) it is taken from <c>base_fix</c> or
    /// from the address in the pause.
    /// </summary>
    public JsonObject RedBuild()
    {
        var red = JsonRead.Or(Q["base_red"], null) as JsonObject ?? [];
        if (JsonRead.Truthy(red["sha"]))
        {
            return red;
        }

        var fix = JsonRead.Or(Q["base_fix"], null) as JsonObject ?? [];
        var pause = JsonRead.Or((JsonRead.Or(Q["pauses"], null) as JsonObject)?["integration_red"], null) as JsonObject;
        var note = JsonRead.Str(JsonRead.Or(pause?["note"], string.Empty));
        return new JsonObject
        {
            ["sha"] = JsonRead.Or(fix["sha"], note)?.DeepClone(),
            ["url"] = JsonRead.Or(fix["url"], note.StartsWith("http", StringComparison.Ordinal) ? note : string.Empty)?.DeepClone(),
        };
    }

    /// <summary>
    /// The command <c>accept_red</c>: the user continued review and merge with a red base branch: another task already
    /// fixes it, or the build fails not because of the code. The decision is about this commit: when the next one turns
    /// red, the pause returns.
    /// </summary>
    public void AcceptRed()
    {
        var @base = BaseBranch;
        if (!RedHolds())
        {
            Emit(null, "pause_kept", Lang.L($"ветка {@base} не держит ревью и мерж: продолжать нечего",
                $"branch {@base} does not hold review and merge: nothing to continue"));
            return;
        }

        Q["base_red_ok"] = new JsonObject { ["sha"] = RedBuild()["sha"]?.DeepClone(), ["at"] = Iso() };
        Unpause(["integration_red"], Lang.L($"ревью и мерж продолжены вручную, хотя ветка {@base} красная. Покраснеет "
            + "следующий коммит — пауза вернётся",
            $"review and merge continue by hand, though the branch {@base} is red. If the "
            + "next commit turns red, the pause returns"));
    }

    /// <summary>
    /// The command <c>fix_base</c>: the user asked for a task that fixes the red base branch. The next check of the
    /// build (<see cref="FixBase"/>) adds it: it needs the build itself, which is not here.
    /// </summary>
    public void WantBaseFix()
    {
        var @base = BaseBranch;
        var red = RedBuild();
        if (!RedHolds() || !JsonRead.Truthy(red["sha"]))
        {
            Emit(null, "pause_kept", Lang.L($"ветка {@base} сейчас не держит ревью и мерж: чинить нечего",
                $"branch {@base} does not hold review and merge now: nothing to fix"));
            return;
        }

        var fix = JsonRead.Or(Q["base_fix"], null) as JsonObject ?? [];
        if (!JsonNode.DeepEquals(fix["sha"], red["sha"]))
        {
            fix = new JsonObject
            {
                ["sha"] = red["sha"]?.DeepClone(),
                ["url"] = JsonRead.Or(red["url"], string.Empty)?.DeepClone(),
                ["reruns"] = 0,
            };
        }

        if (BusyBaseFix() is { } busy)
        {
            var id = JsonRead.Str(busy["id"]);
            Emit(null, "pause_kept", Lang.L($"ветку {@base} уже чинит задача {id}: вторую не ставлю",
                $"the task {id} already fixes the branch {@base}: no second task"));
            return;
        }

        fix["wanted"] = true;
        Q["base_fix"] = fix;
    }

    /// <summary>
    /// The record <c>base_fix</c> of this red build: sha, reruns, task. Another commit turned red: a new record.
    /// </summary>
    public JsonObject BaseFixFor(JsonObject r)
    {
        var sha = RunSha(r);
        var fix = JsonRead.Or(Q["base_fix"], null) as JsonObject ?? [];
        if (JsonRead.AsString(fix["sha"]) != sha)
        {
            fix = new JsonObject { ["sha"] = sha, ["url"] = JsonRead.Or(r["url"], string.Empty)?.DeepClone(), ["reruns"] = 0 };
        }

        Q["base_fix"] = fix;
        return fix;
    }

    /// <summary>
    /// The build failed without a runner, and one of its jobs was already rerun <see cref="CiInfraRecord.Limit"/> times
    /// (the record of the project, shared with the review). Then the pause <c>integration_red</c> would wait for
    /// nothing: there is none (or it is lifted), and the human is told once that no runner comes. A task the user asked
    /// for is not stopped by this.
    /// </summary>
    public bool RunnerNeverComes(JsonObject r, JsonObject fix)
    {
        if (JsonRead.Truthy(fix["wanted"]) || FixTaskBusy(fix))
        {
            return false;
        }

        ReadBaseInfra(r, fix);
        List<string> jobs = [.. (fix["infra_jobs"] as JsonArray ?? []).Select(JsonRead.Str)];
        if (!JsonRead.Truthy(fix["infra"]) || JsonRead.AsString(fix["infra_kind"]) != "runner" || jobs.Count == 0)
        {
            return false;
        }

        var spent = CiInfraRecord.Exhausted(CiInfraRecord.Read(Store.Root), jobs);
        if (spent.Count == 0)
        {
            return false;
        }

        var @base = BaseBranch;
        var what = string.Join(", ", spent);
        Unpause(["integration_red"], Lang.L($"ветка {@base}: раннер для заданий {what} не приходит — ревью и мерж его "
            + "больше не ждут",
            $"branch {@base}: no runner comes for the jobs {what}; review and merge do not "
            + "wait for it any longer"));
        var told = CiInfraRecord.Tell(Store.Root, spent);
        if (told.Count > 0)
        {
            var n = string.Join(", ", told);
            var limit = CiInfraRecord.Limit;
            var url = JsonRead.Str(JsonRead.Or(fix["url"], JsonRead.Or(r["url"], string.Empty)));
            Emit(null, "ci_no_runner", Lang.L(
                $"ветка {@base}: задания {n} не получили раннер и после {limit} перезапусков. Больше их не "
                + "перезапускаю, а ревью и мерж из-за них не держу. Почините раннер или уберите задание из workflow. "
                + $"Сборка: {url}",
                $"branch {@base}: the jobs {n} got no runner after {limit} reruns. I do not rerun them again "
                + "and do not hold review and merge for them. Fix the runner or remove the job from the workflow. "
                + $"Build: {url}"));
        }

        return true;
    }

    /// <summary>
    /// A red base branch is fixed without a human. First the failed jobs of the build are rerun: a flaky test usually
    /// passes the second time, and that costs no token. When they fail again, a fix task is added. What was already
    /// done for this build is in <c>queue.json</c> (<c>base_fix</c>): sha, reruns, task.
    /// </summary>
    public void FixBase(JsonObject r, JsonObject fix)
    {
        // the fix task was cancelled: no second one for the same build, but a runner failure is still rerun
        var task = JsonRead.Truthy(fix["task"]) ? ById.GetValueOrDefault(JsonRead.Str(fix["task"])) : null;
        var state = task is null ? null : JsonRead.AsString(task["state"]);
        var dropped = state == "cancelled";
        var wanted = JsonRead.Truthy(fix["wanted"]); // the user asked for a fix task (fix_base)
        if (FixTaskBusy(fix))
        {
            return;
        }

        var @base = BaseBranch;
        var attempt = JsonRead.Int(JsonRead.Or(r["attempt"], 1)) ?? 1;
        if (SameNumber(fix["rerun_attempt"], attempt) && AgeMinutes(fix["rerun_at"]) < BaseRerunWait)
        {
            return; // the rerun is asked for, but GitHub still shows the former, failed attempt
        }

        var runId = JsonRead.Int(r["databaseId"]);
        if (wanted)
        {
            ReadBaseInfra(r, fix); // without the user's request RunnerNeverComes has already read it
        }

        if (JsonRead.Truthy(fix["infra"]) && !wanted)
        {
            // not the code: no task, the failed jobs are rerun at an interval (BaseInfraRerunWait for a runner,
            // BaseInfra.Minutes for the network) until the runner or the network is back. A rerun that waits in the
            // GitHub queue does not come here: CheckIntegration looks at finished builds only
            var network = JsonRead.AsString(fix["infra_kind"]) == "network";
            if (AgeMinutes(fix["rerun_at"]) < (network ? BaseInfra.Minutes(Cfg) : BaseInfraRerunWait))
            {
                return;
            }

            if (network)
            {
                // no limit and no shared record: the loop ends when the build passes. A failing rerun command is
                // tried again after the interval too
                var ok = Gh.RerunFailed(runId ?? 0);
                fix["rerun_at"] = Iso();
                fix["rerun_attempt"] = attempt;
                if (!ok)
                {
                    return; // nothing was rerun: no event, the next try is after the interval
                }

                var n = Count(fix, "infra_reruns") + 1;
                fix["infra_reruns"] = n;
                var every = IntText(BaseInfra.Minutes(Cfg));
                var buildUrl = JsonRead.Str(fix["url"]);
                if (n == 1)
                {
                    var why = JsonRead.Str(fix["infra"]);
                    Emit(null, "base_fix", Lang.L($"ветка {@base}: {why}. Задачу на починку не ставлю: "
                        + $"перезапускаю упавшие задания раз в {every} мин, пока сборка не пройдёт. {buildUrl}",
                        $"branch {@base}: {why}. No fix task: I rerun the failed jobs "
                        + $"every {every} min until the build passes. {buildUrl}"));
                }
                else
                {
                    Emit(null, "base_fix", Lang.L(
                        $"ветка {@base}: сбой сети GitHub, перезапуск упавших заданий №{n}. {buildUrl}",
                        $"branch {@base}: GitHub network failure, rerun of the failed jobs #{n}. {buildUrl}"));
                }

                return;
            }

            if (Gh.RerunFailed(runId ?? 0))
            {
                var first = !JsonRead.Truthy(fix["rerun_at"]);
                fix["rerun_at"] = Iso();
                fix["rerun_attempt"] = attempt;

                // the count is per project: a new commit of the base and a PR do not reset it, and the limit stops the reruns
                CiInfraRecord.Bump(Store.Root, [.. (fix["infra_jobs"] as JsonArray ?? []).Select(JsonRead.Str)],
                    JsonRead.Str(JsonRead.Or(fix["url"], JsonRead.Or(r["url"], string.Empty))));
                if (first)
                {
                    var why = JsonRead.Str(fix["infra"]);
                    var url = JsonRead.Str(fix["url"]);
                    var wait = IntText(BaseInfraRerunWait);
                    Emit(null, "base_fix", Lang.L($"ветка {@base}: {why}. Задачу на починку не ставлю: "
                        + $"перезапускаю упавшие задания раз в {wait} мин, "
                        + $"пока сборка не пройдёт. Раннеры офлайн — поднимите их. {url}",
                        $"branch {@base}: {why}. No fix task: I rerun the failed jobs "
                        + $"every {wait} min until the build passes. If the "
                        + $"runners are offline, bring them back. {url}"));
                }
            }

            return;
        }

        if (dropped && !wanted)
        {
            return;
        }

        var limit = JsonRead.Int(JsonRead.Or(Cfg["base_fix_reruns"], 0)) ?? 0;
        var reruns = Count(fix, "reruns");
        if (!wanted && reruns < limit && JsonRead.Truthy(r["databaseId"]) && !SameNumber(fix["rerun_attempt"], attempt))
        {
            // what failed: before the rerun, since after it GitHub gives the log of the new attempt, still running
            var failed = FailedTests.Of(Gh.FailedLog(runId ?? 0));
            if (Gh.RerunFailed(runId ?? 0))
            {
                fix["reruns"] = reruns + 1;
                fix["rerun_at"] = Iso();
                fix["rerun_attempt"] = attempt;
                fix["failed"] = failed;
                var url = JsonRead.Str(fix["url"]);
                var auto = Goals.BaseFixMode(Cfg, Tasks) == "auto";
                var plural = failed.Length > 0 && char.IsDigit(failed[0]) ? "и" : string.Empty;
                Emit(null, "base_fix", Lang.L($"ветка {@base}: в сборке упал{plural} "
                    + $"{(failed.Length > 0 ? failed : "задания")} — перезапустил упавшие задания {url}: случайный сбой "
                    + "второй раз обычно проходит. Упадут снова — "
                    + (auto ? "поставлю задачу на починку" : "спрошу вас, что делать"),
                    $"branch {@base}: the build failed" + (failed.Length > 0 ? $" ({failed})" : string.Empty)
                    + $" — reran the failed jobs {url}: a random failure usually passes "
                    + "the second time. If they fail again, "
                    + (auto ? "I will add a task to fix it" : "I will ask you what to do")));
                return;
            }
        }

        if (Goals.BaseFixMode(Cfg, Tasks) == "ask" && !wanted)
        {
            // No task by itself: another task may already fix the branch, and the build may fail not because of the
            // code. It happened: a worker reran yesterday's build of the base branch, it failed because of a runner,
            // and the queue added a second fix of what the worker already fixed in its PR.
            if (!JsonRead.Truthy(fix["asked"]))
            {
                fix["asked"] = Iso();
                var rerun = JsonRead.Truthy(fix["reruns"]);
                var url = JsonRead.Str(fix["url"]);
                Emit(null, "base_red", Lang.L(
                    $"ветка {@base} красная" + (rerun ? " и после перезапуска сборки" : string.Empty) + ": ревью и мерж ждут. "
                    + "Решите в панели: поставить задачу на починку (aiflow fix-base) или продолжить ревью и мерж "
                    + $"(aiflow resume --red), если её уже чинит другая задача. Сборка: {url}",
                    $"branch {@base} is red" + (rerun ? " after the build rerun too" : string.Empty) + ": review and merge wait. "
                    + "Decide in the panel: add a task to fix it (aiflow fix-base) or continue review and merge "
                    + $"(aiflow resume --red) if another task already fixes it. Build: {url}"));
            }

            return;
        }

        fix.Remove("wanted");
        fix["task"] = EnqueueBaseFix(r, fix, wanted);
    }

    /// <summary>
    /// Adds a task that fixes the base branch. It has no plan: the worker starts at once, and the pause "the branch is
    /// red" does not stop it (<see cref="TaskStates.BlockingPauses"/>). While a goal works, the task belongs to it: its
    /// questions, paths and stops are handled without a person. The one that the user asked for stays an ordinary task.
    /// </summary>
    public string EnqueueBaseFix(JsonObject r, JsonObject fix, bool byUser = false)
    {
        var @base = BaseBranch;
        var sha = JsonRead.Str(JsonRead.Or(r["headSha"], string.Empty));
        var url = Get(r, "url");

        // the base is already being fixed: the user added a task ("base_fix": true) or an earlier fix-base is left.
        // It happened: "fix the CI" came 17 seconds before fix-base-<sha>, and two sessions fixed the same thing
        if (BusyBaseFix() is { } busy)
        {
            var id = JsonRead.Str(busy["id"]);
            Emit(busy, "base_fix", Lang.L($"ветка {@base} красная — её уже чинит задача {id}, новую не ставлю. "
                + $"Сборка: {url}",
                $"branch {@base} is red; the task {id} already fixes it, no new task. "
                + $"Build: {url}"));
            return id;
        }

        var tid = "fix-base-" + (HexSha().IsMatch(sha)
            ? Head(sha, 7).ToLowerInvariant()
            : Now().ToString("MMddHHmm", CultureInfo.InvariantCulture));
        var old = Store.Task(tid);
        if (old is not null && !TaskStates.Terminal.Contains(JsonRead.AsString(old["state"]) ?? string.Empty))
        {
            return tid; // the task for this commit is already there (queue.json lost the record of it)
        }

        if (old is not null)
        {
            // the former fix of this commit was cancelled, and the user asked for a new one: it gets its own number
            var n = Enumerable.Range(2, 98).First(i => Store.Task($"{tid}-{i}") is null);
            tid = $"{tid}-{n}";
        }

        var recent = ById.Values
            .Where(t => JsonRead.AsString(t["state"]) == "merged" && JsonRead.Truthy(t["pr"]))
            .OrderByDescending(t => JsonRead.AsString(JsonRead.Or(t["state_at"], null)) ?? string.Empty, StringComparer.Ordinal)
            .Take(3)
            .ToList();
        var log = JsonRead.Truthy(r["databaseId"]) ? Gh.FailedLog(JsonRead.Int(r["databaseId"]) ?? 0) : string.Empty;
        var head = Head(sha, 7);
        var title = Lang.L($"Починить {@base}: CI красный на {(head.Length > 0 ? head : "последнем коммите")}",
            $"Fix {@base}: CI red on {(head.Length > 0 ? head : "the last commit")}");
        var t = TaskIntake.NormalizeTask(new JsonObject
        {
            ["id"] = tid,
            ["title"] = title,
            ["text"] = Prompts.Prompts.BaseFixText(@base, r, log, recent, Count(fix, "reruns")),
        }, _clock);
        t["direct"] = true;
        t["complexity"] = "complex";
        t["base_fix"] = true;
        if (!byUser && Goals.Active(Tasks) is { } goal)
        {
            t["goal"] = JsonRead.Str(goal["id"]);
            t["goal_round"] = Goals.RoundOfNewTask(goal);
            goal["goal_base_fixes"] = Count(goal, "goal_base_fixes") + 1;
            Store.SaveTask(goal);
        }

        Store.SaveTask(t);
        Store.Log(tid, new JsonObject { ["created"] = "base_fix", ["run"] = r["url"]?.DeepClone() });
        ById[tid] = t;
        Tasks.Add(t);
        var rerun = JsonRead.Truthy(fix["reruns"]);
        Emit(t, "base_fix", Lang.L($"{tid}: ветка {@base} красная" + (rerun ? " и после перезапуска сборки" : string.Empty)
            + $" — поставил задачу на починку. Сборка: {url}",
            $"{tid}: branch {@base} is red" + (rerun ? " after the build rerun too" : string.Empty)
            + $" — added a task to fix it. Build: {url}"));
        return tid;
    }

    // a task already fixes the build. A cancelled one does not count; a finished one does not count when the user asked
    // for a new one
    private bool FixTaskBusy(JsonObject fix)
    {
        if (!JsonRead.Truthy(fix["task"]))
        {
            return false;
        }

        var state = ById.GetValueOrDefault(JsonRead.Str(fix["task"])) is { } task ? JsonRead.AsString(task["state"]) : null;
        return state != "cancelled" && !(JsonRead.Truthy(fix["wanted"]) && state is not null && TaskStates.Terminal.Contains(state));
    }

    // why the build failed: a runner, the network or the code. Read once per attempt: each attempt has its own cause, a
    // runner could fail on the rerun, or come back and the code fail. infra: the text for a human, infra_jobs: the
    // names of the jobs
    private void ReadBaseInfra(JsonObject r, JsonObject fix)
    {
        var attempt = JsonRead.Int(JsonRead.Or(r["attempt"], 1)) ?? 1;

        // a record of an earlier version has no infra_kind: it is read once more, whatever infra_attempt says
        if (!JsonRead.Truthy(r["databaseId"]) || (SameNumber(fix["infra_attempt"], attempt) && fix.ContainsKey("infra_kind")))
        {
            return;
        }

        var runId = JsonRead.Int(r["databaseId"]) ?? 0;
        var found = Gh.InfraFailure(runId);
        var infra = found is { Kind.Length: > 0 } ? found : null;
        fix["infra"] = infra?.Text ?? string.Empty;
        fix["infra_kind"] = infra?.Kind ?? string.Empty;
        fix["infra_jobs"] = new JsonArray([.. (infra?.Jobs ?? []).Select(j => JsonValue.Create(j))]);
        if (found?.LogMissing == true)
        {
            fix.Remove("infra_attempt"); // the log was not there: the next check reads it again
        }
        else
        {
            fix["infra_attempt"] = attempt;
        }
    }

    // the pause integration_red stands
    private bool RedHolds() => (JsonRead.Or(Q["pauses"], null) as JsonObject)?.ContainsKey("integration_red") ?? false;

    // a task that fixes the base branch and is not finished
    private JsonObject? BusyBaseFix() =>
        Tasks.FirstOrDefault(t => JsonRead.Truthy(t["base_fix"])
            && !TaskStates.Terminal.Contains(JsonRead.AsString(t["state"]) ?? string.Empty));

    // the whole text is a commit hash: seven hex digits or more
    [GeneratedRegex(@"\A[0-9a-fA-F]{7,}\z")]
    private static partial Regex HexSha();
}
