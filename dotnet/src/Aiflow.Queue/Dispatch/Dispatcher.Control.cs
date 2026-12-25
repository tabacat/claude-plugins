using System.Globalization;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;
using P = Aiflow.Queue.Prompts.Prompts;

namespace Aiflow.Queue.Dispatch;

/// <summary>
/// The control of the queue: the usage limit and API failures, the queue pauses, the commands of the panel and the
/// CLI, and the pause of one task.
/// </summary>
public partial class Dispatcher
{
    /// <summary>Minutes after an API failure before the session is woken.</summary>
    public const int ApiRetryWait = 2;

    /// <summary>
    /// Wakes after an API failure in a row for one session; a new report of the session resets the count.
    /// </summary>
    public const int ApiRetryMax = 5;

    /// <summary>
    /// The CLI ended the turn with a usage-limit error, then the queue pauses. Only the error of the session counts: its
    /// messages, questions and tool lines can speak about the limits of any other service. The error of a CLI the user
    /// added can be the last lines of its output, so the same session without progress pauses the queue at most
    /// <see cref="Comments.LimitHitsMax"/> times in a row; after that it is handled as usual.
    /// </summary>
    internal bool CheckLimit(JsonObject? entry, JsonObject? t = null)
    {
        if (entry is null || entry.Count == 0)
        {
            return false;
        }

        if (!Comments.LimitRegex().IsMatch(JsonRead.AsString(Sess(entry)?["error"]) ?? string.Empty))
        {
            return false;
        }

        if ((JsonRead.Or(Q["pauses"], null) as JsonObject)?.ContainsKey("rate_limit") == true)
        {
            // the pause has begun for another session, this one is woken after it too
            if (t is not null && !JsonNode.DeepEquals((JsonRead.Or(t["limit_stopped"], null) as JsonObject)?["sid"], entry["id"]))
            {
                t["limit_stopped"] = LimitStopped(t, entry);
            }

            return true;
        }

        if (t is not null)
        {
            if (JsonNode.DeepEquals((JsonRead.Or(t["limit_stopped"], null) as JsonObject)?["sid"], entry["id"])
                && HeldWake(t, RoleOf(t, entry)))
            {
                return true; // the pause of this stop is over, and its wake is held: not a new stop
            }

            if (StoppedByLimit(t, RoleOf(t, entry), entry))
            {
                return true;
            }

            var hits = JsonRead.Or(t["limit_hits"], null) as JsonObject ?? [];
            var n = JsonNode.DeepEquals(hits["sid"], entry["id"]) ? (JsonRead.Int(hits["n"]) ?? 0) + 1 : 1;
            if (n > Comments.LimitHitsMax)
            {
                return false;
            }

            t["limit_hits"] = new JsonObject { ["sid"] = entry["id"]?.DeepClone(), ["n"] = n };
            t["limit_stopped"] = LimitStopped(t, entry);
        }

        LimitPause(null);
        return true;
    }

    private JsonObject LimitStopped(JsonObject t, JsonObject entry) =>
        new() { ["sid"] = entry["id"]?.DeepClone(), ["role"] = RoleOf(t, entry), ["at"] = Iso() };

    /// <summary>
    /// The turn of the session ended with a usage-limit error (the session journal). Then it is not a turn without a
    /// report, not a question and not a lost session: the queue pauses until the limit resets, remembers the session
    /// and wakes it after the reset itself (<see cref="ResumeAfterLimit"/>).
    /// </summary>
    internal bool StoppedByLimit(JsonObject t, string role, JsonObject? e)
    {
        if (e is null || e.Count == 0)
        {
            return false;
        }

        var hit = ApiErrors.LimitError(SessionUuid(e), _clock);
        if (hit is null)
        {
            return StoppedByApiError(t, role, e);
        }

        if (!JsonNode.DeepEquals((JsonRead.Or(t["limit_stopped"], null) as JsonObject)?["sid"], e["id"]))
        {
            t["limit_stopped"] = new JsonObject { ["sid"] = e["id"]?.DeepClone(), ["role"] = role, ["at"] = hit.At };
            Store.Log(JsonRead.Str(t["id"]), new JsonObject { ["limit"] = Head(hit.Text, 200), ["role"] = role });
        }
        else if (HeldWake(t, role))
        {
            return true; // the pause of this stop is over, and its wake is held: not a new stop
        }

        if (hit.Reset is not { } reset || reset > Now())
        {
            LimitPause(hit.Reset);
        }

        return true;
    }

