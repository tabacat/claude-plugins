using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Queue.Review;
using Aiflow.Tools;
using P = Aiflow.Queue.Prompts.Prompts;

namespace Aiflow.Queue.Dispatch;

/// <summary>The review queue, the review that aiflow starts itself, and the stages ready and in_review.</summary>
public partial class Dispatcher
{
    /// <summary>The files of the task's PR (cached by commit); null: they could not be read.</summary>
    public HashSet<string>? ChangedFiles(JsonObject t)
    {
        string? sha;
        try
        {
            sha = JsonRead.AsString(Gh.Pr(PrNumber(t), "headRefOid")["headRefOid"]);
        }
        catch (AiflowError)
        {
            return null;
        }

        var cached = JsonRead.Or(t["files_cache"], null) as JsonObject ?? [];
        if (!string.IsNullOrEmpty(sha) && JsonRead.AsString(cached["sha"]) == sha)
        {
            return [.. (JsonRead.Or(cached["files"], null) as JsonArray ?? []).Select(JsonRead.Str)];
        }

        var files = Gh.PrFiles(PrNumber(t));
        if (files is not null && !string.IsNullOrEmpty(sha))
        {
            t["files_cache"] = new JsonObject
            {
                ["sha"] = sha,
                ["files"] = new JsonArray([.. TextTools.Sorted(files).Select(f => (JsonNode)f)]),
            };
        }

        return files;
    }

    /// <summary>PRs with shared files are reviewed one at a time (<c>review_shared_files: in_turn</c>).</summary>
    public bool SharedFilesInTurn() => JsonRead.AsString(Cfg["review_shared_files"]) == "in_turn";

