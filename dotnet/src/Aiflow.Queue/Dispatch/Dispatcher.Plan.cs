using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;
using P = Aiflow.Queue.Prompts.Prompts;

namespace Aiflow.Queue.Dispatch;

/// <summary>The stages plan_check, plan_review and approved: the AI check of the plan, its approval and the wait for a worker.</summary>
public partial class Dispatcher
{
    /// <summary>
    /// How many times the planner of a goal task is woken to decide its questions itself; then a human.
    /// </summary>
    public const int GoalQuestionWakes = 2;

    /// <summary>The plan is ready: the reviewer sees it first (<c>plan_check</c>), the user after.</summary>
    public bool StartPlanCheck(JsonObject t)
    {
        if (JsonRead.Str(JsonRead.Or(Cfg["plan_check"], "off")).ToLowerInvariant() == "off")
        {
            return false;
        }

        t["plan_check"] = new JsonObject { ["phase"] = "queued", ["runs"] = 0 };
        SetState(t, "plan_check", Lang.L("план готов: ревью плана", "plan ready: plan review"));
        return true;
    }

    /// <summary>The plan check ended (or failed): the plan goes to the user in any case.</summary>
    public void PlanChecked(JsonObject t, string note)
    {
        var pc = SetDefaultObject(t, "plan_check");
        pc["phase"] = "done";
        pc["note"] = note;
        pc.Remove("pid");
        var id = JsonRead.Str(t["id"]);
        var pr = JsonRead.Str(t["pr"]);
        SetState(t, "plan_review", Lang.L($"ревью плана: {note}", $"plan review: {note}"));
        AnnouncePlan(t, Lang.L($"{id}: план готов к обсуждению — PR #{pr}. Ревью плана: {note}",
                $"{id}: plan ready — PR #{pr}. Plan review: {note}"),
            $"plan:check:{(JsonRead.Truthy(pc["started_at"]) ? JsonRead.Str(pc["started_at"]) : Iso())}");
    }

