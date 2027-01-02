using System.Globalization;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;
using P = Aiflow.Queue.Prompts.Prompts;

namespace Aiflow.Queue.Dispatch;

/// <summary>The stages new, planning and in_progress, and the start of a task without a plan.</summary>
public partial class Dispatcher
{
    /// <summary>A task in the queue: a dependency that was cancelled will not complete by itself: say so.</summary>
    public void AdvNew(JsonObject t) => DepsBroken(t);

    /// <summary>The planner's reports and the state of its session.</summary>
    public void AdvPlanning(JsonObject t)
    {
        var id = JsonRead.Str(t["id"]);
        if (DepsBroken(t))
        {
            return; // the planner started at the review of a dependency, and the dependency was cancelled or not published
        }

        var rep = NewReport(t, "planner");
        if (rep is not null)
        {
            var st = JsonRead.AsString(rep["status"]);
            var rid = JsonRead.Str(rep["rid"]);
            var summary = JsonRead.AsString(JsonRead.Or(rep["summary"], null)) ?? string.Empty;
            if (st == "session" && !JsonRead.Truthy(t["pr"]))
            {
                ToSession(t, rep);
                return;
            }

            if (st == "design")
            {
                ToDesign(t, rep);
                return;
            }

            if (st is "self_execute" or "ready_for_review" && RefuseSelfWork(t, rep))
            {
                return; // the planner started at the review of a dependency: the work waits for its merge
            }

            if (st == "self_execute")
            {
                // the planner assessed the task as simple and does it itself: this is work, not planning. The stage
                // stays (the result comes as ready_for_review or done), but the panel shows it as the implementation.
                t["route"] = "self";
                t["complexity"] = "simple";
                var note = HumanCodes.ShortReason(summary, 160);
                t["route_note"] = note;
                EarlyPr(t, rep);
                Emit(t, "self_start", Lang.L($"{id}: простая — планировщик делает сам", $"{id}: simple — the planner does it itself")
                    + (note.Length > 0 ? $": {note}" : string.Empty), key: $"selfstart:{rid}");
                return;
            }

            if (st == "delegate")
            {
                // trivial: a light task, the worker on the cheapest model (worker_model.trivial)
                var trivial = JsonRead.AsString(rep["complexity"]) == "trivial";
                t["complexity"] = trivial ? "trivial" : "simple";
                t["direct"] = true;
                t["brief"] = JsonRead.Or(rep["details"], JsonRead.Or(rep["summary"], JsonValue.Create(string.Empty)))?.DeepClone();
                Emit(t, "delegated", Lang.L($"{id}: {(trivial ? "лёгкая" : "простая")} — планировщик поручил исполнителю",
                        $"{id}: {(trivial ? "trivial" : "simple")} — the planner handed it to the worker")
                    + (summary.Length > 0 ? $": {summary}" : string.Empty), key: $"delegated:{rid}");
                if (!DepsOk(t, ById))
                {
                    // the planner started at the review of a dependency: the worker starts after its merge (Schedule)
                    SetState(t, "new", Lang.L("поручено исполнителю, ждёт мержа зависимости",
                        "handed to the worker, waits for the dependency to be merged"));
                }
                else if (!StartDirect(t))
                {
                    SetState(t, "new", Lang.L("поручено исполнителю, ждёт запуска", "handed to the worker, waits to start"));
                }

                return;
            }

            if (st == "ready_for_review")
            {
                if (!JsonRead.Truthy(rep["pr"]))
                {
                    ToHuman(t, Lang.L("планировщик отчитался ready_for_review без номера PR",
                        "the planner reported ready_for_review without a PR number"), "report");
                    return;
                }

                if (!VerifyPr(t, "planner", rep, plan: false))
                {
                    return;
                }

                // the planner did the task itself: its session becomes the worker's session for the review
                t["pr"] = JsonRead.Int(rep["pr"]);
                t["complexity"] = "simple";
                t["self_executed"] = true;
                var e = Cur(t, "planner");
                if (e is not null)
                {
                    SetDefaultArray(SetDefaultObject(t, "sessions"), "worker").Add(e.DeepClone());
                }

                SetDefault(t, "comments_seen_at", Iso());
                SetDefault(t, "comments_floor", Iso());
                t["ready_at"] = Iso();
                SetState(t, "ready", Lang.L("планировщик сделал задачу сам", "the planner did the task itself"));
                var pr = JsonRead.Str(t["pr"]);
                Emit(t, "self_done", Lang.L($"{id}: простая — планировщик сделал сам, PR #{pr} в очереди на ревью",
                    $"{id}: simple — the planner did it itself, PR #{pr} is in the review queue"), key: $"self:{rid}");
                return;
            }

            if (st == "done" && (!JsonRead.Truthy(t["pr"]) || JsonRead.AsString(t["route"]) == "self"))
            {
                // the repository did not have to change: the planner closed the early draft PR itself
                t.Remove("pr");
                t["complexity"] = JsonRead.Or(t["complexity"], JsonValue.Create("simple"))?.DeepClone();
                Done(t, summary);
                return;
            }

            if (st == "plan_ready" && JsonRead.Truthy(rep["pr"]))
            {
                if (!VerifyPr(t, "planner", rep, plan: true))
                {
                    return;
                }

                t["pr"] = JsonRead.Int(rep["pr"]);
                // a task with a plan is never trivial: that is the mark of a task without a plan (IsDirect)
                var cx = JsonRead.Str(JsonRead.Or(rep["complexity"], JsonRead.Or(t["complexity"], JsonValue.Create("complex"))));
                t["complexity"] = cx is "simple" or "complex" ? cx : "simple";
                SaveNotes(t, rep);
                t["plan_seen_at"] = Iso();
                if (StartPlanCheck(t))
                {
                    return;
                }

                SetState(t, "plan_review");
                var pr = JsonRead.Str(t["pr"]);
                AnnouncePlan(t, Lang.L($"{id}: план готов к обсуждению — PR #{pr}", $"{id}: plan ready — PR #{pr}"), $"plan:{rid}");
                return;
            }

            if (st == "blocked" && WaitForDeps(t, Lang.L("планировщик остановился", "the planner stopped")))
            {
                return;
            }

            if (st is "error" or "blocked")
            {
                ToHuman(t, summary.Length > 0 ? summary : Lang.L("планировщик сообщил о проблеме", "the planner reported a problem"),
                    "asks", rep);
                return;
            }
        }

        var cur = Cur(t, "planner");
        var state = SState(cur);
        if (state is "failed" or "stopped")
        {
            if (!CheckLimit(cur, t))
            {
                Lost(t, "planner", "planning", Lang.L($"сессия {state}", $"session {state}"),
                    Lang.L("сессия планировщика завершилась без плана", "the planner session ended without a plan"));
            }
        }
        else if (state == "done" && AgeMinutes(JsonRead.Or(Sess(cur)?["updatedAt"], t["state_at"])) > 2)
        {
            Nudge(t, "planner", "planning", Lang.L("планировщик закончил ход без takt report",
                "the planner ended its turn without takt report"));
        }
        else if (state == "blocked")
        {
            Blocked(t, "planner", cur!);
        }
        else if (cur is not null && state is null && AgeMinutes(JsonRead.Or(cur["resumed_at"], cur["started_at"])) > 10)
        {
            Lost(t, "planner", "planning", Lang.L("сессия пропала", "session gone"),
                Lang.L("сессия планировщика пропала", "the planner session is gone"));
        }
        else if (state == "working")
        {
            StartupHung(t, "planner");
        }
    }

