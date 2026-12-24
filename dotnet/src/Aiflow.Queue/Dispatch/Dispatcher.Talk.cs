using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Dispatch;

/// <summary>The talks (ask, discuss): the stages discussing and answered, and the move to an interactive session.</summary>
public partial class Dispatcher
{
    /// <summary>
    /// The planner (or the session of a question, a discussion) decided this is work together with the user live: the
    /// task becomes an interactive session. The model, effort and context window come from the report, else the ones
    /// named for the worker, else the planner's. The planner stops: the talk goes on in the worker's session.
    /// </summary>
    public void ToSession(JsonObject t, JsonObject rep)
    {
        var id = JsonRead.Str(t["id"]);
        t["kind"] = "session";
        t["direct"] = true;
        t["interactive"] = true;
        foreach (var field in new[] { "model", "effort", "context" })
        {
            if (JsonRead.Truthy(rep[field]))
            {
                t[$"worker_{field}"] = rep[field]!.DeepClone();
            }
            else if (!JsonRead.Truthy(t[$"worker_{field}"]) && JsonRead.Truthy(t[$"planner_{field}"]))
            {
                t[$"worker_{field}"] = t[$"planner_{field}"]!.DeepClone();
            }
        }

        var notes = string.Join("\n\n", new[] { rep["summary"], rep["details"] }
            .Where(x => JsonRead.Truthy(x) && JsonRead.Str(x).Trim().Length > 0).Select(x => JsonRead.Str(x)));
        if (notes.Length > 0)
        {
            t["brief"] = notes;
        }

        foreach (var key in new[] { "route", "route_note", "answer", "revising" })
        {
            t.Remove(key);
        }

        StopSession(Cur(t, "planner"));
        SetState(t, "new", Lang.L("в интерактивную сессию", "to an interactive session"));
        Emit(t, "session", Lang.L($"{id}: переведена в интерактивную сессию — она скоро начнётся",
            $"{id}: moved to an interactive session — it starts shortly"), key: $"to_session:{JsonRead.Str(rep["rid"])}");
    }

