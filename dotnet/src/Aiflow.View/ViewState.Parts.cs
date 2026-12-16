using System.Globalization;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;

namespace Aiflow.View;

/// <summary>The parts of a task row of the panel state (the helpers of <c>build_state</c> in <c>aiflow_view.py</c>).</summary>
public static partial class ViewState
{
    /// <summary>
    /// <c>WHY_BY_STATE</c>: the state of a task when its session was woken → why it was woken; records of versions before
    /// 0.2.210 have no <c>why</c>.
    /// </summary>
    public static IReadOnlyDictionary<string, string> WhyByState { get; } = new Dictionary<string, string>
    {
        ["in_review"] = "review_fix",
        ["ready"] = "review",
        ["plan_check"] = "plan_check",
        ["plan_review"] = "plan_comments",
    };

    /// <summary><c>limit_text</c>: the line of a task whose session stopped at the usage limit.</summary>
    public static string LimitText(JsonObject q, TimeProvider? clock = null)
    {
        var until = Time.ParseIso(Text(Obj(Obj(q["pauses"])?["rate_limit"])?["until"]));
        if (until is { } u)
        {
            var at = TimeZoneInfo.ConvertTime(u, (clock ?? TimeProvider.System).LocalTimeZone)
                .ToString("HH:mm", CultureInfo.InvariantCulture);
            return Lang.L($"остановилась на лимите использования — продолжит сама в {at}",
                $"stopped at the usage limit — resumes on its own at {at}");
        }

        return Lang.L("остановилась на лимите использования — продолжит сама после сброса",
            "stopped at the usage limit — resumes on its own after the reset");
    }

    /// <summary>
    /// <c>review_activity</c>: what the review of the task is busy with: waiting for CI, the opencode reviewer, the merge
    /// or the worker. <c>aiflow review</c> writes its phase (<c>.aiflow/&lt;id&gt;/phase.json</c>) while it works.
    /// </summary>
    public static string? ReviewActivity(Store store, JsonObject t, string? sessionState, long maxRounds, TimeProvider? clock = null)
    {
        var st = Py.AsString(t["state"]);
        var ci = Ci.CiText(Obj(t["ci"]));
        var ciTail = ci.Length > 0 ? $"; CI: {ci}" : string.Empty;
        if (st == "ready")
        {
            var wait = t["review_wait"];
            return (Py.Truthy(wait)
                ? Lang.L($"ждёт ревью {Py.Str(wait)}: общие файлы", $"waits for review {Py.Str(wait)}: shared files")
                : Lang.L("в очереди на ревью", "queued for review")) + ciTail;
        }

        if (st != "in_review")
        {
            return null;
        }

        var id = Py.Str(t["id"]);
        var ph = Phase(store, id);
        if (ph.Count > 0 && ProcessInfo.OwnerAlive(ph) != 0)
        {
            var mins = (long)Time.AgeMinutes(Text(Py.Or(ph["since"], ph["at"])), clock);
            var took = mins >= 1 ? Lang.L($" ({mins} мин)", $" ({mins} min)") : string.Empty;
            switch (Py.AsString(ph["phase"]))
            {
                case "ci_appear":
                    return Lang.L("ждёт, пока GitHub запустит CI", "waiting for GitHub to start CI") + took;
                case "ci":
                    return (Py.Truthy(ph["reviewed"])
                        ? Lang.L("ревьюер ответил, ждёт CI", "reviewer answered, waiting for CI")
                        : Lang.L("ждёт CI", "waiting for CI")) + (ci.Length > 0 ? $": {ci}" : string.Empty) + took;
                case "reviewer":
                    var more = PhaseProgress(ph);
                    var rnd = $"{Py.Str(Py.Or(ph["round"], "?"))}/{maxRounds}";
                    return Lang.L($"ревьюер opencode, раунд {rnd}", $"opencode reviewer, round {rnd}")
                        + (more.Count > 0 ? ": " + string.Join(", ", more) : string.Empty) + took + ciTail;
                case "merge":
                    return Lang.L("мерж", "merging") + took;
            }
        }

        if (Py.Truthy(t["approved_sha"]))
        {
            return Lang.L("одобрен, ждёт мержа", "approved, waiting for merge") + ciTail;
        }

        if (Py.Truthy(t["auto_review"]))
        {
            return Lang.L("aiflow запускает ревью", "aiflow is starting the review");
        }

        if (sessionState == "working")
        {
            var rv = Obj(store.Review(id)) ?? [];
            if (Py.AsString(rv["status"]) == "ci_failed")
            {
                var failed = Py.Truthy(rv["failed"])
                    ? ": " + string.Join(", ", (rv["failed"] as JsonArray ?? []).Select(Py.Str))
                    : string.Empty;
                return Lang.L($"CI упал{failed} — исполнитель чинит", $"CI failed{failed} — the worker is fixing it");
            }

            if (Py.AsString(rv["status"]) == "changes_requested")
            {
                var rnd = $"{Py.Str(Py.Or(rv["round"], "?"))}/{maxRounds}";
                return Lang.L($"исполнитель правит замечания ревьюера (раунд {rnd})",
                    $"the worker is addressing review comments (round {rnd})");
            }

            return Lang.L("исполнитель: слияние с базой, тесты или правки", "worker: merging the base branch, tests or fixes");
        }

        return null;
    }