    /// <summary>
    /// The PR of the task is merged (the task closes as merged) or closed (the task is cancelled). True: the task
    /// is over.
    /// </summary>
    public bool PrGone(JsonObject t)
    {
        var state = JsonRead.AsString(Gh.Pr(PrNumber(t), "state")["state"]);
        if (state == "MERGED")
        {
            FinishMerged(t);
        }
        else if (state == "CLOSED")
        {
            var id = JsonRead.Str(t["id"]);
            var pr = JsonRead.Str(t["pr"]);
            SetState(t, "cancelled", Lang.L("PR закрыт", "PR closed"));
            Emit(t, "cancelled", Lang.L($"{id}: PR #{pr} закрыт, задача снята", $"{id}: PR #{pr} closed, task cancelled"),
                key: "cancelled");
        }

        return state is "MERGED" or "CLOSED";
    }

    /// <summary>The worker's reports and the state of its session.</summary>
    public void AdvInProgress(JsonObject t)
    {
        var id = JsonRead.Str(t["id"]);
        var rep = NewReport(t, "worker");
        if (rep is not null)
        {
            var status = JsonRead.AsString(rep["status"]);
            if (status == "started")
            {
                EarlyPr(t, rep); // the worker of a task without a plan opened a draft PR and works on
                return;
            }

            if (status is "done" or "approved" or "ready_for_review" && JsonRead.Truthy(t["pr"]) && !TaskStates.IsInteractive(t))
            {
                // The worker ran aiflow review itself, the review approved and merged the PR (report approved), and
                // the task stayed "in implementation": without this the worker was woken again and again.
                if (PrGone(t))
                {
                    return;
                }

                if (status is "done" or "approved")
                {
                    status = "ready_for_review"; // the PR is still open: the usual review of the queue goes on
                }
            }

            var summary = JsonRead.AsString(JsonRead.Or(rep["summary"], null)) ?? string.Empty;
            if (status == "done" && (!JsonRead.Truthy(t["pr"]) || TaskStates.IsInteractive(t)))
            {
                if (JsonRead.Truthy(rep["pr"]) && TaskStates.IsInteractive(t))
                {
                    t["pr"] = JsonRead.Int(rep["pr"]); // the interactive session left the PR to the user: no review and no merge
                }

                Done(t, summary);
                return;
            }

            if (status == "ready_for_review")
            {
                var n = JsonRead.Or(t["pr"], rep["pr"]);
                if (!JsonRead.Truthy(n))
                {
                    ToHuman(t, Lang.L("worker отчитался ready_for_review без номера PR",
                        "the worker reported ready_for_review without a PR number"), "report");
                    return;
                }

                var checkedRep = rep.DeepClone().AsObject();
                checkedRep["status"] = status;
                checkedRep["pr"] = n!.DeepClone();
                if (!VerifyPr(t, "worker", checkedRep, plan: false))
                {
                    return;
                }

                t["pr"] = JsonRead.Int(n);
                t["ready_at"] = Iso();
                SetState(t, "ready", Lang.L("реализация готова", "implementation ready"));
                var pr = JsonRead.Str(t["pr"]);
                Emit(t, "ready", Lang.L($"{id}: реализация готова — PR #{pr} в очереди на ревью",
                    $"{id}: implementation ready — PR #{pr} is queued for review"), key: $"ready:{JsonRead.Str(rep["rid"])}");
                return;
            }

            if (status is "error" or "blocked" or "limit_reached")
            {
                ToHuman(t, summary.Length > 0 ? summary : $"worker: {JsonRead.Str(rep["status"])}", "asks", rep);
                return;
            }
        }

        WatchSession(t, "worker", Lang.L("сессия worker'а завершилась до готовности PR",
            "the worker session ended before the PR was ready"));
    }