    /// <summary>
    /// The turn ended with an API connection failure (no response, 5xx, overload). It is not a question to a human:
    /// after <see cref="ApiRetryWait"/> minutes the queue wakes the session itself. At most <see cref="ApiRetryMax"/>
    /// times in a row; then to a human as usual.
    /// </summary>
    internal bool StoppedByApiError(JsonObject t, string role, JsonObject e)
    {
        var hit = ApiErrors.TransientApiError(SessionUuid(e), _clock);
        if (hit is null)
        {
            return false;
        }

        var tries = SetDefaultObject(t, "api_retries");
        var eid = JsonRead.Str(e["id"]);
        var mine = JsonRead.Or(tries[eid], null) as JsonObject ?? [];
        if (JsonNode.DeepEquals(mine["error_at"], hit["at"]))
        {
            return true; // this error is handled already: the session was woken, its new turn is awaited
        }

        var n = Count(mine, "n");
        if (n >= ApiRetryMax)
        {
            return false;
        }

        if (AgeMinutes(hit["at"]) < ApiRetryWait)
        {
            return true; // wait: the connection may not be back yet
        }

        if (HeldWake(t, role) || (role == "worker" && !Withdraw(t, keepRecord: true)))
        {
            return true; // the next pass wakes it
        }

        tries[eid] = new JsonObject { ["n"] = n + 1, ["error_at"] = hit["at"]?.DeepClone() };
        var text = JsonRead.Str(hit["text"]);
        Store.Log(JsonRead.Str(t["id"]), new JsonObject { ["api_error"] = Head(text, 200), ["role"] = role });
        var state = JsonRead.AsString(t["state"]) ?? "in_progress";
        if (TryResume(t, role, state, Lang.L("сбой связи с API: " + HumanCodes.ShortReason(text, 120),
                "API connection failure: " + HumanCodes.ShortReason(text, 120)), auto: false))
        {
            Touch(t, role);
            return true;
        }

        return false;
    }

    /// <summary>
    /// The queue pauses until the limit resets (and two minutes more); an unknown reset time is
    /// <c>rate_limit_pause_minutes</c>. A new stop with a later reset extends the pause.
    /// </summary>
    internal void LimitPause(DateTimeOffset? reset)
    {
        DateTimeOffset until;
        string text;
        if (reset is { } r)
        {
            until = r + TimeSpan.FromMinutes(2);
            var local = TimeZoneInfo.ConvertTime(until, TimeZoneInfo.Local).ToString("HH:mm", CultureInfo.InvariantCulture);
            text = Lang.L($"лимит использования: очередь на паузе до {local}, потом остановленные сессии продолжат",
                $"usage limit: queue paused until {local}, then the stopped sessions continue");
        }
        else
        {
            var mins = Float(Cfg["rate_limit_pause_minutes"]) is { } m && m != 0 ? m : 30;
            until = Now() + TimeSpan.FromMinutes(mins);
            var g = mins.ToString("G", CultureInfo.InvariantCulture);
            text = Lang.L($"лимит использования: очередь на паузе на {g} мин, потом остановленные сессии продолжат",
                $"usage limit: queue paused for {g} min, then the stopped sessions continue");
        }

        var pauses = SetDefaultObject(Q, "pauses");
        if (!pauses.ContainsKey("rate_limit"))
        {
            Pause("rate_limit", null, text);
            pauses["rate_limit"]!["until"] = Time.Iso(until);
        }
        else if (pauses["rate_limit"] is JsonObject cur && JsonRead.Truthy(cur["until"])
                 && (Time.ParseIso(JsonRead.AsString(cur["until"])) ?? Now()) < until)
        {
            cur["until"] = Time.Iso(until); // another project or session learnt a later reset
        }
    }

