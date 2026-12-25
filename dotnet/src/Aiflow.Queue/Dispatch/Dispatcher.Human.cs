using System.Text.Json.Nodes;
using Aiflow.Core;
using P = Aiflow.Queue.Prompts.Prompts;

namespace Aiflow.Queue.Dispatch;

/// <summary>The stage needs_human: the human's reply to the session, the retry and the review round limit.</summary>
public partial class Dispatcher
{
    /// <summary>
    /// The session went on after the human's reply, the PR was merged, or the human put the retry label on the PR.
    /// </summary>
    public void AdvNeedsHuman(JsonObject t)
    {
        if (ContinuedByHuman(t) || !JsonRead.Truthy(t["pr"]))
        {
            return;
        }

        var pr = Gh.Pr(PrNumber(t), "state,labels,reviews");
        if (JsonRead.AsString(pr["state"]) == "MERGED")
        {
            FinishMerged(t);
            return;
        }

        // An approved PR that was not merged in time: GitHub can still merge it, so new input of people goes to a round
        // here too, as from the stage in_review.
        var input = false;
        if (TaskApproval.Of(t).Reviewed)
        {
            ScanComments(t);
            input = ReviewedAfterApproval(t, pr) || Amendments.Active(t).Any(a => !JsonRead.Truthy(a["delivered_at"]));
        }

        var labels = (pr["labels"] as JsonArray ?? []).Select(lb => JsonRead.AsString(lb?["name"])).ToHashSet();
        if (input || labels.Contains(Label("retry")))
        {
            RetryByPerson(t);
            if (!HeldRetry(t))
            {
                DoRetry(t);
            }
        }
    }

    /// <summary>
    /// The human replied to the session directly (gave access, "all fine"), and it went on with the work: the task goes
    /// back to its stage without a retry.
    /// </summary>
    public bool ContinuedByHuman(JsonObject t)
    {
        var w = t["human_watch"] as JsonObject;
        var role = JsonRead.AsString(JsonRead.Or(w?["role"], null));
        var prev = StageBeforeHuman(t);
        if (w is null || role is null || P.StageRole.GetValueOrDefault(prev ?? string.Empty) != role)
        {
            return false;
        }

        var st = SState(Cur(t, role));
        var rep = Store.Report(JsonRead.Str(t["id"])) as JsonObject ?? [];
        var rid = JsonRead.AsString(rep["rid"]);
        var newReport = JsonRead.AsString(rep["role"]) == role && rid is not null && rid != JsonRead.AsString(w["report"]);
        var seen = JsonRead.AsString(w["seen"]);
        // A wake-up once seen stays in human_watch until the task is back at its stage: "seen" follows the session,
        // so on the next pass the same wake-up would not count as new (and the session may have ended its turn since)
        var woke = JsonRead.Truthy(w["woke"]) || (st == "working" && seen != "working");
        if (st != seen)
        {
            w["seen"] = st;
        }

        if (!(woke || newReport))
        {
            return false;
        }

        // The approval did not see what the human told the session. A report "approved" is of a round after that.
        if (role == "worker" && !(newReport && JsonRead.AsString(rep["status"]) == "approved") && !Withdraw(t))
        {
            w["woke"] = true;
            return false;
        }

        var id = JsonRead.Str(t["id"]);
        if (prev == "in_review")
        {
            var locks = SetDefaultArray(Q, "review_locks");
            if (!locks.Any(x => JsonRead.AsString(x) == id))
            {
                // aiflow review of this task already runs (the session started it after the reply): the task takes
                // its place over the limit, as in AdvReady; otherwise nobody reads the result of the round
                if (!ReviewRunning(t) && !ReviewFree(t, locks))
                {
                    if (woke)
                    {
                        w["woke"] = true;
                    }

                    return false; // the review is busy: the task goes back when it is free
                }

                locks.Add(id);
            }

            t.Remove("review_wait");
        }

        t["human_reason"] = null;
        t.Remove("human_action");
        t.Remove("human_watch");
        t.Remove("goal_stop");
        t.Remove("auto_resumed");
        if (JsonRead.Truthy(t["pr"]))
        {
            Gh.RemoveLabel(PrNumber(t), Label("needs_human"));
        }

        SetState(t, prev!, Lang.L("сессия продолжила работу после ответа человека", "the session went on after the human's reply"));
        var label = TaskStates.StageLabel.TryGetValue(prev!, out var l) ? l : prev;
        Emit(t, "continued", Lang.L($"{id}: {role} продолжил работу — задача снова в стадии «{label}»",
            $"{id}: {role} went on with the work — the task is back at the stage: {label}"), key: $"continued:{Iso()}");
        return true;
    }