    /// <summary>Acts on the state of the role's session when there is no new report.</summary>
    public void WatchSession(JsonObject t, string role, string deadReason)
    {
        var e = Cur(t, role);
        var st = SState(e);
        var state = JsonRead.AsString(t["state"]) ?? "in_progress";
        if (st is "failed" or "stopped")
        {
            if (!CheckLimit(e, t))
            {
                Lost(t, role, state, Lang.L($"сессия {st}", $"session {st}"), deadReason);
            }
        }
        else if (st == "done" && (state == DesignStage.State || (state == "in_progress" && TaskStates.IsInteractive(t))))
        {
            // the end of a turn of an interactive session is its usual state: it waits for the user. Say so once
            // for a session: after that the user works in it in any case
            if (!StoppedByLimit(t, role, e))
            {
                var id = JsonRead.Str(t["id"]);
                var sid = JsonRead.Str(e!["id"]);
                var srv = ServeFile.View(Store, id).Where(s => JsonRead.Truthy(s["alive"])).Select(s => JsonRead.Str(s["url"])).ToList();
                var (ru, en) = role == DesignStage.Role ? ("сессия дизайнера", "the designer session") : ("интерактивная сессия", "the interactive session");
                Emit(t, "needs_input", Lang.L($"{id}: {ru} ждёт вас — откройте её (панель или {OpenHint(e)})",
                        $"{id}: {en} needs you — open it (panel or {OpenHint(e)})")
                    + (srv.Count > 0 ? " · " + string.Join(", ", srv) : string.Empty), key: $"interactive:{sid}");
            }
        }
        else if (st == "blocked")
        {
            Blocked(t, role, e!);
        }
        else if (st == "done" && AgeMinutes(t["state_at"]) > 2 && JsonRead.AsString(t["state"]) == "in_progress")
        {
            Nudge(t, role, "in_progress", Lang.L($"{role} закончил ход без takt report", $"{role} ended its turn without takt report"));
        }
        else if (e is not null && st is null && AgeMinutes(JsonRead.Or(e["resumed_at"], e["started_at"])) > 10)
        {
            Lost(t, role, state, Lang.L("сессия пропала", "session gone"),
                Lang.L($"сессия {role} пропала", $"the {role} session is gone"));
        }
        else if (st == "working" && !StartupHung(t, role))
        {
            HungBackground(t, role);
        }
    }