    /// <summary><c>goal_view</c>: the goal in the panel: its round, the rounds in all, the tasks of the round and their state.</summary>
    public static JsonObject GoalView(JsonObject t, IReadOnlyList<JsonObject> tasks, JsonObject cfg)
    {
        var n = Count(t["goal_round"]);
        var id = Py.Str(t["id"]);
        var mine = tasks.Where(c => Py.AsString(c["goal"]) == id).ToList();
        var current = mine.Where(c => Count(c["goal_round"]) == n).ToList();
        var done = mine.Count(c => Py.AsString(c["state"]) is "merged" or "done");
        var top = Goals.Rounds(t, cfg);
        var text = string.Empty;
        var st = Py.AsString(t["state"]);
        if (st == "goal_waiting")
        {
            var left = string.Join(", ", current.Where(c => !IsIn(c["state"], TaskStates.Terminal)).Select(c => Py.Str(c["id"])));
            text = Lang.L($"круг {n} из {top}: идут {(left.Length > 0 ? left : "—")}",
                $"round {n} of {top}: running {(left.Length > 0 ? left : "-")}");
        }
        else if (st == "goal_working")
        {
            text = n != 0
                ? Lang.L($"круг {n} закончен — сессия цели решает, что дальше", $"round {n} finished: the goal session decides what is next")
                : Lang.L("сессия цели изучает проект и ставит первый круг", "the goal session studies the project and queues the first round");
        }

        var log = new JsonArray();
        foreach (var x in Py.Last(Items(t["goal_log"]).ToList(), 20))
        {
            var e = x as JsonObject ?? [];
            log.Add(new JsonObject
            {
                ["round"] = C(e["round"]),
                ["summary"] = C(e["summary"]),
                ["tasks"] = C(Py.Or(e["tasks"], new JsonArray())),
            });
        }

        return new JsonObject
        {
            ["round"] = n,
            ["max"] = top,
            ["tasks"] = mine.Count,
            ["finished"] = done,
            ["text"] = text,
            ["log"] = log,
        };
    }

    /// <summary><c>after_merge_cmds</c>: the commands of the <c>after_merge</c> setting, without empty ones.</summary>
    public static List<string> AfterMergeCmds(JsonObject cfg) =>
        [.. Items(cfg["after_merge"]).Select(Py.Str).Where(c => c.Trim().Length > 0)];

    /// <summary>
    /// <c>scripts_pending</c>: a merged task whose <c>after_merge</c> commands have not passed yet: on the board it stays
    /// on the "Merge" step.
    /// </summary>
    public static bool ScriptsPending(JsonObject t, JsonObject cfg)
    {
        var am = Obj(t["after_merge"]);
        return Py.AsString(t["state"]) == "merged" && am is not null && am["scripts"] is JsonArray
            && AfterMergeCmds(cfg).Count > 0 && Py.AsString(am["status"]) != "done";
    }