    /// <summary>
    /// The limit pause is gone (the time passed or "Resume queue"): wake every session that stopped on it.
    /// </summary>
    internal void ResumeAfterLimit(List<JsonObject> tasks)
    {
        if ((JsonRead.Or(Q["pauses"], null) as JsonObject)?.ContainsKey("rate_limit") == true)
        {
            return;
        }

        foreach (var t in tasks)
        {
            if (JsonRead.Or(t["limit_stopped"], null) is not JsonObject ls || ls.Count == 0 || JsonRead.Truthy(t["hold"]))
            {
                continue; // a held task: its session is woken after "Resume"
            }

            var role = JsonRead.AsString(JsonRead.Or(ls["role"], null)) ?? "worker";
            var e = Cur(t, role);
            if (TaskStates.Terminal.Contains(JsonRead.AsString(t["state"]) ?? string.Empty) || e is null || e.Count == 0
                || !JsonNode.DeepEquals(e["id"], ls["sid"]) || SState(e) == "working"
                || (role == "worker" && TaskApproval.Of(t).Reviewed))
            {
                // the task moved on, the session is awake already, or its PR is approved and only waits for the merge
                t.Remove("limit_stopped");
                Store.SaveTask(t);
                continue;
            }

            if (HeldWake(t, role) || (role == "worker" && !Withdraw(t, keepRecord: true)))
            {
                Store.SaveTask(t);
                continue; // the next pass wakes it
            }

            t.Remove("limit_stopped");

            // limit_hits stay: if the "limit" was other words in the error, the session stops with them again, and
            // after LimitHitsMax times it is no longer a limit (only a new report resets them)
            var state = JsonRead.AsString(t["state"]) ?? "in_progress";
            if (TryResume(t, role, state, Lang.L("лимит использования восстановился", "the usage limit was reset"),
                    auto: false))
            {
                Touch(t, role);
                SeenAwake(Cur(t, role));
            }
            else
            {
                ToHuman(t, Lang.L("после сброса лимита использования сессию не удалось возобновить",
                    "the usage limit was reset, but the session could not be resumed"), "session");
            }

            Store.SaveTask(t);
        }
    }

    // the task goes through its stage in the same pass, and the session map was read before the wake: with the old state
    // in it the stop on the limit looks like a question to the user, or like a new stop
    private void SeenAwake(JsonObject? e)
    {
        if (Sess(e) is { } seen)
        {
            seen["state"] = "working";
            seen.Remove("error");
            seen.Remove("waitingFor");
            seen.Remove("question");
        }
    }

    /// <summary>The pauses whose time is over are lifted.</summary>
    internal void CheckPauseTimer()
    {
        var now = Now();
        var due = (JsonRead.Or(Q["pauses"], null) as JsonObject ?? [])
            .Where(p => JsonRead.Truthy(p.Value?["until"]) && now >= (Time.ParseIso(JsonRead.AsString(p.Value!["until"])) ?? now))
            .Select(p => p.Key)
            .ToList();
        if (due.Count > 0)
        {
            Unpause(due, Lang.L("пауза по лимиту закончилась, очередь продолжает",
                "the limit pause is over, the queue continues"));
        }
    }