    /// <summary>
    /// The session is "working" only because it ended its turn and waits for a background command that hung. The signs:
    /// the session is silent and the output of the command does not change for longer than
    /// <c>background_idle_minutes</c>. Then the session is stopped (with its background commands) and continued with an
    /// explanation; the second time with the same command goes to a human. True: handled.
    /// </summary>
    public bool HungBackground(JsonObject t, string role)
    {
        var limit = Cfg.ContainsKey("background_idle_minutes") ? Number(Cfg["background_idle_minutes"]) : 30;
        var e = Cur(t, role);
        if (limit == 0 || e is null || Fresh(e))
        {
            return false;
        }

        var uuid = SessionUuid(e);
        var quiet = Transcripts.AgeMinutes(uuid, _clock);
        if (quiet is not { } q || q < limit)
        {
            return false;
        }

        var stuck = new List<JsonObject>();
        foreach (var job in Transcripts.PendingBackground(uuid))
        {
            double written;
            var output = JsonRead.Str(job["output"]);
            try
            {
                written = File.Exists(output)
                    ? (DateTimeOffset.UtcNow - File.GetLastWriteTimeUtc(output)).TotalMinutes
                    : q; // no file: the command wrote nothing
            }
            catch (IOException)
            {
                written = q;
            }

            if (written >= limit)
            {
                stuck.Add(job);
            }
        }

        if (stuck.Count == 0)
        {
            return false;
        }

        var stuckJob = stuck[^1];
        var jobId = JsonRead.Str(stuckJob["id"]);
        var cmd = string.Join(' ', JsonRead.Str(JsonRead.Or(stuckJob["command"], JsonValue.Create(string.Empty)))
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var shortCmd = cmd.Length > 80 ? Head(cmd, 80) + "…" : cmd;
        var mins = IntText(q);
        var handled = SetDefaultArray(t, "hung_jobs");
        if (handled.Any(x => JsonRead.AsString(x) == jobId) || handled.Count >= 3)
        {
            var what = shortCmd.Length > 0 ? shortCmd : jobId;
            ToHuman(t, Lang.L($"{role} ждёт фоновую команду, которая молчит {mins} мин: {what}",
                $"{role} waits for a background command that has been silent for {mins} min: {what}"), "stall");
            return true;
        }

        if (HeldWake(t, role))
        {
            return true; // the session waits for the command as before: it is stopped only to go on at once
        }

        handled.Add(jobId);
        if (!Clis.Of(JsonRead.Str(e["id"])).Stop(JsonRead.Str(e["id"])))
        {
            ToHuman(t, Lang.L($"{role} ждёт зависшую фоновую команду, а остановить сессию не удалось: {shortCmd}",
                $"{role} waits for a hung background command, and the session could not be stopped: {shortCmd}"), "stall");
            return true;
        }

        if (Sessions.TryGetValue(JsonRead.Str(e["id"]), out var s))
        {
            s["state"] = "stopped";
        }

        var why = $"your background command {jobId} had no new output for {mins} minutes and you were waiting "
            + $"for it, so it hung. The queue stopped your session and the command with it. The command: {Head(cmd, 600)}\n"
            + $"Its output so far is in {JsonRead.Str(stuckJob["output"])}. Find why it did not finish (a test that never ends, a "
            + "watcher, a prompt waiting for input) and fix the cause if it is in your change. Run long checks "
            + "with a time limit, for example `timeout 20m <command>`";
        if (!Wake(t, role, P.ResumePrompt(t, JsonRead.AsString(t["state"]) ?? "in_progress", why, BaseBranch), why: "resume"))
        {
            ToHuman(t, Lang.L($"{role} ждал зависшую фоновую команду; сессию остановили, но продолжить не удалось",
                $"{role} was waiting for a hung background command; the session was stopped, but it "
                + "could not be continued"), "session");
            return true;
        }

        Touch(t, role);
        var id = JsonRead.Str(t["id"]);
        Emit(t, "resumed", Lang.L($"{id}: {role} {mins} мин ждал зависшую фоновую команду ({shortCmd}) — "
            + "сессию остановили и продолжили",
            $"{id}: {role} waited {mins} min for a hung background command ({shortCmd}) — "
            + "the session was stopped and continued"), key: $"hung:{jobId}");
        return true;
    }

    /// <summary>
    /// The worker of a task without a plan does it at once by the text and the planner's notes. False: it did not start,
    /// also when its start is held.
    /// </summary>
    public bool StartDirect(JsonObject t)
    {
        var (model, effort) = Models.WorkerChoice(Cfg, t);
        if (HeldLaunch(t, "worker", model))
        {
            return false;
        }

        var retry = JsonRead.Truthy(t["retry_pending"]);
        t.Remove("retry_pending");
        var session = JsonRead.AsString(t["kind"]) == "session";
        var prompt = (session ? P.SessionPrompt(Store, t, Cfg) : P.DirectPrompt(Store, t, Cfg)) + P.LaunchAmendments(t);
        SetDefault(t, "comments_seen_at", Iso());
        SetDefault(t, "comments_floor", Iso());
        var id = JsonRead.Str(t["id"]);
        var pr = JsonRead.Str(t["pr"]);
        if (JsonRead.Truthy(t["pr"]) && TaskStates.IsInteractive(t))
        {
            prompt += $"\nThe task already has PR #{pr} from the branch ai/{id}: work in this branch "
                + $"(git fetch origin; git switch ai/{id}) and do not open a new PR. Once the user confirms "
                + "the changes or says the work is done, run checks, push, mark the PR ready (gh pr ready) if "
                + $"it is a draft, and immediately report ready_for_review with --pr {pr} without asking how "
                + "to finish (use another finish mode only if explicitly requested).";
        }
        else if (JsonRead.Truthy(t["pr"]))
        {
            prompt += $"\nThe task already has PR #{pr} from the branch ai/{id}: work in this branch "
                + $"(git fetch origin; git switch ai/{id}). Do not open a new PR. Complete the work and "
                + $"report ready_for_review with --pr {pr}.";
        }

        if (retry)
        {
            prompt += "\nThis is a new attempt after a stop. The last report: "
                + AiflowJson.Dumps(JsonRead.Or(Store.Report(id), null) ?? new JsonObject());
        }

        if (!Launch(t, "worker", prompt, model, effort, agent: session ? "session" : null))
        {
            if (retry)
            {
                t["retry_pending"] = true;
            }

            return false;
        }

        P.MarkDelivered(t, "launch", _clock);
        SetState(t, "in_progress");
        return true;
    }

    // a task finished without a PR to merge: the state done and its event
    private void Done(JsonObject t, string summary)
    {
        var id = JsonRead.Str(t["id"]);
        SetState(t, "done", summary.Length > 0 ? summary : Lang.L("выполнено", "done"));
        // the fallback is not translated
        var said = summary.Length > 0 ? summary : "без изменений в репозитории";
        Emit(t, "done", Lang.L($"{id}: выполнено — {said}", $"{id}: done — {said}"), key: "done");
    }

    // sets the string value only when the object does not have the key
    private static void SetDefault(JsonObject o, string key, string value)
    {
        if (!o.ContainsKey(key))
        {
            o[key] = value;
        }
    }

    // the value as a number; 0 when it is empty or not a number
    private static double Number(JsonNode? node) =>
        JsonRead.Truthy(node) && double.TryParse(JsonRead.Str(node), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
}