    /// <summary>
    /// The PR can be taken to review now. Nothing under review: yes. Otherwise, when there is room
    /// (<c>review_concurrency</c>). With <c>review_shared_files: in_turn</c> also only when the PR shares no file with the
    /// PRs under review nor with those that wait in the queue before it. By default shared files do not hold a review.
    /// </summary>
    public bool ReviewFree(JsonObject t, JsonArray locks, IReadOnlyList<JsonObject>? waiting = null)
    {
        var others = Others(t, locks, waiting);
        if (others.Count == 0)
        {
            return true;
        }

        if (Busy(locks) >= ReviewLimit)
        {
            return false;
        }

        if (!SharedFilesInTurn())
        {
            return true;
        }

        var mine = ChangedFiles(t);
        if (mine is null)
        {
            return false; // the files are unknown: count them as shared
        }

        foreach (var o in others)
        {
            var theirs = JsonRead.Truthy(o["pr"]) ? ChangedFiles(o) : null;
            if (theirs is null || mine.Overlaps(theirs))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The task whose shared files make the PR wait though there is room. No room: null.</summary>
    public string? ReviewBlocker(JsonObject t, JsonArray locks, IReadOnlyList<JsonObject>? waiting = null)
    {
        if (Busy(locks) >= ReviewLimit || !SharedFilesInTurn())
        {
            return null;
        }

        var mine = ChangedFiles(t);
        foreach (var o in Others(t, locks, waiting))
        {
            var theirs = JsonRead.Truthy(o["pr"]) ? ChangedFiles(o) : null;
            if (mine is null || theirs is null || mine.Overlaps(theirs))
            {
                return JsonRead.Str(o["id"]);
            }
        }

        return null;
    }

    /// <summary>
    /// The review queue: in the order the PRs became ready, up to <c>review_concurrency</c> at once (with
    /// <c>review_shared_files: in_turn</c> only PRs without shared files at the same time). A PR whose next turn is held
    /// takes no place among them.
    /// </summary>
    public void ScheduleReviews(List<JsonObject> tasks, Dictionary<string, JsonObject> byId)
    {
        var locks = new JsonArray([.. (JsonRead.Or(Q["review_locks"], null) as JsonArray ?? [])
            .Where(i => JsonRead.AsString(byId.GetValueOrDefault(JsonRead.Str(i))?["state"]) == "in_review")
            .Select(i => i?.DeepClone())]);
        Q["review_locks"] = locks;
        var limit = ReviewLimit;
        var ready = tasks.Where(t => JsonRead.AsString(t["state"]) == "ready" && !JsonRead.Truthy(t["hold"]))
            .OrderBy(t => JsonRead.AsString(JsonRead.Or(t["ready_at"], null)) ?? string.Empty, StringComparer.Ordinal)
            .ToList();
        var skipped = new List<JsonObject>();
        foreach (var t in ready)
        {
            if (Busy(locks) >= limit)
            {
                HeldReview(t); // there is no place for it, but the panel says what it waits for besides
                continue;
            }

            if (SState(Cur(t, "worker")) == "working" || !ReviewFree(t, locks, skipped))
            {
                // the session has not ended its turn, or the PR shares files with a running review: the panel says
                // whom it waits for
                var wait = ReviewBlocker(t, locks, skipped);
                if (JsonRead.AsString(t["review_wait"]) != wait)
                {
                    t["review_wait"] = wait;
                    Store.SaveTask(t);
                }

                skipped.Add(t);
                continue;
            }

            if (HeldReview(t))
            {
                if (t.Remove("review_wait"))
                {
                    Store.SaveTask(t);
                }

                skipped.Add(t);
                continue;
            }

            // a round that aiflow starts turns auto-merge off itself; a woken worker must not find it on
            var woke = StartAutoReview(t)
                || (!HeldWorker(t) && Withdraw(t, keepRecord: true) && WakeForReview(t, P.ReviewPrompt(t, Cfg), "review"));
            if (woke)
            {
                t.Remove("review_wait");
                locks.Add(JsonRead.Str(t["id"]));
                if (!JsonRead.Truthy(t["auto_review"]))
                {
                    Touch(t, "worker");
                }

                SetState(t, "in_review");
            }
            else
            {
                skipped.Add(t);
            }

            Store.SaveTask(t);
        }
    }

    /// <summary>
    /// Wakes the worker for the review; when that fails, launches a new one with the task context. The caller asks
    /// <see cref="HeldWorker"/> first; false can also mean that the new one is held (<see cref="IsHeld"/>).
    /// </summary>
    public bool WakeForReview(JsonObject t, string prompt, string why)
    {
        if (Wake(t, "worker", prompt, why))
        {
            return true;
        }

        var (model, effort) = Models.WorkerChoice(Cfg, t);
        if (HeldLaunch(t, "worker", model) || !Launch(t, "worker", prompt + "\n\nTask context: " + P.WorkerPrompt(Store, t, Cfg), model, effort))
        {
            return false;
        }

        if (Cur(t, "worker") is { } e)
        {
            e["why"] = why;
        }

        return true;
    }

    /// <summary>
    /// Starts <c>aiflow review</c> itself without waking the model. Only when the PR branch is not behind the base:
    /// then no merge and no test run are needed before the review (CI runs them anyway). Behind, or unknown: the worker
    /// is woken.
    /// </summary>
    public bool StartAutoReview(JsonObject t)
    {
        if (Cfg.ContainsKey("auto_review") && !JsonRead.Truthy(Cfg["auto_review"]))
        {
            return false;
        }

        var e = Cur(t, "worker");
        var cwd = JsonRead.AsString(JsonRead.Or(e?["cwd"], Sess(e)?["cwd"]));
        if (string.IsNullOrEmpty(cwd) || !Directory.Exists(cwd))
        {
            return false; // the review reads the code from the task's work folder
        }

        string? head;
        try
        {
            head = JsonRead.AsString(Gh.Pr(PrNumber(t), "headRefOid")["headRefOid"]);
        }
        catch (AiflowError)
        {
            return false;
        }

        if (string.IsNullOrEmpty(head) || Gh.Behind(BaseBranch, head) != 0)
        {
            return false;
        }

        var pid = Spawners.SpawnReview(Store, t, cwd);
        if (pid is null or 0)
        {
            return false;
        }

        t["auto_review"] = new JsonObject { ["pid"] = pid, ["at"] = Iso(), ["head"] = head };
        Store.Log(JsonRead.Str(t["id"]), new JsonObject { ["auto_review"] = t["auto_review"]!.DeepClone() });
        return true;
    }

    /// <summary>The review that aiflow started itself. True: it still runs, or its result was just handled.</summary>
    public bool WatchAutoReview(JsonObject t)
    {
        if (JsonRead.Or(t["auto_review"], null) is not JsonObject info)
        {
            return false;
        }

        var id = JsonRead.Str(t["id"]);
        var rv = Store.Review(id) as JsonObject ?? [];
        var finished = Time.After(JsonRead.AsString(rv["at"]), JsonRead.AsString(info["at"]))
            || (JsonNode.DeepEquals(rv["at"], info["at"]) && JsonRead.Truthy(rv["status"]));
        if (!finished)
        {
            if (ProcessInfo.OwnerAlive(info) != 0 || AgeMinutes(info["at"]) < 1)
            {
                return true; // it runs: the worker session idles meanwhile, and that is normal
            }

            if (HeldWorker(t) || !Withdraw(t, keepRecord: true))
            {
                return true; // the process could enable auto-merge before it ended
            }

            t.Remove("auto_review"); // the process is gone without a result: the worker takes the review
            Store.Log(id, new JsonObject { ["auto_review_lost"] = info });
            if (!WakeForReview(t, P.ReviewPrompt(t, Cfg), "review"))
            {
                if (IsHeld(t))
                {
                    t["auto_review"] = info; // the session could not go on, and a new one is held
                    return true;
                }

                ToHuman(t, Lang.L("ревью не запустилось, а исполнителя не удалось разбудить",
                    "the review did not start, and the worker could not be woken"), "session");
            }
            else
            {
                Touch(t, "worker");
            }

            return true;
        }

        var status = JsonRead.AsString(rv["status"]);
        var forWorker = status is "changes_requested" or "ci_failed" or "merge_conflict" or "human_input";
        if (forWorker && HeldWorker(t))
        {
            return true; // the result waits in review.json
        }

        t.Remove("auto_review");
        if (forWorker)
        {
            // the model has work to do: the worker is woken with the result, and it leads the cycle from here
            var why = status switch
            {
                "ci_failed" => "ci",
                "merge_conflict" => "conflict",
                _ => "review_fix",
            };
            if (WakeForReview(t, P.ReviewResultPrompt(Store, t, Cfg, status!), why))
            {
                Touch(t, "worker");
            }
            else if (IsHeld(t))
            {
                t["auto_review"] = info; // the session could not go on, and a new one is held
            }
            else
            {
                ToHuman(t, Lang.L($"ревью: {status}, а исполнителя не удалось разбудить",
                    $"review: {status}, and the worker could not be woken"), "session");
            }

            return true;
        }

        return false; // the final statuses come with a report: the usual branch handles them
    }

    /// <summary>
    /// The CI summary (<c>ci</c>) and the jobs one by one (<c>ci_checks</c>, for the checks window). <c>ci_checks</c>
    /// stays after the review too. No checks yet: no field.
    /// </summary>
    public void RecordCi(JsonObject t, JsonObject pr)
    {
        var rollup = pr["statusCheckRollup"] as JsonArray;
        var head = JsonRead.AsString(pr["headRefOid"]);
        t["ci"] = Ci.Summary(rollup, head);
        if (!JsonRead.Truthy(rollup))
        {
            return; // no checks in this pass: the earlier ones (if any) stay
        }

        var repo = Gh.RepoUrl();
        t["ci_checks"] = Ci.Checks(rollup, head, string.IsNullOrEmpty(repo) ? null : $"{repo}/pull/{JsonRead.Str(t["pr"])}/checks");
    }

    /// <summary>The PR waits for the review: merged, closed, or the worker already started the review itself.</summary>
    public void AdvReady(JsonObject t)
    {
        var pr = Gh.Pr(PrNumber(t), "state,headRefOid,statusCheckRollup");
        RecordCi(t, pr);
        var state = JsonRead.AsString(pr["state"]);
        if (state == "MERGED")
        {
            FinishMerged(t);
        }
        else if (state == "CLOSED")
        {
            CancelClosed(t);
        }
        else if (ReviewRunning(t))
        {
            // The review already runs: the worker started it itself (after a failure it did not wait to be woken).
            // Otherwise the task would count as "waits for review" while the reviewer works, and nobody would read
            // the result of the round.
            var locks = SetDefaultArray(Q, "review_locks");
            var id = JsonRead.Str(t["id"]);
            if (!locks.Any(x => JsonRead.AsString(x) == id))
            {
                locks.Add(id);
            }

            t.Remove("review_wait");
            SetState(t, "in_review", Lang.L("ревью запустил исполнитель", "the worker started the review"));
        }
    }

    /// <summary><c>aiflow review</c> of this task runs now: it writes its phase to phase.json while it works.</summary>
    public bool ReviewRunning(JsonObject t)
    {
        var ph = AiflowJson.Read(Path.Combine(Store.Runs, JsonRead.Str(t["id"]), "phase.json"));
        return JsonRead.Truthy(ph) && ProcessInfo.OwnerAlive(ph) != 0;
    }

    /// <summary>The review round: its report, the PR labels and CI, and the state of the worker session.</summary>
    public void AdvInReview(JsonObject t)
    {
        var id = JsonRead.Str(t["id"]);
        var pr = Gh.Pr(PrNumber(t), "state,labels,headRefOid,statusCheckRollup,reviews");
        RecordCi(t, pr);
        // the board step "Merge": the reviewer approved exactly this commit, and its CI is not red
        var approval = TaskApproval.Of(t);
        approval.StopAwaitingMerge();
        var prState = JsonRead.AsString(pr["state"]);
        if (prState == "MERGED")
        {
            FinishMerged(t);
            return;
        }

        if (prState == "CLOSED")
        {
            ReleaseLock(t);
            CancelClosed(t);
            return;
        }

        var labels = (pr["labels"] as JsonArray ?? []).Select(lb => JsonRead.AsString(lb?["name"])).ToHashSet();
        NoteReviewRound(t);
        if (WatchAutoReview(t))
        {
            return;
        }

        var head = pr["headRefOid"];
        var rep = NewReport(t, "worker");
        if (rep is not null)
        {
            var st = JsonRead.AsString(rep["status"]);
            var summary = JsonRead.AsString(rep["summary"]) ?? string.Empty;
            if (st != "error")
            {
                t.Remove("review_retried"); // the round passed: the next failure is retried by itself again
            }

            if (st == "approved")
            {
                // the approved commit is the one the round reviewed, not the head of the PR at this moment
                if (ApprovalOf(t, head) is not { } record)
                {
                    if (!Withdraw(t))
                    {
                        t["report_seen"] = t["report_prev"]?.DeepClone(); // the report is read again in the next pass
                        return;
                    }

                    ReviewAgain(t, Lang.L("одобрение не относится к текущему коммиту PR: ещё раунд ревью",
                        "the approval is not for the current commit of the PR: one more review round"));
                    return;
                }

                GrantApproval(t, record);
            }
            else if (st == "paused")
            {
                // the queue is paused: the merge waits. The PR goes back to its place in the review queue; after the
                // pause the worker is woken again, and the approved diff is not reviewed a second time
                ReleaseLock(t);
                ForgetApproval(t);
                var reasons = (Store.Review(id) as JsonObject)?["reasons"] as JsonArray ?? [];
                if (reasons.Any(r => JsonRead.AsString(r) == "task_hold")) // the reasons are in review.json
                {
                    SetState(t, "ready", Lang.L("ревью отложено: задача была на паузе", "review postponed: the task was on hold"));
                }
                else
                {
                    var limit = reasons.Any(r => JsonRead.AsString(r) == ReviewTexts.LimitApproval);
                    SetState(t, "ready", limit
                        ? Lang.L("ревью отложено: лимит ревьюера ждёт разрешения", "review postponed: the limit of the reviewer waits for a permission")
                        : Lang.L("ревью отложено: очередь на паузе", "review postponed: queue paused"));
                }

                return;
            }
            else if (st == "ci_rerun")
            {
                // CI failed on the runner, not on the code: the review reran the failed jobs. The worker is not woken:
                // the PR goes back to the review queue, and the next review waits for the new build
                ReleaseLock(t);
                SetState(t, "ready", Lang.L("CI упал из-за раннера: задания перезапущены, ревью повторится",
                    "CI failed on the runner: jobs rerun, the review runs again"));
                var why = HumanCodes.ShortReason(summary, 300);
                Emit(t, "retry", why.Length > 0 ? why : Lang.L("CI перезапущен", "CI rerun"),
                    key: $"cirerun:{JsonRead.Str(rep["rid"])}");
                return;
            }
            else if (st == "error" && !JsonRead.Truthy(t["review_retried"]))
            {
                // a failure of the tool (the reviewer did not answer, a shutdown stopped it), not of the code: retried
                // once by itself, and only a second failure in a row goes to a human
                t["review_retried"] = true;
                t.Remove("auto_review");
                ReleaseLock(t);
                SetState(t, "ready", Lang.L("сбой ревью: повтор", "review failed: retry"));
                Emit(t, "retry", Lang.L(
                    $"{id}: сбой ревью ({HumanCodes.ShortReason(summary.Length > 0 ? summary : "ошибка", 80)}) — повторяю сам",
                    $"{id}: review failed ({HumanCodes.ShortReason(summary.Length > 0 ? summary : "error", 80)}) — retrying it myself"),
                    key: $"autoretry:{JsonRead.Str(rep["rid"])}");
                return;
            }
            else if (st == "no_ci" && CheckGithub(force: true))
            {
                // no builds because of a GitHub outage, not because of the project's CI: the review waits for the end
                // of the outage at its place in the queue
                ReleaseLock(t);
                SetState(t, "ready", Lang.L("ревью отложено: сбой GitHub", "review postponed: GitHub outage"));
                return;
            }
            else if (st is "limit_reached" or "error" or "no_ci" or "already_closed" or "blocked")
            {
                // "blocked" is a session that asks for a decision, or a round whose merge waits for a person's review
                var rv = Store.Review(id) as JsonObject;
                var changesRequested = st == "blocked" && JsonRead.AsString(rv?["status"]) == "blocked"
                    && JsonRead.AsString(rv!["message"]) == summary;
                var action = st == "limit_reached" && summary.Contains("CI", StringComparison.Ordinal) ? "ci"
                    : changesRequested ? "changes_requested"
                    : HumanCodes.ReviewActions[st];
                ToHuman(t, summary.Length > 0 ? summary : Lang.L($"ревью: {st}", $"review: {st}"), action);
                return;
            }
        }

        if (labels.Contains(Label("needs_human")))
        {
            ToHuman(t, Lang.L("PR помечен needs-human", "the PR has the needs-human label"), "label");
            return;
        }

        if (approval.Reviewed && !approval.IsFor(head))
        {
            if (ApprovalOf(t, head) is not null)
            {
                ForgetApproval(t); // a round approved the new commit already: its report comes
            }
            else if (!Withdraw(t))
            {
                return;
            }
            else if (!ReviewRunning(t))
            {
                ReviewAgain(t, Lang.L("в PR новый коммит после одобрения: ещё раунд ревью",
                    "the PR has a new commit after the approval: one more review round"));
                return;
            }
        }

        if (approval.Reviewed)
        {
            if (ReviewedAfterApproval(t, pr))
            {
                if (Withdraw(t, keepRecord: true))
                {
                    ReviewAgain(t, Lang.L("новое ревью человека после одобрения: ещё раунд ревью",
                        "a person reviewed the PR after the approval: one more review round"));
                }

                return;
            }

            var failed = (pr["statusCheckRollup"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(c => (JsonRead.AsString(JsonRead.Or(c["conclusion"], JsonRead.Or(c["state"], null))) ?? string.Empty)
                    .ToUpperInvariant() is "FAILURE" or "ERROR" or "TIMED_OUT" or "CANCELLED")
                .Select(c => JsonRead.Str(JsonRead.Or(c["name"], c["context"])))
                .ToList();
            if (failed.Count == 0)
            {
                approval.AwaitMerge();
            }

            if (failed.Count > 0 && !JsonNode.DeepEquals(t["ci_wake"], head))
            {
                if (HeldWake(t, "worker") || !Withdraw(t))
                {
                    return;
                }

                if (Wake(t, "worker", P.CiFixPrompt(t, failed), why: "ci"))
                {
                    t["ci_wake"] = head?.DeepClone();
                    Touch(t, "worker");
                }
                else
                {
                    ToHuman(t, Lang.L("после одобрения упал CI, а сессию worker'а не удалось разбудить",
                        "CI went red after approval, and the worker session could not be woken"), "session");
                }
            }
            else if (AgeMinutes(JsonRead.Or(approval.ReviewedAt, t["state_at"])) > MergeWaitMinutes)
            {
                // approved but not merged (auto-merge is off, the branch protection waits for an approval): the review
                // queue is not held. When the PR is merged, the task closes by itself from needs_human.
                var wait = JsonRead.Str(JsonRead.Or(Cfg["merge_wait_minutes"], 60));
                var n = JsonRead.Str(t["pr"]);
                ToHuman(t, Lang.L($"PR #{n} одобрен, но не смержен за {wait} мин",
                    $"PR #{n} is approved but not merged within {wait} min"), "merge");
            }

            return;
        }

        var e = Cur(t, "worker");
        var lastReview = JsonRead.Or((Store.Review(id) as JsonObject)?["at"], t["state_at"]);
        var s = SState(e);
        if (s is "failed" or "stopped")
        {
            if (!CheckLimit(e, t))
            {
                Lost(t, "worker", "in_review", Lang.L($"сессия {s}", $"session {s}"),
                    Lang.L("сессия worker'а завершилась во время ревью", "the worker session ended during the review"));
            }
        }
        else if (e is not null && s is null && AgeMinutes(JsonRead.Or(e["resumed_at"], e["started_at"])) > 10
            && AgeMinutes(lastReview) > 10)
        {
            Lost(t, "worker", "in_review", Lang.L("сессия пропала", "session gone"),
                Lang.L("сессия worker'а пропала во время ревью",
                    "the worker session is gone during the review"));
        }
        else if (s == "done" && AgeMinutes(lastReview) > 5 && AgeMinutes(t["state_at"]) > 5)
        {
            Nudge(t, "worker", "in_review", Lang.L("worker закончил ход, не доведя ревью до итогового статуса",
                "the worker ended its turn before the review reached a final status"));
        }
        else if (s == "blocked")
        {
            Blocked(t, "worker", e!);
        }
        else if (s == "working" && !Fresh(e) && !HungBackground(t, "worker"))
        {
            // The session is "busy", but that does not mean the review runs: it could end its turn and wait for a
            // background command that hung. The longest honest idle is the wait for CI plus three reviewer attempts.
            var ciTimeout = Number(Cfg["ci_timeout_minutes"]);
            var limit = (ciTimeout == 0 ? 45 : ciTimeout) + 60;
            var quiet = new List<double> { AgeMinutes(lastReview), AgeMinutes(t["state_at"]) };
            if (Transcripts.AgeMinutes(SessionUuid(e), _clock) is { } written)
            {
                quiet.Add(written);
            }

            if (quiet.Min() > limit)
            {
                var min = IntText(quiet.Min());
                ToHuman(t, Lang.L($"ревью не двигается {min} мин, хотя сессия числится занятой",
                    $"the review has not moved for {min} min, though the session is marked busy"), "stall");
            }
        }
    }

    /// <summary>
    /// An event in the feed about the result of a review visit: a red PR build, the reviewer's findings, the approval.
    /// A result after which the task goes to a human or the review repeats by itself writes its own event (needs_human,
    /// retry). No system notification: nothing is needed from the user here.
    /// </summary>
    public void NoteReviewRound(JsonObject t)
    {
        var rv = Store.Review(JsonRead.Str(t["id"])) as JsonObject ?? [];
        var at = JsonRead.AsString(rv["at"]);
        var status = JsonRead.AsString(rv["status"]);
        if (string.IsNullOrEmpty(at) || !Time.After(at, JsonRead.AsString(t["state_at"])))
        {
            return; // the result of an earlier visit to the review: the task went back to the queue since
        }

        // the review runs as its own process and cannot emit: the outside comments it saw come through review.json
        foreach (var f in (JsonRead.Or(rv["foreign_comments"], null) as JsonArray ?? []).OfType<JsonObject>())
        {
            EmitForeign(t, f);
        }

        var tid = JsonRead.Str(t["id"]);
        var pr = JsonRead.Str(t["pr"]);
        var rnd = rv["round"];
        var (ru, en) = JsonRead.Truthy(rnd) ? ($", раунд {JsonRead.Str(rnd)}", $", round {JsonRead.Str(rnd)}") : (string.Empty, string.Empty);
        string text;
        switch (status)
        {
            case "changes_requested":
                var comments = (JsonRead.Or(rv["comments"], null) as JsonArray ?? []).OfType<JsonObject>().ToList();
                var blocking = comments.Count(c => JsonRead.AsString(c["severity"]) == "blocking");
                text = Lang.L($"{tid}: ревью{ru}: замечаний {comments.Count}, из них блокирующих {blocking} — исполнитель правит",
                    $"{tid}: review{en}: {comments.Count} findings, {blocking} of them blocking — the worker corrects them");
                break;
            case "ci_failed":
                var failed = string.Join(", ", (JsonRead.Or(rv["failed"], null) as JsonArray ?? []).Take(3)
                    .Where(JsonRead.Truthy).Select(JsonRead.Str));
                var named = failed.Length > 0 ? $" ({failed})" : string.Empty;
                text = Lang.L($"{tid}: сборка PR #{pr} красная{named} — исполнитель чинит",
                    $"{tid}: the build of PR #{pr} is red{named} — the worker corrects it");
                break;
            case "merge_conflict":
                text = Lang.L($"{tid}: PR #{pr} конфликтует с базовой веткой — исполнитель обновляет ветку",
                    $"{tid}: PR #{pr} conflicts with the base branch — the worker updates the branch");
                break;
            case "human_input":
                text = Lang.L($"{tid}: в PR #{pr} комментарий человека — исполнитель отвечает на него",
                    $"{tid}: PR #{pr} has a comment from a human — the worker answers it");
                break;
            case "approved":
                text = Lang.L($"{tid}: ревьюер одобрил PR #{pr}{ru}", $"{tid}: the reviewer approved PR #{pr}{en}");
                break;
            default:
                return;
        }

        Emit(t, "review", text, key: $"review:{at}");
    }

    // the setting review_concurrency, at least 1
    private long ReviewLimit => Math.Max(1, Count(Cfg, "review_concurrency"));

    // the setting merge_wait_minutes; 60 when it is not set or 0
    private double MergeWaitMinutes => Number(Cfg["merge_wait_minutes"]) is var m && m != 0 ? m : 60;

    // the places of the review queue in use
    private int Busy(JsonArray locks) => locks.Count(i => !_heldTasks.Contains(JsonRead.Str(i)));

    // the tasks under review other than t, then the ones that wait before it
    private List<JsonObject> Others(JsonObject t, JsonArray locks, IReadOnlyList<JsonObject>? waiting)
    {
        var id = JsonRead.Str(t["id"]);
        var others = locks.Select(JsonRead.Str).Where(i => i != id && ById.ContainsKey(i)).Select(i => ById[i]).ToList();
        others.AddRange(waiting ?? []);
        return others;
    }

    // the PR was closed without a merge: the task is cancelled
    private void CancelClosed(JsonObject t)
    {
        var id = JsonRead.Str(t["id"]);
        var pr = JsonRead.Str(t["pr"]);
        SetState(t, "cancelled", Lang.L("PR закрыт", "PR closed"));
        Emit(t, "cancelled", Lang.L($"{id}: PR #{pr} закрыт, задача снята", $"{id}: PR #{pr} closed, task cancelled"),
            key: "cancelled");
    }
}