    /// <summary>
    /// The pause of one task (the "Pause" button, <c>aiflow hold</c>): the queue does not start or wake its sessions
    /// and does not handle its reports and review; the running turn finishes. <c>aiflow unhold</c> goes on from the
    /// same place.
    /// </summary>
    internal void Hold(JsonObject t, bool on, string reason = "")
    {
        if (TaskStates.Terminal.Contains(JsonRead.AsString(t["state"]) ?? string.Empty))
        {
            return;
        }

        var id = JsonRead.Str(t["id"]);
        if (on && !JsonRead.Truthy(t["hold"]))
        {
            var hold = new JsonObject { ["at"] = Iso() };
            if (reason.Length > 0)
            {
                hold["reason"] = reason;
            }

            if (JsonRead.Truthy(t["pr"]) && JsonRead.AsString(t["pr_state"]) is not ("draft" or "merged" or "closed"))
            {
                hold[HoldAutoMergeOn] = true;
            }

            t["hold"] = hold;
            Emit(t, "held", Lang.L($"{id}: задача на паузе", $"{id}: task paused") + (reason.Length > 0 ? $" — {reason}" : ""));
            Store.SaveTask(t); // aiflow review sees the pause at once, before the slow gh call
            HoldAutoMerge(t);
        }
        else if (!on && t.Remove("hold", out var was) && JsonRead.Truthy(was))
        {
            Emit(t, "unheld", Lang.L($"{id}: задача продолжает", $"{id}: task resumed"));
        }

        Store.SaveTask(t);
    }

    /// <summary>The key of <c>hold</c>: the auto-merge of the PR is not turned off yet; each pass tries it while the task is held.</summary>
    private const string HoldAutoMergeOn = "auto_merge_on";

    // auto-merge enabled before would merge the PR on GitHub while the task is held
    private void HoldAutoMerge(JsonObject t)
    {
        if (t["hold"] is JsonObject hold && JsonRead.Truthy(hold[HoldAutoMergeOn]) && AutoMergeOff(t))
        {
            hold.Remove(HoldAutoMergeOn);
        }
    }

    /// <summary>The key of <c>queue.json</c>: the <c>cid</c> of the last command whose result is saved.</summary>
    private const string LastCommandKey = "last_command";

    /// <summary>
    /// The commands of the panel and the CLI (<c>commands.jsonl</c>). A command stays on disk until its result is: the
    /// queue is saved after each one, then the command is confirmed, so a pass that fails or stops later loses nothing.
    /// A stop between the two repeats only this command, and its <c>cid</c> in the queue tells that it is done. A
    /// command that throws is reported and not repeated; the ones after it still run.
    /// </summary>
    internal void ProcessCommands(Dictionary<string, JsonObject> byId)
    {
        while (Store.TakeCommands() is { Count: > 0 } batch)
        {
            foreach (var c in batch.OfType<JsonObject>())
            {
                var cid = JsonRead.AsString(c["cid"]);
                if (string.IsNullOrEmpty(cid) || JsonRead.AsString(Q[LastCommandKey]) != cid)
                {
                    var t = JsonRead.AsString(c["id"]) is { } id ? byId.GetValueOrDefault(id) : null;
                    try
                    {
                        ApplyCommand(c, t, byId);
                    }
                    catch (Exception e) when (e is not OutOfMemoryException)
                    {
                        CommandFailed(c, t, e);
                    }

                    if (!string.IsNullOrEmpty(cid))
                    {
                        Q[LastCommandKey] = cid;
                    }

                    Store.SaveQueue(Q);
                }

                if (!Store.ConfirmCommand(c))
                {
                    return; // the command is still in the file: the next pass removes it and applies the rest
                }
            }
        }
    }