    /// <summary>
    /// <c>step_scripts</c>: the scripts of the task's steps with their state: now only <c>after_merge</c> of a merged
    /// task. A result whose command differs from the one configured at its place shows as waiting; a record without the
    /// list <c>scripts</c> (an earlier version) is not tracked. <c>log</c>: the output file of the command exists
    /// (<c>runs/&lt;id&gt;/after_merge/&lt;i&gt;.log</c>).
    /// </summary>
    public static List<JsonObject> StepScripts(JsonObject t, JsonObject cfg, string? runsDir = null)
    {
        var am = Obj(t["after_merge"]);
        var cmds = AfterMergeCmds(cfg);
        if (Py.AsString(t["state"]) != "merged" || am is null || cmds.Count == 0 || am["scripts"] is not JsonArray stored)
        {
            return [];
        }

        var st = am["status"];
        var whole = Py.AsString(st) switch
        {
            "done" => "ok",
            "failed" or "lost" => "fail",
            _ => Py.Truthy(am["at"]) ? "run" : "wait",
        };
        var rows = new JsonArray();
        for (var i = 0; i < cmds.Count; i++)
        {
            var s = i < stored.Count && stored[i] is JsonObject o && Py.AsString(o["cmd"]) == cmds[i] ? o : null;
            var status = Text(s?["status"]) ?? "wait";
            if (status == "run" && Py.AsString(st) is "failed" or "lost")
            {
                status = "fail";
            }

            status = status == "run" && !Py.Truthy(st) ? "run" : s is not null ? status : "wait";
            rows.Add(new JsonObject
            {
                ["cmd"] = cmds[i],
                ["status"] = status,
                ["code"] = C(s?["code"]),
                ["at"] = C(s?["at"]),
                ["started"] = C(s?["started"]),
                ["log"] = s is not null && status != "wait" && runsDir is not null
                    && File.Exists(Path.Combine(runsDir, Py.Str(t["id"]), "after_merge", $"{i}.log")),
            });
        }

        return
        [
            new JsonObject
            {
                ["hook"] = "after_merge",
                ["step"] = TaskStates.Station["merged"],
                ["status"] = whole,
                ["busy"] = !Py.Truthy(st),
                ["scripts"] = rows,
            },
        ];
    }

    /// <summary>
    /// <c>board_position</c>: the board step of the task and the steps it skipped. A finished task stands on the last
    /// step "Done"; the panel draws the steps it did not go through pale. A question or a discussion without a PR goes
    /// "plan → done": the steps between them are pale in advance.
    /// </summary>
    public static (int? Stage, List<int> Skipped) BoardPosition(JsonObject t, bool hasPr, bool scriptsPending = false, bool merging = false)
    {
        var st = State(t);
        var station = TaskStates.Station;
        var final = station["done"];
        var visited = TaskStates.VisitedStations(t);
        var route = Py.AsString(t["route"]);
        if (route == "self" || Py.Truthy(t["self_executed"]))
        {
            visited.Add(station["in_progress"]); // the planner did it itself: the state was planning, the step is the work
        }

        int? stage;
        if (st == "merged" && scriptsPending)
        {
            stage = station["merged"];
        }
        else if (st is "merged" or "done" or "answered")
        {
            stage = final;
        }
        else if (st == "planning" && route == "self")
        {
            stage = station["in_progress"];
        }
        else if (st == "in_review" && (merging || Py.Truthy(t["awaiting_merge"])))
        {
            stage = station["merged"];
        }
        else if (st is not null && station.TryGetValue(st, out var at))
        {
            stage = at;
        }
        else
        {
            // needs a person, cancelled: the step where the task stopped
            stage = null;
            foreach (var h in Items(t["history"]).Reverse())
            {
                if (Py.AsString((h as JsonObject)?["from"]) is { } from && station.TryGetValue(from, out var s))
                {
                    stage = s;
                    break;
                }
            }
        }

        if (stage is not { } step)
        {
            return (null, []);
        }

        if (step != final)
        {
            visited.Add(step);
        }

        var skipped = Enumerable.Range(1, Math.Max(0, step - 1)).Where(i => !visited.Contains(i)).ToList();
        if (Py.AsString(t["kind"]) is { } kind && TaskStates.TalkKinds.Contains(kind) && !hasPr && step != final)
        {
            for (var i = Math.Max(step, station["planning"]) + 1; i < final; i++)
            {
                if (!skipped.Contains(i))
                {
                    skipped.Add(i);
                }
            }
        }

        return (step, skipped);
    }