    /// <summary>
    /// A retry after the review round limit gives <c>retry_rounds</c> more rounds over the rounds already done; after
    /// red CI in a row (<c>max_ci_fixes</c>) the count starts again.
    /// </summary>
    public void LiftReviewLimit(JsonObject t)
    {
        var id = JsonRead.Str(t["id"]);
        var rv = Store.Review(id) as JsonObject ?? [];
        if (JsonRead.AsString(rv["status"]) != "limit_reached")
        {
            return;
        }

        if (rv["rounds_done"] is null)
        {
            var state = Path.Combine(Store.Runs, id, "review_state.json");
            if (File.Exists(state))
            {
                File.Delete(state);
            }

            return;
        }

        var retryRounds = Count(Cfg, "retry_rounds");
        var more = Math.Max(1, retryRounds == 0 ? 2 : retryRounds);
        var extra = (JsonRead.Int(rv["rounds_done"]) ?? 0) + more - (JsonRead.Int(Cfg["max_rounds"]) ?? 0);
        if (extra > Count(t, "extra_rounds"))
        {
            t["extra_rounds"] = extra;
            Emit(t, "retry", Lang.L($"{id}: лимит раундов ревью был исчерпан — повтор даёт ещё {more}",
                $"{id}: the review round limit was used up — the retry gives {more} more"), key: $"retry_rounds:{extra}");
        }
    }