    // one command of the panel or the CLI; t: its task, null when the command has none or the task is gone
    private void ApplyCommand(JsonObject c, JsonObject? t, Dictionary<string, JsonObject> byId)
    {
        var kind = JsonRead.AsString(c["cmd"]);
        switch (kind)
        {
            case "pause":
                Pause("manual", null, Lang.L("очередь поставлена на паузу вручную", "queue paused manually"),
                    note: JsonRead.AsString(c["reason"]) ?? string.Empty);
                break;
            case "resume":
                Resume();
                break;
            case "limit_pause" when Time.ParseIso(JsonRead.AsString(c["until"])) is { } until:
                // the service saw the Claude limit used up: the queue waits for its reset
                LimitPause(until);
                break;
            case "accept_red":
                AcceptRed();
                break;
            case "fix_base":
                WantBaseFix();
                break;
            case "amend" when t is not null:
                Amend(t, c);
                break;
            case "retry" when t is not null:
                RetryByPerson(t);
                Store.SaveTask(t);
                break;
            case "hold" or "unhold" when t is not null:
                Hold(t, kind == "hold", JsonRead.AsString(JsonRead.Or(c["reason"], null)) ?? string.Empty);
                break;
            case "approve" when t is not null:
                // the approval by the button of a notification waits for the pass, so that it can be taken back
                try
                {
                    PlanApproval.ApprovePlan(Store, JsonRead.Str(t["id"]), Gh);
                }
                catch (AiflowError e)
                {
                    var id = JsonRead.Str(t["id"]);
                    Emit(t, "error", Lang.L($"{id}: план не одобрен — {e.Message}",
                        $"{id}: the plan is not approved: {e.Message}"));
                }

                break;
            case "allow_paths" when t is not null:
                AllowPaths(t, c);
                break;
            case "rerun_script" when t is not null:
                // the rerun of the step scripts from the panel: the conditions are checked again under the pass lock
                var cmds = (JsonRead.Or(Cfg["after_merge"], null) as JsonArray ?? [])
                    .Select(x => JsonRead.Str(x)).Where(x => x.Trim().Length > 0).ToList();
                var (why, am) = AfterMerge.AfterMergeRerun(t, cmds, c["index"], _clock);
                if (why.Length == 0)
                {
                    t["after_merge"] = am;
                    Store.SaveTask(t);
                }

                break;
            case "paths_allowed" when t is not null:
                PathsAllowed(t, [.. (JsonRead.Or(c["paths"], null) as JsonArray ?? []).Select(x => JsonRead.Str(x))]);
                break;
            case "goal_rounds" when t is not null:
                GoalRounds(t, c);
                break;
            case "cancel" when t is not null:
                CancelQueued(t, c, byId);
                break;
        }
    }

    // A command that threw: the user sees which one and why, and its task goes back to its state on disk. A failure to
    // write that goes up: the pass fails and the command stays for the next one.
    private void CommandFailed(JsonObject c, JsonObject? t, Exception e)
    {
        var kind = JsonRead.Str(JsonRead.Or(c["cmd"], "?"));
        var why = Head(e is AiflowError ? e.Message : $"{e.GetType().Name}: {e.Message}", 300);
        var prefix = string.Empty;
        if (t is not null)
        {
            RestoreTask(t);
            prefix = $"{JsonRead.Str(t["id"])}: ";
            Store.Log(JsonRead.Str(t["id"]), new JsonObject { ["command_failed"] = kind, ["traceback"] = Tail(e.ToString(), 4000) });
        }

        Emit(t, "error", Lang.L($"{prefix}команда «{kind}» не выполнена — {why}", $"{prefix}the command \"{kind}\" failed: {why}"));
    }

    // The command already changed the task, and the pass stopped before it saved the queue. The mark is written together
    // with the effect of the command (MarkCommand).
    private static bool CommandApplied(JsonObject t, JsonObject c) =>
        JsonRead.AsString(c["cid"]) is { Length: > 0 } cid && JsonRead.AsString(t[TaskKeys.LastCommand]) == cid;

    private static void MarkCommand(JsonObject t, JsonObject c)
    {
        if (JsonRead.AsString(c["cid"]) is { Length: > 0 } cid)
        {
            t[TaskKeys.LastCommand] = cid;
        }
    }