    /// <summary><c>plan_check_activity</c>: what the plan review is busy with, the line under the task title in the panel.</summary>
    public static string PlanCheckActivity(JsonObject t, Store? store = null, TimeProvider? clock = null)
    {
        var pc = Obj(t["plan_check"]) ?? [];
        var phase = Text(pc["phase"]) ?? string.Empty;
        if (phase == "reviewing" && store is not null)
        {
            // a plan review runs for tens of minutes: without steps and minutes it looks stuck in the panel
            var ph = Phase(store, Py.Str(t["id"]));
            var more = PhaseProgress(ph);
            var mins = (long)Time.AgeMinutes(Text(Py.Or(ph["since"], pc["started_at"])), clock);
            if (Py.AsString(ph["phase"]) == "plan_reviewer" && more.Count > 0)
            {
                var took = mins >= 1 ? Lang.L($" ({mins} мин)", $" ({mins} min)") : string.Empty;
                return Lang.L("ревьюер проверяет план: ", "the reviewer is checking the plan: ") + string.Join(", ", more) + took
                    + Lang.L("; одобрение — после ревью", "; approval after the review");
            }
        }

        if (phase == "reviewing")
        {
            return Lang.L("ревьюер проверяет план, одобрение — после ревью", "the reviewer is checking the plan, approval after the review");
        }

        if (phase == "answering")
        {
            var n = Py.Str(Py.Or(pc["findings"], 0));
            return Lang.L($"планировщик отвечает на замечания ревьюера ({n})", $"the planner is answering the reviewer's comments ({n})");
        }

        return Lang.L("план ждёт ревьюера, одобрение — после ревью", "the plan waits for the reviewer, approval after the review");
    }

    /// <summary>
    /// <c>reviewer_session</c>: the opencode reviewer session the "Reviewer" link opens: <c>{session, dir}</c>. While a
    /// review runs, the current one (from <c>phase.json</c>): a run gets into <c>reviewer.json</c> only when it ends.
    /// </summary>
    public static JsonObject? ReviewerSession(Store store, string tid)
    {
        var ph = Phase(store, tid);
        if (Py.Truthy(ph["session"]) && ProcessInfo.OwnerAlive(ph) != 0)
        {
            var wt = Path.Combine(store.Root, ".claude", "worktrees", tid); // the reviewer works in the task's worktree
            return new JsonObject { ["session"] = C(ph["session"]), ["dir"] = Directory.Exists(wt) ? wt : store.Root };
        }

        var run = Usage.ReviewerRuns(store, tid).LastOrDefault(r => Py.Truthy(r["session"]));
        return run is null ? null : new JsonObject { ["session"] = C(run["session"]), ["dir"] = C(run["dir"]) };
    }

    /// <summary><c>wake_reasons</c>: why the queue woke a session (<c>why</c> of the session record), for the session list.</summary>
    public static Dictionary<string, string> WakeReasons() => new()
    {
        ["review"] = Lang.L("ревью", "review"),
        ["review_fix"] = Lang.L("правки по ревью", "review fixes"),
        ["ci"] = Lang.L("чинит CI", "CI fix"),
        ["conflict"] = Lang.L("конфликт с базовой веткой", "merge conflict"),
        ["plan_check"] = Lang.L("ответ на ревью плана", "answers the plan review"),
        ["plan_comments"] = Lang.L("правки плана по комментариям", "plan comments"),
        ["amend"] = Lang.L("дополнение", "amendment"),
        ["resume"] = Lang.L("возобновление", "resumed"),
        ["nudge"] = Lang.L("напоминание об отчёте", "report reminder"),
        ["report"] = Lang.L("отчёт не принят", "report rejected"),
        ["paths"] = Lang.L("разрешены пути", "paths allowed"),
    };