    /// <summary>
    /// The plan check before the user. queued → reviewing (the opencode reviewer) → answering (the planner answers the
    /// findings, one turn) → plan_review. Advisory: any failure leads to plan_review.
    /// </summary>
    public void AdvPlanCheck(JsonObject t)
    {
        if (DepsBroken(t))
        {
            return; // the dependency was cancelled or not published: the PR stays open, a human decides
        }

        var pc = SetDefaultObject(t, "plan_check");
        var id = JsonRead.Str(t["id"]);
        var state = JsonRead.AsString(Gh.Pr(PrNumber(t), "state")["state"]);
        if (state is "CLOSED" or "MERGED")
        {
            PlanPrClosed(t);
            return;
        }

        var e = Cur(t, "planner");
        if (QuestionOf(e) is not null)
        {
            Blocked(t, "planner", e!);
            pc["asked_at"] = Iso(); // the wait for the answer of the planner starts after the user's answer
            return;
        }

        var path = Store.PlanReviewPath(id);
        var phase = JsonRead.Truthy(pc["phase"]) ? JsonRead.Str(pc["phase"]) : "queued";
        var rounds = JsonRead.Truthy(Cfg["plan_check_rounds"]) ? JsonRead.Int(Cfg["plan_check_rounds"]) ?? 1 : 1;
        if (phase == "queued")
        {
            if (SState(e) == "working")
            {
                return; // the planner is still writing the plan: the reviewer would read an unfinished text
            }

            if (HeldReviewer(t))
            {
                return;
            }

            Unlink(path);
            var cwd = JsonRead.AsString(JsonRead.Or(e?["cwd"], Sess(e)?["cwd"]));
            var pid = Spawners.SpawnPlanCheck(Store, t, !string.IsNullOrEmpty(cwd) && Directory.Exists(cwd) ? cwd : Root);
            if (pid is null or 0)
            {
                PlanChecked(t, Lang.L("не удалось запустить ревьюера", "could not start the reviewer"));
                return;
            }

            pc["phase"] = "reviewing";
            pc["pid"] = pid;
            pc["started_at"] = Iso();
            pc["runs"] = Count(pc, "runs") + 1;
            return;
        }

        if (phase == "reviewing")
        {
            if (AiflowJson.Read(path) is not JsonObject res)
            {
                if (ProcessInfo.PidAlive(Count(pc, "pid")) && AgeMinutes(pc["started_at"]) < 60)
                {
                    return;
                }

                PlanChecked(t, Lang.L("ревьюер не дал ответа", "the reviewer gave no answer"));
                return;
            }

            var findings = (JsonRead.Or(res["findings"], null) as JsonArray ?? []).OfType<JsonObject>().ToList();
            if (JsonRead.AsString(res["status"]) == "error")
            {
                var message = JsonRead.Truthy(res["message"]) ? JsonRead.Str(res["message"]) : Lang.L("ошибка ревьюера", "reviewer error");
                PlanChecked(t, Lang.L("не удалось — ", "failed — ") + HumanCodes.ShortReason(message, 160));
                return;
            }

            if (findings.Count == 0)
            {
                PlanChecked(t, Lang.L("замечаний нет", "no findings"));
                return;
            }

            pc["findings"] = findings.Count;
            if (SState(e) == "working" || HeldWake(t, "planner"))
            {
                return;
            }

            // a report that came during the review (an amendment) is not the answer to the findings
            if (JsonRead.AsString(NewReport(t, "planner")?["status"]) == "plan_ready")
            {
                t["revising"] = false;
            }

            var again = Count(pc, "runs") < rounds;
            if (!Wake(t, "planner", P.PlanCheckPrompt(t, res, again), why: "plan_check"))
            {
                PlanChecked(t, Lang.L($"замечаний: {findings.Count}, планировщика разбудить не удалось — они в комментарии к PR",
                    $"findings: {findings.Count}, could not wake the planner — they are in a PR comment"));
                return;
            }

            pc["phase"] = "answering";
            pc["asked_at"] = Iso();
            return;
        }

        if (phase == "answering")
        {
            var n = Count(pc, "findings");
            var rep = NewReport(t, "planner");
            var status = JsonRead.AsString(rep?["status"]);
            if (rep is not null && status == "plan_ready")
            {
                // This stage takes the report, and only the plan review stage clears "revising": the planner was woken
                // with an amendment during the plan check, the flag stayed, and the queue did not approve a goal task's plan.
                t["revising"] = false;
                if (JsonRead.AsString(rep["complexity"]) is "simple" or "complex")
                {
                    t["complexity"] = rep["complexity"]!.DeepClone();
                }

                SaveNotes(t, rep);
                if (Count(pc, "runs") < rounds)
                {
                    pc["phase"] = "queued"; // the reviewer looks at the corrected plan again
                    return;
                }

                PlanChecked(t, Lang.L($"замечаний: {n}, планировщик ответил на них в PR",
                    $"findings: {n}, the planner answered them in the PR"));
                return;
            }

            if (rep is not null && status is "error" or "blocked")
            {
                ToHuman(t, JsonRead.Truthy(rep["summary"]) ? JsonRead.Str(rep["summary"])
                    : Lang.L("планировщик сообщил о проблеме", "the planner reported a problem"), "asks");
                return;
            }

            var wait = Number(Cfg["plan_check_wait_minutes"]);
            if (wait == 0)
            {
                wait = 20;
            }

            if (SState(e) != "working" && !Fresh(e) && AgeMinutes(pc["asked_at"]) > wait)
            {
                PlanChecked(t, Lang.L($"замечаний: {n}, планировщик не ответил — они в комментарии к PR",
                    $"findings: {n}, the planner did not answer — they are in a PR comment"));
            }

            return;
        }

        PlanChecked(t, JsonRead.Truthy(pc["note"]) ? JsonRead.Str(pc["note"]) : Lang.L("завершено", "finished"));
    }