    /// <summary>
    /// <c>cancel</c> from the panel while a pass held the lock: applied here, on the pass's own task objects, so that the
    /// rest of the pass keeps the cancelled state. A failure (a dependent the person did not confirm, a session that is
    /// starting) is an event; the other commands still run.
    /// </summary>
    private void CancelQueued(JsonObject t, JsonObject c, Dictionary<string, JsonObject> byId)
    {
        var id = JsonRead.Str(t["id"]);
        if (TaskStates.Terminal.Contains(JsonRead.AsString(t["state"]) ?? string.Empty))
        {
            return;
        }

        var confirmed = (JsonRead.Or(c["confirmed"], null) as JsonArray ?? []).Select(x => JsonRead.Str(x)).ToList();
        try
        {
            var r = TaskControl.CancelHeld(Store, byId, Q, [id], () => Clis, () => Gh,
                JsonRead.AsString(JsonRead.Or(c["note"], null)) ?? "aiflow cancel", _clock, JsonRead.Truthy(c["with_dependents"]), confirmed);
            if (r.Warnings.Count > 0)
            {
                Emit(t, "error", Lang.L($"{id}: снята, но: ", $"{id}: cancelled, but: ") + string.Join("; ", r.Warnings));
            }
        }
        catch (Exception e) when (e is AiflowError or IOException or UnauthorizedAccessException)
        {
            Emit(t, "error", Lang.L($"{id}: не снята — {e.Message}", $"{id}: not cancelled: {e.Message}"));
        }
    }

    /// <summary>
    /// <c>goal_rounds</c> from the panel: <c>n</c> of the command more rounds for a goal. A goal whose rounds ran out goes
    /// on as by "Retry"; the rounds given here are enough, so the retry does not add its own.
    /// </summary>
    private void GoalRounds(JsonObject t, JsonObject c)
    {
        var id = JsonRead.Str(t["id"]);
        var n = JsonRead.Int(c["n"]) ?? 0;
        if (JsonRead.AsString(t["kind"]) != "goal" || n < 1 || TaskStates.Terminal.Contains(JsonRead.AsString(t["state"]) ?? string.Empty)
            || CommandApplied(t, c))
        {
            return;
        }

        var resume = Goals.OutOfRounds(t);
        t["goal_extra_rounds"] = (JsonRead.Int(JsonRead.Or(t["goal_extra_rounds"], 0)) ?? 0) + n;
        if (resume)
        {
            t["retry_requested"] = true;
        }

        MarkCommand(t, c);
        Store.SaveTask(t);
        Emit(t, "goal_rounds_added", Lang.L($"{id}: ещё кругов: {n}", $"{id}: {n} more rounds"));
    }

    private void Resume()
    {
        // the pauses "no base branch" and "red branch" are lifted only by their condition
        var pauses = JsonRead.Or(Q["pauses"], null) as JsonObject;
        var queued = TaskStates.QueuePauses(pauses);
        var kept = TaskStates.KeptPauses(pauses).Where(queued.Contains).ToList();
        if (kept.Count > 0 && !(pauses ?? []).Any(p => TaskStates.ManualPauses.Contains(p.Key)))
        {
            // nothing to lift, and the queue stands: a "resume" swallowed silently looks like a failure
            Emit(null, "pause_kept", Lang.L("«Продолжить очередь» эту паузу не снимает: ",
                "\"Resume queue\" does not lift this pause: ") + TaskStates.KeptPauseText(kept));
        }

        Unpause(TaskStates.ManualPauses, Lang.L("очередь возобновлена", "queue resumed"));
        if (_gate.Held.Count > 0)
        {
            var names = string.Join(", ", _gate.Held.Select(Subscriptions.Name));
            Emit(null, "pause_kept", Lang.L($"шаги на подписке ждут вашего разрешения по лимиту: {names}. Кнопка «Разрешить работу» — в панели",
                $"the steps on a subscription wait for your permission at its limit: {names}. The button \"Allow the work\" is in the panel"));
        }
    }