    /// <summary>
    /// <c>session_purpose</c>: the label of a session in the list: why it was woken. The first session of a role has
    /// none.
    /// </summary>
    public static string? SessionPurpose(JsonObject t, int n, JsonObject e)
    {
        var why = Py.Truthy(e["why"]) ? Py.Str(e["why"]) : null;
        if (why is null && n > 1)
        {
            var at = Time.ParseIso(Text(e["started_at"]));
            string? state = null;
            foreach (var h in Items(t["history"]).OfType<JsonObject>())
            {
                var ha = Time.ParseIso(Text(h["at"]));
                if (at is not null && ha is not null && ha <= at.Value.AddSeconds(5) && Py.Truthy(h["to"]))
                {
                    state = Py.Str(h["to"]); // the state it was woken in (5 s for writing the transition after the wake)
                }
            }

            why = WhyByState.GetValueOrDefault(state ?? string.Empty);
        }

        return why is not null && WakeReasons().TryGetValue(why, out var text) ? text : null;
    }

    /// <summary>
    /// <c>reviewer_sessions</c>: the opencode reviewer sessions in the task's session list. One session runs several
    /// rounds, so runs are gathered by session; the running one (<c>phase.json</c>) is not in <c>reviewer.json</c> yet.
    /// </summary>
    public static List<JsonObject> ReviewerSessions(Store store, string tid)
    {
        var output = new OrderedDictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var run in Usage.ReviewerRuns(store, tid))
        {
            if (!Py.Truthy(run["session"]))
            {
                continue;
            }

            var sid = Py.Str(run["session"]);
            if (!output.TryGetValue(sid, out var s))
            {
                var model = (Text(run["model"]) ?? string.Empty).Split('/')[^1];
                s = new JsonObject
                {
                    ["role"] = "reviewer",
                    ["id"] = sid,
                    ["started_at"] = C(run["at"]),
                    ["model"] = model.Length > 0 ? model : null,
                    ["purpose"] = PlanOrCode(run["kind"]),
                    ["rounds"] = 0,
                };
                output[sid] = s;
            }

            s["rounds"] = (Py.Int(s["rounds"]) ?? 0) + 1;
        }

        var ph = Phase(store, tid);
        if (Py.Truthy(ph["session"]) && ProcessInfo.OwnerAlive(ph) != 0)
        {
            var sid = Py.Str(ph["session"]);
            if (!output.TryGetValue(sid, out var s))
            {
                s = new JsonObject
                {
                    ["role"] = "reviewer",
                    ["id"] = sid,
                    ["started_at"] = C(ph["at"]),
                    ["model"] = null,
                    ["rounds"] = 0,
                    ["purpose"] = PlanOrCode(ph["kind"]),
                };
                output[sid] = s;
            }

            s["state"] = "working";
        }

        var n = 0;
        foreach (var (_, s) in output)
        {
            s["n"] = ++n;
        }