    /// <summary>
    /// The human pressed "Retry", or aiflow retries a task of a goal (<c>goal_stop</c>). First the same session with its
    /// context, in the same stage; otherwise a new one, at the stage the task can go on from.
    /// </summary>
    public void DoRetry(JsonObject t)
    {
        if (!Withdraw(t, keepRecord: true))
        {
            return; // retry_requested stays: the next pass tries again
        }

        var id = JsonRead.Str(t["id"]);
        t["retry_requested"] = false;
        var stop = StopOf(t); // not null: no person did it
        t.Remove("goal_stop");
        if (stop is not null)
        {
            t.Remove("goal_question_wakes"); // the planner decides its questions anew, with the note of the goal session
            t.Remove("goal_questions_left");
        }

        LiftReviewLimit(t);
        // the human has seen all the session reported until now: a report written while the task waited for the
        // human would otherwise count as new and send the task back to the human at once
        if (Store.Report(id) is JsonObject stale && stale.Count > 0)
        {
            t["report_seen"] = stale["rid"]?.DeepClone();
        }

        var reason = JsonRead.Truthy(t["human_reason"]) ? JsonRead.Str(t["human_reason"]) : Lang.L("нужен человек", "needs you");
        var note = t["retry_note"];
        t.Remove("retry_note");
        if (JsonRead.Truthy(note))
        {
            reason += Lang.L($"»; {JsonRead.Str(note)}; «продолжай", $"\"; {JsonRead.Str(note)}; \"continue");
        }

        t["human_reason"] = null;
        t.Remove("human_action");
        t.Remove("human_watch");
        t.Remove("deps_checked");
        if (JsonRead.Truthy(t["pr"]))
        {
            Gh.RemoveLabel(PrNumber(t), Label("needs_human"));
            Gh.RemoveLabel(PrNumber(t), Label("retry"));
        }

        ReleaseLock(t);
        foreach (var key in new[]
        {
            "auto_resumed", "nudged", "bounced", "limit_hits", "api_retries", "auto_review", "review_retried",
        })
        {
            t.Remove(key);
        }

        // first the same session with its context and working folder, in the same stage
        var prev = StageBeforeHuman(t);
        var locks = SetDefaultArray(Q, "review_locks");
        var retryKey = $"retry:{Head(Iso(), 16)}";
        if (prev == "in_review" && SState(Cur(t, "worker")) == "working" && ReviewFree(t, locks))
        {
            PassNote(t, stop);
            // the worker session did not stop and already runs the review: nothing to wake it with
            locks.Add(id);
            Touch(t, "worker");
            SetState(t, "in_review", Lang.L("повтор: сессия уже ведёт ревью", "retry: the session is already running the review"));
            Emit(t, "retry", Lang.L($"{id}: повтор — сессия уже ведёт ревью", $"{id}: retry — the session is already running the review"),
                key: retryKey);
            return;
        }

        if (prev == "in_review" && Cur(t, "worker") is not null)
        {
            // one review at a time: the task queues for the review again, and the same worker session is woken
            PassNote(t, stop);
            SetState(t, "ready", Lang.L("повтор: ревью той же сессией", "retry: review by the same session"));
            Emit(t, "retry", Lang.L($"{id}: повтор — снова в очереди на ревью", $"{id}: retry — back in the review queue"), key: retryKey);
            return;
        }

        if (prev is ("planning" or "new" or null) && RetryWaitsForDeps(t, Lang.L("повтор", "retry")))
        {
            PassNote(t, stop);
            return; // too early to wake the planner: it would say again that it waits for that task
        }

        var why = Lang.L($"повтор после «{reason}»", $"retry after \"{reason}\"");
        if (JsonRead.AsString(t["kind"]) == "goal")
        {
            // a goal: the rounds ran out — as many again (a person gives them, not the retry of the queue); the session
            // stopped — the same session, else the round result again
            if (stop is null && JsonRead.Truthy(t["goal_round"]) && Count(t, "goal_round") >= Goals.Rounds(t, Cfg))
            {
                t["goal_extra_rounds"] = Count(t, "goal_extra_rounds") + Goals.Rounds([], Cfg);
            }

            if (prev == "goal_working" && TryResume(t, "planner", prev, why, auto: false))
            {
                SetState(t, prev, Lang.L("повтор: та же сессия", "retry: the same session"));
            }
            else if (JsonRead.Truthy(t["goal_round"]) || prev == "goal_waiting")
            {
                SetState(t, "goal_waiting", Lang.L("повтор: итог круга сессии цели", "retry: the round result to the goal session"));
            }
            else
            {
                SetState(t, "new", Lang.L("повтор", "retry"));
            }

            Emit(t, "retry", Lang.L($"{id}: цель продолжает", $"{id}: the goal goes on"), key: retryKey);
            return;
        }

        var role = prev switch
        {
            "planning" or "discussing" => "planner",
            "in_progress" => "worker",
            DesignStage.State => DesignStage.Role,
            _ => null,
        };
        if (role is not null && TryResume(t, role, prev!, why, auto: false))
        {
            SetState(t, prev!, Lang.L("повтор: та же сессия", "retry: the same session"));
            return;
        }

        // the session cannot come back: a new one. Without a PR the task starts over; with a PR and a plan that is
        // approved or not needed a new worker goes on in the same branch; otherwise the plan waits for its approval
        PassNote(t, stop);
        t["retry_pending"] = true;
        var self = JsonRead.AsString(t["route"]) == "self";
        // the plan of the PR is older than the design: a new designer goes on in the branch, or a new planner after it
        var designFirst = DesignStage.Pending(t)
            || (DesignStage.Done(t) && !t.ContainsKey("plan_at") && !TaskStates.IsDirect(t) && !self);
        if (!JsonRead.Truthy(t["pr"]) || designFirst)
        {
            SetState(t, "new", Lang.L("повтор", "retry"));
        }
        else if (TaskApproval.Of(t).Plan || TaskStates.IsDirect(t) || self)
        {
            if (self)
            {
                t["direct"] = true; // the planner did it itself and already opened the PR: a new worker goes on in it
            }

            SetState(t, "approved", Lang.L("повтор: новый исполнитель", "retry: a new worker"));
        }
        else
        {
            SetState(t, "plan_review", Lang.L("повтор", "retry"));
        }

        Emit(t, "retry", Lang.L($"{id}: повтор поставлен в очередь", $"{id}: retry queued"), key: retryKey);
    }

    // The note of the goal session for a task whose session is not resumed by the retry itself: an amendment, as the goal
    // session gives them with aiflow amend. It reaches whichever session works next.
    private void PassNote(JsonObject t, JsonObject? stop)
    {
        if (JsonRead.AsString(stop?["note"]) is { Length: > 0 } note)
        {
            PostAmendment(t, AddAmendment(t, note, "cli", author: $"goal {JsonRead.Str(t["goal"])}"));
        }
    }

    // the stage the task was in before it went to the human (the last move to needs_human; a permission given while the
    // task waits is an entry without a move)
    private static string? StageBeforeHuman(JsonObject t) =>
        (t["history"] as JsonArray ?? []).OfType<JsonObject>().LastOrDefault(IsStop) is { } h
            ? JsonRead.AsString(h["from"])
            : null;

    // the text of the label from the setting "labels"
    private string Label(string name) => JsonRead.Str(Cfg["labels"]?[name]);
}