    private void Amend(JsonObject t, JsonObject c)
    {
        var id = JsonRead.Str(t["id"]);
        if (TaskStates.Terminal.Contains(JsonRead.AsString(t["state"]) ?? string.Empty))
        {
            Emit(t, "error", Lang.L($"{id}: задача уже завершена — дополнение не принято, поставьте новую задачу",
                $"{id}: the task is already finished — the addition was not accepted; add a new task"));
            return;
        }

        var text = JsonRead.AsString(JsonRead.Or(c["text"], null)) ?? string.Empty;
        if (text.Trim().Length == 0 || CommandApplied(t, c))
        {
            return;
        }

        var source = JsonRead.AsString(JsonRead.Or(c["source"], null)) ?? "cli";
        var item = AddAmendment(t, text, source, author: JsonRead.AsString(c["author"]));
        MarkCommand(t, c);
        Store.SaveTask(t); // before the slow gh call: a stop during it must not add the amendment again

        try
        {
            if (JsonRead.AsString(item["source"]) is "cli" or "panel")
            {
                PostAmendment(t, item); // external events keep their history in their source
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // the amendment is accepted already: only its comment is missing in the PR
            Store.Log(id, new JsonObject { ["amend_comment_failed"] = Head(e.Message, 300) });
        }

        Store.SaveTask(t);
    }

    private void AllowPaths(JsonObject t, JsonObject c)
    {
        // the permission from the panel while a pass ran: applied here, under the pass lock
        var paths = (JsonRead.Or(c["paths"], null) as JsonArray ?? [])
            .Select(x => JsonRead.Str(x)).Where(x => x.Trim().Length > 0).ToList();
        if (TaskStates.Terminal.Contains(JsonRead.AsString(t["state"]) ?? string.Empty) || paths.Count == 0)
        {
            return;
        }

        if (ProtectedPaths.ApplyAllowedPaths(Store, t, paths, _clock))
        {
            RetryByPerson(t);
            Store.SaveTask(t);
        }
        else
        {
            PathsAllowed(t, paths);
        }
    }

    /// <summary>
    /// <c>paths_allowed</c>: the task is not in "needs human": its session asked for a permission and waits for the
    /// answer in the chat. The step of the task tells it (<see cref="TellPaths"/>).
    /// </summary>
    internal void PathsAllowed(JsonObject t, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0 || TaskStates.Terminal.Contains(JsonRead.AsString(t["state"]) ?? string.Empty))
        {
            return;
        }

        var all = (JsonRead.Or(t[TaskKeys.PathsToTell], null) as JsonArray ?? []).Select(JsonRead.Str).Concat(paths).Distinct();
        t[TaskKeys.PathsToTell] = new JsonArray([.. all.Select(p => (JsonNode)p)]);
        Store.SaveTask(t);
    }

    /// <summary>
    /// Tells the session which protected paths the user (or, for a task of a goal, aiflow itself) allowed; a session
    /// that works finds it out itself. True: the session was woken in this pass.
    /// </summary>
    private bool TellPaths(JsonObject t)
    {
        if (JsonRead.Or(t[TaskKeys.PathsToTell], null) is not JsonArray paths)
        {
            return false;
        }

        var role = JsonRead.AsString(t["state"]) == DesignStage.State ? DesignStage.Role
            : Cur(t, "worker") is not null ? "worker" : "planner";
        if (TaskStates.Terminal.Contains(JsonRead.AsString(t["state"]) ?? string.Empty) || SState(Cur(t, role)) == "working")
        {
            t.Remove(TaskKeys.PathsToTell);
            return false;
        }

        if (HeldWake(t, role) || (role == "worker" && !Withdraw(t)))
        {
            return false; // the next pass tells it
        }

        if (!Wake(t, role, P.PathsAllowedPrompt(t, Cfg, [.. paths.Select(JsonRead.Str)]), why: "paths"))
        {
            return false; // the next pass tells it
        }

        t.Remove(TaskKeys.PathsToTell);
        t.Remove("waits");
        Touch(t, role);
        return true;
    }

    /// <summary>A config value (a number or its text) as a number; null when it is empty, 0 or not a number.</summary>
    private static double? Float(JsonNode? node)
    {
        if (!JsonRead.Truthy(node))
        {
            return null;
        }

        if (node is JsonValue v && v.TryGetValue<double>(out var d))
        {
            return d;
        }

        return double.TryParse(JsonRead.Str(node), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }
}