        return [.. output.Values];
    }

    /// <summary><c>phase_progress</c>: what the reviewer does now, its steps and tokens: parts of the activity line.</summary>
    public static List<string> PhaseProgress(JsonObject ph)
    {
        var more = new List<string>();
        if (Py.Truthy(ph["doing"]))
        {
            more.Add(Py.Str(ph["doing"]));
        }

        if (Py.Truthy(ph["steps"]))
        {
            var steps = Py.Str(ph["steps"]);
            more.Add(Lang.L($"шаг {steps}", $"step {steps}"));
        }

        if (Py.Truthy(ph["tokens"]))
        {
            var tokens = Formats.Tokens(Py.Int(ph["tokens"]) ?? 0);
            more.Add(Lang.L($"{tokens} токенов", $"{tokens} tokens"));
        }

        return more;
    }

    /// <summary><c>base_fix_note</c>: what aiflow does with a red base branch, or what a person does when it does not fix it.</summary>
    public static string BaseFixNote(JsonObject q, JsonObject? cfg, IReadOnlyDictionary<string, JsonObject>? byId, TimeProvider? clock = null)
    {
        var byHand = Lang.L("почините ветку или перезапустите упавшую сборку", "fix the branch or rerun the failed build");
        var mode = TaskStates.BaseFixMode(cfg);
        var fix = Obj(q["base_fix"]) ?? [];
        if (mode == "off" && !Py.Truthy(fix["wanted"]) && !Py.Truthy(fix["task"]))
        {
            return byHand;
        }

        var decide = Lang.L("решите: поставить задачу на починку или продолжить ревью и мерж, если ветку уже чинит другая задача",
            "decide: add a task to fix it, or continue review and merge if another task already fixes the branch");
        if (Py.Truthy(fix["infra"]))
        {
            var infra = Py.Str(fix["infra"]);
            var at = Py.Truthy(fix["rerun_at"]) ? Formats.When(Py.Str(fix["rerun_at"]), clock) : string.Empty;
            return Lang.L($"{infra}; aiflow перезапускает упавшие задания сам" + (at.Length > 0 ? $" (последний раз в {at})" : string.Empty)
                    + ", задачу на починку не ставит. Если раннеры офлайн — поднимите их",
                $"{infra}; aiflow reruns the failed jobs itself" + (at.Length > 0 ? $" (last at {at})" : string.Empty)
                    + " and queues no fix task. If the runners are offline, bring them back");
        }

        if (Py.Truthy(fix["task"]))
        {
            var task = Py.Str(fix["task"]);
            var state = byId?.GetValueOrDefault(task)?["state"];
            if (IsIn(state, TaskStates.Terminal))
            {
                return Lang.L($"задача {task} закончилась, а ветка всё ещё красная — {decide}",
                    $"task {task} has ended, but the branch is still red — {decide}");
            }

            return Py.AsString(state) == "needs_human"
                ? Lang.L($"чинит задача {task}, и ей нужны вы", $"task {task} is fixing it and needs you")
                : Lang.L($"чинит задача {task}", $"task {task} is fixing it");
        }

        if (Py.Truthy(fix["wanted"]))
        {
            return Lang.L("задача на починку будет поставлена на ближайшем проходе очереди",
                "the task to fix it is added on the next queue pass");
        }

        if (Py.Truthy(fix["asked"]))
        {
            return Lang.L($"сборка упала и после перезапуска — {decide}", $"the build failed after the rerun too — {decide}");
        }

        var then = mode == "auto"
            ? Lang.L("поставит задачу на починку", "it queues a task to fix them")
            : Lang.L("спросит вас, что делать", "it asks you what to do");
        if (Py.Truthy(fix["reruns"]))
        {
            var failed = Text(fix["failed"]) ?? string.Empty;
            var at = Py.Truthy(fix["rerun_at"]) ? Formats.When(Py.Str(fix["rerun_at"]), clock) : string.Empty;
            if (Lang.Current == "en")
            {
                var whatEn = failed.Length > 0 ? $"{failed} failed, " : string.Empty;
                return $"{whatEn}aiflow reran the failed build jobs{(at.Length > 0 ? " at " + at : string.Empty)} and waits for the result; "
                    + $"if they fail again, {then}";
            }

            var what = failed.Length > 0 ? $"упал{(char.IsDigit(failed[0]) ? "и" : string.Empty)} {failed}, " : string.Empty;
            return $"{what}aiflow перезапустил упавшие задания сборки{(at.Length > 0 ? " в " + at : string.Empty)}"
                + $" и ждёт их итога; упадут снова — {then}";
        }

        return mode == "auto"
            ? Lang.L("aiflow чинит сам: перезапускает упавшие задания сборки, а если они падают снова — ставит задачу на починку",
                "aiflow fixes it on its own: it reruns the failed build jobs, and if they fail again, it queues a task to fix them")
            : Lang.L("aiflow перезапускает упавшие задания сборки, а если они падают снова — спросит вас, что делать",
                "aiflow reruns the failed build jobs, and if they fail again, it asks you what to do");
    }

    /// <summary>
    /// <c>paused_state</c>: the queue pause for the panel. <c>kept</c>: the reasons the "Resume queue" button does not
    /// lift (no base branch), each with what lifts it.
    /// </summary>
    public static JsonObject? PausedState(JsonObject q)
    {
        if (!Py.Truthy(q["paused"]))
        {
            return null;
        }

        var output = q["paused"] is JsonObject paused ? (JsonObject)paused.DeepClone() : [];
        var pauses = Obj(q["pauses"]);
        var lifts = Lang.L("пауза снимется сама", "the pause lifts on its own");
        var queue = TaskStates.QueuePauses(pauses);
        var kept = new JsonArray();
        foreach (var r in TaskStates.KeptPauses(pauses).Where(queue.Contains))
        {
            kept.Add(new JsonObject { ["reason"] = r, ["lifts"] = TaskStates.PauseLifts.TryGetValue(r, out var l) ? l : lifts });
        }

        output["kept"] = kept;
        return output;
    }

    /// <summary>
    /// <c>review_hold_state</c>: review and merge wait while the queue works (a red base branch): what lets them go,
    /// what aiflow already does and the address of the failed build when it is known.
    /// </summary>
    public static JsonObject? ReviewHoldState(JsonObject q, JsonObject? cfg = null, IReadOnlyDictionary<string, JsonObject>? byId = null,
        TimeProvider? clock = null)
    {
        if (Obj(q["review_hold"]) is not { } hold)
        {
            return null;
        }

        var note = Text(hold["note"]) ?? string.Empty;
        var fix = Obj(q["base_fix"]) ?? [];
        var reasons = Items(hold["reasons"]).Select(Py.Str).ToList();
        var reasonsNode = new JsonArray([.. reasons.Select(r => (JsonNode?)r)]);
        if (!reasons.Contains("integration_red"))
        {
            // only failed runners hold it: the panel needs its own title
            return new JsonObject
            {
                ["reasons"] = reasonsNode,
                ["at"] = C(hold["at"]),
                ["rerun"] = false,
                ["url"] = string.Empty,
                ["title"] = reasons.Count > 0 ? (TaskStates.PauseNames.TryGetValue(reasons[0], out var name) ? name : reasons[0]) : string.Empty,
                ["lifts"] = string.Join("; ", reasons.Select(r => TaskStates.PauseLifts.TryGetValue(r, out var l) ? l : string.Empty)),
            };
        }

        var task = Py.Truthy(fix["task"]) ? Py.Str(fix["task"]) : null;
        return new JsonObject
        {
            ["reasons"] = reasonsNode,
            ["at"] = C(hold["at"]),
            ["rerun"] = Py.Truthy(fix["reruns"]) && task is null && !Py.Truthy(fix["asked"]) && !Py.Truthy(fix["wanted"])
                && TaskStates.BaseFixMode(cfg) != "off",
            ["ask"] = Py.Truthy(fix["asked"]) && task is null && !Py.Truthy(fix["wanted"]),
            ["can_fix"] = !Py.Truthy(fix["wanted"])
                && (task is null || IsIn(byId?.GetValueOrDefault(task)?["state"], TaskStates.Terminal)),
            ["lifts"] = TaskStates.PauseLifts["integration_red"] + ": " + BaseFixNote(q, cfg, byId, clock),
            ["url"] = note.StartsWith("http", StringComparison.Ordinal) ? note : string.Empty,
        };
    }

    /// <summary><c>hold_text</c>: the line of a paused task: why, and what to do so that it goes on.</summary>
    public static string HoldText(JsonObject t)
    {
        var h = Obj(t["hold"]) ?? [];
        var reason = Py.Truthy(h["reason"]) ? $" ({Py.Str(h["reason"])})" : string.Empty;
        return Lang.L($"на паузе{reason}: очередь её не двигает, идущий ход сессии доработает — нажмите «Продолжить»",
            $"paused{reason}: the queue does not move it, a running session turn finishes — press “Resume”");
    }

    /// <summary>
    /// <c>last_activity</c>: when work last went on in an unfinished task: its session wrote to its transcript or the
    /// review updated its phase. Null: nobody works now.
    /// </summary>
    public static string? LastActivity(Store store, JsonObject t, string? sessionState, TimeProvider? clock = null)
    {
        if (IsIn(t["state"], TaskStates.Terminal))
        {
            return null;
        }

        var marks = new List<string?>();
        if (sessionState == "working")
        {
            foreach (var role in (string[])["worker", "planner"])
            {
                var list = Items(Obj(t["sessions"])?[role]).ToList();
                if (list.Count > 0)
                {
                    marks.Add(Transcripts.WrittenAt(Text((list[^1] as JsonObject)?["session_id"]), clock));
                    break;
                }
            }
        }

        var ph = Phase(store, Py.Str(t["id"]));
        if (ph.Count > 0 && ProcessInfo.OwnerAlive(ph) != 0)
        {
            marks.Add(Text(ph["at"]));
        }

        return Latest(marks);
    }

    /// <summary><c>task_updated_at</c>: when something last happened to the task: a stage change, a session wake, an amendment.</summary>
    public static string? TaskUpdatedAt(JsonObject t)
    {
        var marks = new List<string?> { Text(t["created_at"]), Text(t["state_at"]) };
        marks.AddRange(Items(t["history"]).Select(h => Text((h as JsonObject)?["at"])));
        marks.AddRange(Items(t["amendments"]).Select(a => Text((a as JsonObject)?["at"])));
        return Latest(marks);
    }

    // max((parse_iso(m), m) for m in marks if parse_iso(m)): the latest time, a tie by the text
    private static string? Latest(IEnumerable<string?> marks)
    {
        DateTimeOffset? best = null;
        string? output = null;
        foreach (var m in marks)
        {
            if (Time.ParseIso(m) is not { } d)
            {
                continue;
            }

            if (best is null || d > best || (d == best && string.CompareOrdinal(m, output) > 0))
            {
                best = d;
                output = m;
            }
        }

        return output;
    }

    private static string PlanOrCode(JsonNode? kind) =>
        Py.AsString(kind) == "plan" ? Lang.L("план", "plan") : Lang.L("код", "code");

    /// <summary>
    /// The review process of the task is merging the PR right now (live <c>phase.json</c> with the phase <c>merge</c>):
    /// <c>awaiting_merge</c> is not set yet, the merge goes straight to <c>merged</c>.
    /// </summary>
    public static bool IsMerging(Store store, JsonObject t)
    {
        if (State(t) != "in_review")
        {
            return false;
        }

        var ph = Phase(store, Py.Str(t["id"]));
        return ph.Count > 0 && Py.AsString(ph["phase"]) == "merge" && ProcessInfo.OwnerAlive(ph) != 0;
    }

    // phase.json of the task: {} when there is none
    private static JsonObject Phase(Store store, string tid) =>
        Obj(PyJson.Read(Path.Combine(store.Runs, tid, "phase.json"))) ?? [];

    // t.get("state", "new")
    private static string? State(JsonObject t) => t.TryGetPropertyValue("state", out var st) ? Py.AsString(st) : "new";

    // x or {}: a dictionary, or null for an empty or missing one
    private static JsonObject? Obj(JsonNode? node) => Py.Or(node, null) as JsonObject;

    // the items of a list; a value that is not a list is no items
    private static IEnumerable<JsonNode?> Items(JsonNode? node) => Py.Or(node, null) as JsonArray ?? [];

    // str(x) of a set value, null for a missing one: the text parse_iso and age_minutes get
    private static string? Text(JsonNode? node) => Py.Truthy(node) ? Py.Str(node) : null;

    private static JsonNode? C(JsonNode? node) => node?.DeepClone();

    private static bool IsIn(JsonNode? state, IReadOnlySet<string> states) => Py.AsString(state) is { } s && states.Contains(s);

    // int(x or 0)
    private static long Count(JsonNode? node) => Formats.Count(node);
}