    /// <summary>The reports of the talk session and the wait for the user in it.</summary>
    public void AdvDiscussing(JsonObject t)
    {
        var id = JsonRead.Str(t["id"]);
        var rep = NewReport(t, "planner");
        if (rep is not null)
        {
            var status = JsonRead.AsString(rep["status"]);
            var rid = JsonRead.Str(rep["rid"]);
            var summary = JsonRead.AsString(JsonRead.Or(rep["summary"], null)) ?? string.Empty;
            if (status == "session")
            {
                ToSession(t, rep);
                return;
            }

            if (status == "design")
            {
                ToDesign(t, rep);
                return;
            }

            if (status == "plan_ready" && JsonRead.Truthy(rep["pr"]))
            {
                if (!VerifyPr(t, "planner", rep, plan: true))
                {
                    return;
                }

                t["pr"] = JsonRead.Int(rep["pr"]);
                if (JsonRead.AsString(rep["complexity"]) is "simple" or "complex")
                {
                    t["complexity"] = rep["complexity"]!.DeepClone();
                }

                SaveNotes(t, rep);
                t["plan_seen_at"] = Iso();
                if (StartPlanCheck(t))
                {
                    return;
                }

                SetState(t, "plan_review", Lang.L("обсуждение: договорились, план готов", "discussion: agreed, plan ready"));
                var pr = JsonRead.Str(t["pr"]);
                AnnouncePlan(t, Lang.L($"{id}: обсуждение завершено, план готов — PR #{pr}",
                    $"{id}: discussion finished, plan ready — PR #{pr}"), $"plan:{rid}");
                return;
            }

            if (status == "answered")
            {
                t["answer"] = new JsonObject
                {
                    ["summary"] = JsonRead.Or(rep["summary"], JsonValue.Create(string.Empty))?.DeepClone(),
                    ["details"] = JsonRead.Or(rep["details"], JsonValue.Create(string.Empty))?.DeepClone(),
                    ["at"] = JsonRead.Truthy(rep["at"]) ? rep["at"]!.DeepClone() : Iso(),
                };
                SetState(t, "answered", Lang.L("ответ дан", "answered"));
                t["state_at"] = Iso();
                Emit(t, "answered", $"{id}: {(summary.Length > 0 ? summary : Lang.L("ответ в сессии", "the answer is in the session"))}",
                    key: $"answered:{rid}");
                return;
            }

            if (status == "done")
            {
                SetState(t, "done", summary.Length > 0 ? summary : Lang.L("обсуждение завершено", "discussion finished"));
                Emit(t, "done", Lang.L($"{id}: обсуждение завершено — {(summary.Length > 0 ? summary : "без задачи")}",
                    $"{id}: discussion finished — {(summary.Length > 0 ? summary : "no task")}"), key: "done");
                return;
            }

            if (status is "error" or "blocked")
            {
                ToHuman(t, summary.Length > 0 ? summary : Lang.L("сессия обсуждения сообщила о проблеме",
                    "the discussion session reported a problem"), "asks");
                return;
            }
        }

        var e = Cur(t, "planner");
        var st = SState(e);
        if (st is "failed" or "stopped")
        {
            if (!CheckLimit(e, t))
            {
                Lost(t, "planner", "discussing", Lang.L($"сессия {st}", $"session {st}"),
                    Lang.L("сессия обсуждения остановилась", "the discussion session stopped"));
            }
        }
        else if (QuestionOf(e) is not null)
        {
            Blocked(t, "planner", e!);
        }
        else if (st == "done" && AnsweredInLastTurn(t, e))
        {
            // nothing came after the answer: the task waits for a follow-up, not for the user
            SetState(t, "answered", Lang.L("ответ дан", "answered"));
        }
        else if (st is "done" or "blocked")
        {
            // the turn is over: the session waits for the user; one reminder for each turn
            var eid = JsonRead.Str(e!["id"]);
            var mark = JsonRead.Str(JsonRead.Or(Sess(e)?["updatedAt"], e["id"]));
            var what = JsonRead.AsString(t["kind"]) == "ask" ? Lang.L("вопрос", "the question") : Lang.L("обсуждение", "the discussion");
            Emit(t, "needs_input", Lang.L($"{id}: {what} ждёт вас — откройте сессию (панель или {OpenHint(e)})",
                $"{id}: {what} needs you — open the session (panel or {OpenHint(e)})"), key: $"discuss:{eid}:{mark}");
        }
        else if (e is not null && st is null && AgeMinutes(JsonRead.Or(e["resumed_at"], e["started_at"])) > 10)
        {
            Lost(t, "planner", "discussing", Lang.L("сессия пропала", "session gone"),
                Lang.L("сессия обсуждения пропала", "the discussion session is gone"));
        }
    }

    /// <summary>
    /// The answer is given. The user can go on in the session (then it reports a plan or a new answer) or stay silent:
    /// then the question closes without a plan.
    /// </summary>
    public void AdvAnswered(JsonObject t)
    {
        if (NewReport(t, "planner") is not null)
        {
            t["report_seen"] = null; // AdvDiscussing reads the same report
            SetState(t, "discussing", Lang.L("продолжение вопроса", "the question goes on"));
            AdvDiscussing(t);
            return;
        }

        var e = Cur(t, "planner");
        var asking = QuestionOf(e) is not null;
        // the turn that gave the answer still works for a moment after its report: that is not a follow-up
        if (asking || (SState(e) == "working" && !AnsweredInLastTurn(t, e)))
        {
            SetState(t, "discussing", Lang.L("продолжение вопроса", "the question goes on"));
            if (asking)
            {
                Blocked(t, "planner", e!);
            }

            return;
        }

        var ttl = Number(Cfg["answered_ttl_hours"]);
        if (AgeMinutes(t["state_at"]) > (ttl == 0 ? 24 : ttl) * 60)
        {
            SetState(t, "done", Lang.L("вопрос закрыт: продолжения не было", "question closed: no follow-up"));
            AdvMerged(t);
        }
    }

    // the last turn of the session (it runs or is over) is the one that reported the answer: no turn started after it
    private bool AnsweredInLastTurn(JsonObject t, JsonObject? e)
    {
        var turn = JsonRead.AsString(Sess(e)?["turnAt"]);
        var answer = JsonRead.AsString((t["answer"] as JsonObject)?["at"]);
        return Time.ParseIso(turn) is not null && Time.ParseIso(answer) is not null && !Time.After(turn, answer);
    }
}