    /// <summary>The approval of the plan, its questions, the amendments not in it yet and the PR comments.</summary>
    public void AdvPlanReview(JsonObject t)
    {
        if (DepsBroken(t))
        {
            return; // the dependency was cancelled or not published: the PR stays open, a human decides
        }

        var id = JsonRead.Str(t["id"]);
        var prNo = JsonRead.Str(t["pr"]);
        var pr = Gh.Pr(PrNumber(t), "state,labels,comments,body");
        if (JsonRead.AsString(pr["state"]) is "CLOSED" or "MERGED")
        {
            PlanPrClosed(t);
            return;
        }

        var planner = Cur(t, "planner");
        var asking = QuestionOf(planner) is not null;
        if (asking && InGoal(t))
        {
            Blocked(t, "planner", planner!); // the queue answers for the user before it approves the plan
            return;
        }

        var approval = TaskApproval.Of(t);
        var labels = (JsonRead.Or(pr["labels"], null) as JsonArray ?? []).Select(lb => JsonRead.AsString(lb?["name"])).ToHashSet();
        var labeled = labels.Contains(Label("approved"));
        var approved = labeled || approval.Plan;
        if (!approved && DesignReport(t) is { } design)
        {
            ToDesign(t, design); // the user wants to see the interface before this plan
            return;
        }

        var qs = ReadQuestions(t, pr);
        if (!t.ContainsKey("plan_at"))
        {
            // a task started before the queue remembered the time of the plan report: it is taken from the last report
            var last = Store.Report(id) as JsonObject ?? [];
            t["plan_at"] = JsonRead.AsString(last["role"]) == "planner" && JsonRead.AsString(last["status"]) == "plan_ready"
                ? last["at"]?.DeepClone()
                : JsonRead.Truthy(t["state_at"]) ? t["state_at"]!.DeepClone() : Iso();
        }

        var waits = Amendments.Unplanned(t);
        var direct = TaskStates.IsDirect(t);
        if (!approved && AutoApproves(t) && !direct && waits.Count == 0)
        {
            approved = GoalApprove(t, qs);
        }

        if (approved && (qs.Count > 0 || waits.Count > 0) && !direct)
        {
            // The plan has open questions to the user, or the user's amendment is not in it yet. Taking the approval
            // would let the planner decide alone, or give the worker a plan that is about to change: the approval is
            // taken back and the user is told why.
            TakeBackPlanApproval(t, removeLabel: labeled);
            string why;
            if (waits.Count > 0)
            {
                var nums = Amendments.Numbers(waits);
                why = Lang.L($"в нём ещё нет вашего дополнения {nums}: планировщик вносит его. Одобрите, "
                    + "когда придёт сообщение, что план готов",
                    $"your addition {nums} is not in it yet: the planner is adding it. Approve "
                    + "when you get the message that the plan is ready");
            }
            else
            {
                why = Lang.L($"у планировщика вопросов к вам: {qs.Count}. Ответьте в PR #{prNo} или в чате задачи; когда "
                    + "планировщик внесёт ответы в план, одобрите снова",
                    $"the planner has questions for you: {qs.Count}. Answer in PR #{prNo} or in the task chat; "
                    + "once the planner puts the answers into the plan, approve it again");
            }

            Emit(t, "plan_questions", Lang.L($"{id}: план не одобрен — {why}", $"{id}: plan not approved — {why}"),
                key: $"questions:{Head(Iso(), 16)}");
            approved = false;
        }

        if (approved || direct)
        {
            // an approved plan and a task without a plan in this stage are records of an older version: the same "waits
            // for a worker"
            if (!direct)
            {
                var held = approval.PlanHeldSince;
                // not longer than 20 minutes: a hung planner must not hold an approved plan forever
                if (SState(Cur(t, "planner")) == "working" && !(held is not null && AgeMinutes(held) > 20))
                {
                    // The plan was approved while the planner revises it (an answer in its chat, a PR comment). A
                    // worker started now would take a plan that changes in a minute: wait for the end of the turn.
                    if (held is null)
                    {
                        HoldPlanApproval(t);
                        Emit(t, "approve_hold", Lang.L($"{id}: план одобрен, но планировщик ещё дорабатывает его — "
                                + "жду конца его хода",
                                $"{id}: plan approved, but the planner is still revising it — "
                                + "waiting for its turn to end"), key: $"hold:{Head(Iso(), 16)}");
                    }

                    return;
                }

                var rep = NewReport(t, "planner");
                if (rep is not null && JsonRead.AsString(rep["status"]) == "plan_ready")
                {
                    if (JsonRead.AsString(rep["complexity"]) is "simple" or "complex")
                    {
                        t["complexity"] = rep["complexity"]!.DeepClone();
                    }

                    SaveNotes(t, rep);
                    approval.EndPlanHold();
                    if (held is not null)
                    {
                        // the old text was approved: the user has not seen the new plan yet
                        TakeBackPlanApproval(t, removeLabel: true);
                        t["revising"] = false;
                        Emit(t, "plan_updated", Lang.L($"{id}: план изменён после одобрения — посмотрите и одобрите "
                                + $"снова, PR #{prNo}",
                                $"{id}: the plan changed after approval — review it and "
                                + $"approve again, PR #{prNo}"), key: $"plan:{JsonRead.Str(rep["rid"])}");
                        return;
                    }
                }

                approval.EndPlanHold();
                GrantPlanApproval(t);
                Settle(t, "planner"); // the planner ended its turn with "approve the plan": that is decided
            }

            SetState(t, "approved", Lang.L("план одобрен", "plan approved"));
            return;
        }

        var report = NewReport(t, "planner");
        if (report is not null && JsonRead.AsString(report["status"]) == "plan_ready")
        {
            t["revising"] = false;
            if (JsonRead.AsString(report["complexity"]) is "simple" or "complex")
            {
                t["complexity"] = report["complexity"]!.DeepClone();
            }

            SaveNotes(t, report);
            var rid = JsonRead.Str(report["rid"]);
            if (JsonRead.Truthy(t["plan_owed"]))
            {
                // "the plan is ready" was not said yet: the amendment was not in the plan. Now it is: say it
                AnnouncePlan(t, Lang.L($"{id}: план готов к обсуждению — PR #{prNo}, ваше дополнение в нём",
                    $"{id}: plan ready — PR #{prNo}, your addition is in it"), $"plan:{rid}");
            }
            else
            {
                Emit(t, "plan_updated", Lang.L($"{id}: план обновлён — PR #{prNo}"
                        + (qs.Count > 0 ? $". Вопросов к вам осталось: {qs.Count}" : string.Empty),
                        $"{id}: plan updated — PR #{prNo}"
                        + (qs.Count > 0 ? $". Questions left for you: {qs.Count}" : string.Empty)),
                    key: $"plan:{rid}");
            }
        }

        var seen = Time.ParseIso(JsonRead.AsString(t["plan_seen_at"])) ?? Now();
        var fresh = (JsonRead.Or(pr["comments"], null) as JsonArray ?? []).OfType<JsonObject>()
            .Where(c => Comments.IsTrustedAuthor(c) // a comment of an outside account never reaches the planner
                && !Comments.Markers.Any(m => (JsonRead.AsString(c["body"]) ?? string.Empty).Contains(m, StringComparison.Ordinal))
                && (Time.ParseIso(JsonRead.AsString(c["createdAt"])) ?? seen) > seen)
            .ToList();
        var e = Cur(t, "planner");
        if (fresh.Count > 0 && SState(e) != "working" && !HeldWake(t, "planner")
            && Wake(t, "planner", P.RevisePrompt(t, fresh), why: "plan_comments"))
        {
            t["plan_seen_at"] = fresh.Select(c => JsonRead.Str(c["createdAt"])).Max(StringComparer.Ordinal);
            t["revising"] = true;
        }
        else if (asking)
        {
            Blocked(t, "planner", e!);
        }
    }

    /// <summary>
    /// The plan of a goal task. There is no human: the queue approves. Questions in the plan are decided by the planner
    /// itself. True: the plan is approved now.
    /// </summary>
    public bool GoalApprove(JsonObject t, IReadOnlyList<string> qs)
    {
        var e = Cur(t, "planner");
        if (SState(e) == "working" || JsonRead.Truthy(t["revising"]))
        {
            return false; // the planner revises the plan: what it reports is approved
        }

        var id = JsonRead.Str(t["id"]);
        var pr = JsonRead.Str(t["pr"]);
        var goal = JsonRead.Str(t["goal"]);
        if (qs.Count > 0)
        {
            var wakes = Count(t, "goal_question_wakes");
            if (wakes >= GoalQuestionWakes)
            {
                if (!JsonRead.Truthy(t["goal_questions_left"]))
                {
                    t["goal_questions_left"] = true;
                    ToHuman(t, Lang.L($"планировщик задачи цели оставил в плане вопросы ({qs.Count}), хотя решить их "
                        + "должен был сам", $"the planner of a goal task left questions in the plan "
                        + $"({qs.Count}) though it had to decide them itself"), "asks");
                }

                return false;
            }

            if (HeldWake(t, "planner"))
            {
                return false;
            }

            var text = $"Nobody will answer the Open questions of the plan of task {id}: it is a step of the goal "
                + $"{goal}, which runs unattended, and aiflow approves its plan by itself. Decide each question "
                + "yourself: take the option you recommend, record the decision and its reason in \"Options "
                + "considered\", and leave the section \"Open questions\" empty. Update the PR description "
                + $"(gh pr edit {pr} --body-file <file>), then run aiflow report {id} --role planner "
                + $"--status plan_ready --pr {pr} and end your turn. The questions:\n"
                + string.Join("\n", qs.Select((q, i) => $"{i + 1}. {q}"));
            if (Wake(t, "planner", text, why: "goal_questions"))
            {
                t["goal_question_wakes"] = wakes + 1;
                t["revising"] = true;
            }

            return false;
        }

        if (LooksAfter(GoalOf(t)))
        {
            // the plan asks for a protected path: the worker starts with it and does not stop at the file later
            NotePathAsk(t, e is null ? null : Transcripts.LastWords(SessionUuid(e), 2000));
            GrantAsked(t);
        }

        try
        {
            PlanApproval.ApprovePlan(Store, id, Gh);
        }
        catch (AiflowError ex)
        {
            Store.Log(id, new JsonObject { ["goal_approve_failed"] = Head(ex.Message, 300) });
            return false;
        }

        GrantPlanApproval(t);
        Emit(t, "goal_plan", Lang.L($"{id}: план одобрен очередью (задача цели {goal}) — PR #{pr}",
            $"{id}: plan approved by the queue (a task of the goal {goal}): PR #{pr}"), key: $"goal_approved:{pr}");
        return true;
    }

    /// <summary>Waits for a worker slot (<see cref="Schedule"/> starts it). Meanwhile the PR may be closed.</summary>
    public void AdvApproved(JsonObject t)
    {
        if (DepsBroken(t))
        {
            return;
        }

        if (!JsonRead.Truthy(t["pr"]))
        {
            SetState(t, "new", Lang.L("нет PR: задача начинается заново", "no PR: the task starts over"));
            return;
        }

        PrGone(t);
    }

    // the plan PR is closed or merged before the implementation: the task is cancelled
    private void PlanPrClosed(JsonObject t)
    {
        var id = JsonRead.Str(t["id"]);
        SetState(t, "cancelled", Lang.L("PR закрыт на стадии плана", "PR closed at the plan stage"));
        Emit(t, "cancelled", Lang.L($"{id}: PR с планом закрыт, задача снята",
            $"{id}: the plan PR is closed, task cancelled"), key: "cancelled");
    }
}
