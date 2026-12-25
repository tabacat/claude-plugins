using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;
using Aiflow.Tools;
using P = Aiflow.Queue.Prompts.Prompts;

namespace Aiflow.Queue.Dispatch;

/// <summary>The reports of the sessions, the PR checks, the plan announcement and the call of a human.</summary>
public partial class Dispatcher
{
    /// <summary>The report of the role that this task has not read yet; null otherwise.</summary>
    public JsonObject? NewReport(JsonObject t, string role)
    {
        if (Store.Report(JsonRead.Str(t["id"])) is not JsonObject rep || rep.Count == 0 || JsonRead.AsString(rep["role"]) != role
            || JsonNode.DeepEquals(rep["rid"], t["report_seen"]))
        {
            return null;
        }

        t["report_prev"] = t["report_seen"]?.DeepClone();
        t["report_seen"] = rep["rid"]?.DeepClone();
        // the session moved on: the counters of automatic resumes, reminders and limit pauses start over
        (JsonRead.Or(t["auto_resumed"], null) as JsonObject)?.Remove(role);
        (JsonRead.Or(t["nudged"], null) as JsonObject)?.Remove(role);
        t.Remove("limit_hits");
        t.Remove("api_retries");
        if (role == "planner" && JsonRead.AsString(rep["status"]) == "plan_ready")
        {
            // until this moment the planner saw the amendments (Amendments.Unplanned)
            t["plan_at"] = JsonRead.Truthy(rep["at"]) ? rep["at"]!.DeepClone() : Iso();
        }

        return rep;
    }

    /// <summary>
    /// A task without a plan opens a draft PR at the start of the work: remember it, so that the panel shows it at
    /// once. A number of another branch or a closed PR is not taken: <see cref="VerifyPr"/> checks the final report in
    /// any case.
    /// </summary>
    public void EarlyPr(JsonObject t, JsonObject rep)
    {
        if (!JsonRead.Truthy(rep["pr"]) || JsonRead.Truthy(t["pr"]) || JsonRead.Int(rep["pr"]) is not { } n)
        {
            return;
        }

        JsonObject pr;
        try
        {
            pr = Gh.Pr((int)n, "state,headRefName");
        }
        catch (AiflowError)
        {
            return;
        }

        if (JsonRead.AsString(pr["state"]) == "OPEN" && JsonRead.AsString(pr["headRefName"]) == $"ai/{JsonRead.Str(t["id"])}")
        {
            t["pr"] = n;
        }
    }

    /// <summary>
    /// The report names a PR: check that it is the PR of this task, not a typo or another number. A wrong report goes
    /// back to the session (up to two times), then to a human.
    /// </summary>
    public bool VerifyPr(JsonObject t, string role, JsonObject rep, bool plan)
    {
        var n = JsonRead.Int(rep["pr"]) ?? throw new FormatException($"invalid literal for int(): {TextTools.Quoted(JsonRead.Str(rep["pr"]))}");
        JsonObject pr;
        try
        {
            pr = Gh.Pr((int)n, "state,headRefName,isDraft,body");
        }
        catch (AiflowError)
        {
            t["report_seen"] = t["report_prev"]?.DeepClone(); // GitHub did not answer: the report is read in the next pass
            throw;
        }

        var id = JsonRead.Str(t["id"]);
        var want = $"ai/{id}";
        string problem = string.Empty, fix = string.Empty; // problem: to a human (panel, event), fix: to the session
        var state = JsonRead.Str(pr["state"]);
        var head = JsonRead.Str(pr["headRefName"]);
        if (JsonRead.AsString(pr["state"]) != "OPEN")
        {
            problem = Lang.L($"PR #{n} не открыт ({state})", $"PR #{n} is not open ({state})");
            fix = $"PR #{n} is not open ({state})";
        }
        else if (JsonRead.AsString(pr["headRefName"]) != want)
        {
            problem = Lang.L($"PR #{n} открыт из ветки {head}, а ветка задачи — {want}",
                $"PR #{n} is from the branch {head}, but the task branch is {want}");
            fix = $"PR #{n} is from the branch {head}, but the task branch is {want}";
        }
        else if (plan && !(JsonRead.AsString(JsonRead.Or(pr["body"], null)) ?? string.Empty).Contains("<!-- ai-plan", StringComparison.Ordinal))
        {
            problem = Lang.L($"в описании PR #{n} нет плана по шаблону (маркер <!-- ai-plan v1 -->)",
                $"the description of PR #{n} has no plan by the template (marker <!-- ai-plan v1 -->)");
            fix = $"the description of PR #{n} has no plan by the template (marker <!-- ai-plan v1 -->)";
        }
        else if (!plan && JsonRead.Truthy(pr["isDraft"]))
        {
            problem = Lang.L($"PR #{n} ещё draft", $"PR #{n} is still a draft");
            fix = $"PR #{n} is still a draft: run gh pr ready {n}";
        }

        if (problem.Length == 0)
        {
            (JsonRead.Or(t["bounced"], null) as JsonObject)?.Remove(role);
            if (!plan)
            {
                ShowLines(id, (int)n);
            }

            return true;
        }

        if (Count(t["bounced"] as JsonObject, role) < 2 && HeldWake(t, role))
        {
            Unread(t);
            return false;
        }

        var counts = SetDefaultObject(t, "bounced");
        counts[role] = Count(counts, role) + 1;
        Store.Log(id, new JsonObject { ["report_rejected"] = problem });
        var text = $"The report {JsonRead.Str(rep["status"])} for task {id} was rejected: {fix}. Correct this and report "
            + $"again with aiflow report {id} --role {role} and the correct PR number.";
        if (Count(counts, role) > 2 || !Wake(t, role, text, why: "report"))
        {
            ToHuman(t, Lang.L($"отчёт {role} не принят: {problem}", $"the {role} report was rejected: {problem}"), "report");
            return false;
        }

        Touch(t, role);
        Emit(t, "report_rejected", Lang.L($"{id}: отчёт {role} не принят — {problem}",
            $"{id}: the {role} report was rejected — {problem}"), key: $"rejected:{JsonRead.Str(rep["rid"])}");
        return false;
    }

    /// <summary>
    /// Writes the lines of code, tests and docs that the PR adds to the top of its description
    /// (<see cref="LineKinds.WithBlock"/>). A failure is only logged: the numbers never stop a task.
    /// </summary>
    private void ShowLines(string id, int n)
    {
        try
        {
            if (Gh.PrLines(n) is not { Found: true } lines)
            {
                Store.Log(id, new JsonObject { ["lines_failed"] = $"no files of PR #{n}" });
                return;
            }

            Gh.Forget(n); // the description of this moment, not that of the start of the pass
            var pr = Gh.Pr(n, "body,additions,deletions");
            var body = JsonRead.AsString(pr["body"]) ?? string.Empty;
            var kinds = LineKinds.Split(lines.Files, JsonRead.Int(pr["additions"]) ?? 0, JsonRead.Int(pr["deletions"]) ?? 0);
            var text = LineKinds.WithBlock(body, LineKinds.Block(kinds));
            if (text != body)
            {
                Gh.SetPrBody(n, text);
            }
        }
        catch (Exception e) when (e is AiflowError or IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Store.Log(id, new JsonObject { ["lines_failed"] = Head(e.Message, 300) });
        }
    }

    /// <summary>
    /// The planner's notes from the plan_ready report go into a file of the task: the next reports overwrite the
    /// report, and the worker needs the notes at its launch. A report without notes keeps the old ones.
    /// </summary>
    public void SaveNotes(JsonObject t, JsonObject rep)
    {
        var notes = Trimmed(JsonRead.AsString(JsonRead.Or(rep["details"], null)) ?? string.Empty);
        if (notes.Length > 0)
        {
            var path = Store.NotesPath(JsonRead.Str(t["id"]));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, AiflowJson.TextMode(notes + "\n"));
        }
    }

    /// <summary>
    /// The planner's open questions from the plan ("Open questions" of the PR description). They are kept in the task:
    /// by them the panel shows the questions instead of the approve button.
    /// </summary>
    public List<string> ReadQuestions(JsonObject t, JsonObject? pr = null)
    {
        string body;
        try
        {
            var source = pr is not null && pr.ContainsKey("body") ? pr : Gh.Pr(PrNumber(t), "body");
            body = JsonRead.AsString(JsonRead.Or(source["body"], null)) ?? string.Empty;
        }
        catch (AiflowError)
        {
            // GitHub did not answer: what was known stays
            return [.. (JsonRead.Or(t["plan_questions"], null) as JsonArray ?? []).Select(JsonRead.Str)];
        }

        var qs = PlanApproval.PlanQuestions(body);
        if (qs.Count > 0)
        {
            t["plan_questions"] = new JsonArray([.. qs.Select(q => (JsonNode)q)]);
        }
        else
        {
            t.Remove("plan_questions");
        }

        return qs;
    }

    /// <summary>
    /// The session asks to allow a protected path: remember it, the panel shows the button "Allow paths…". The paths
    /// come from the command <c>aiflow allow-path &lt;task&gt; &lt;path&gt;</c>, from quoted text with a slash and from
    /// the names after "protected path" (<see cref="ProtectedPaths.NamedPaths"/>); without them the button is shown in any case.
    /// </summary>
    public static void NotePathAsk(JsonObject t, string? said)
    {
        if (string.IsNullOrEmpty(said) || !ProtectedPaths.PathAskRegex().IsMatch(said)
            || ProtectedPaths.DeniedRegex().IsMatch(said))
        {
            return;
        }

        var asked = AllowPathArg().Matches(said).Select(m => m.Groups[1].Value).ToList();
        var quoted = QuotedPath().Matches(said).Select(m => LeadingDotSlash().Replace(m.Groups[1].Value, string.Empty));
        asked.AddRange(quoted.Where(p => p.Length > 0 && !p.EndsWith('/'))); // a whole folder without ** is not offered: files only
        asked.AddRange(ProtectedPaths.NamedPaths(said));
        asked = [.. asked.Where(p => p.Length > 0 && !p.Contains("allow-path", StringComparison.Ordinal))];
        t["path_request"] = MergePaths(t, asked);
        t["path_asked"] = true;
    }

    /// <summary>
    /// Tell the user "the plan is ready". When the plan does not have the user's amendment yet, it is not said: there
    /// is nothing to approve, the plan is about to change.
    /// </summary>
    public void AnnouncePlan(JsonObject t, string text, string key)
    {
        var e = Cur(t, "planner");
        if (e is not null)
        {
            NotePathAsk(t, Transcripts.LastWords(SessionUuid(e), 2000));
        }

        var waits = Amendments.Unplanned(t);
        if (waits.Count > 0)
        {
            t["plan_owed"] = true;
            var id = JsonRead.Str(t["id"]);
            var nums = Amendments.Numbers(waits);
            Emit(t, "plan_wait", Lang.L($"{id}: план написан, но в нём ещё нет дополнения {nums} — "
                + "планировщик вносит его. Сообщу, когда план будет готов",
                $"{id}: the plan is written, but addition {nums} is not "
                + "in it yet — the planner is adding it. I will tell you when the plan is ready"), key: key + ":wait");
            return;
        }

        t.Remove("plan_owed");
        Emit(t, "plan_ready", text + QuestionsNote(t), key: key);
    }

    /// <summary>The tail of "the plan is ready": with open questions it cannot be approved.</summary>
    public string QuestionsNote(JsonObject t)
    {
        var qs = ReadQuestions(t);
        return qs.Count > 0
            ? Lang.L($". У планировщика вопросов к вам: {qs.Count}. Пока вы на них не ответили (в PR или в чате задачи), "
                + "план одобрить нельзя",
                $". The planner has questions for you: {qs.Count}. Until you answer them (in the PR or in the task "
                + "chat), the plan cannot be approved")
            : string.Empty;
    }

    /// <summary>
    /// The task waits for a human. <paramref name="reason"/> is what happened, <paramref name="action"/> a key of
    /// <see cref="HumanCodes.WhatToDo"/>: what the human must do.
    /// </summary>
    public void ToHuman(JsonObject t, string? reason, string action = "")
    {
        ReleaseLock(t);
        var full = reason ?? string.Empty;
        var shortReason = HumanCodes.ShortReason(reason);
        var text = shortReason.Length > 0 ? shortReason : Lang.L("нужен человек", "needs you");
        if (ProtectedPaths.DeniedRegex().IsMatch(full))
        {
            action = "denied"; // Claude Code denied the action: the paths button does not help, even with the word "protected"
        }
        else if (full.ToLowerInvariant().Contains("защищ", StringComparison.Ordinal)
            || full.ToLowerInvariant().Contains("protected", StringComparison.Ordinal))
        {
            action = "paths";
            var asked = ProtectedPaths.RequestedPaths(full);
            if (asked.Count > 0)
            {
                t["path_request"] = MergePaths(t, asked); // the panel puts them into "Allow paths…"
            }
        }

        var id = JsonRead.Str(t["id"]);
        t["human_reason"] = text;
        var todo = HumanCodes.WhatToDo.ContainsKey(action) ? HumanCodes.WhatToDo[action] : string.Empty;
        t["human_action"] = todo;
        var role = P.StageRole.GetValueOrDefault(JsonRead.AsString(t["state"]) ?? string.Empty);
        // Remember the state of the session: if the human answers it and it works again, the task goes back to its
        // stage (see ContinuedByHuman).
        t["human_watch"] = new JsonObject
        {
            ["role"] = role,
            ["seen"] = role is null ? null : SState(Cur(t, role)),
            ["report"] = t["report_seen"]?.DeepClone(),
        };
        SetState(t, "needs_human", text, code: HumanCodes.Codes.ContainsKey(action) ? action : "other");
        if (JsonRead.Truthy(t["pr"]))
        {
            try
            {
                // the label is a hint in GitHub; the task is already "needs you", and the panel shows it without the label
                Gh.AddLabel(PrNumber(t), JsonRead.Str((Cfg["labels"] as JsonObject)?["needs_human"]));
            }
            catch (AiflowError e)
            {
                Store.Log(id, new JsonObject { ["label_failed"] = Head(e.Message, 300) });
            }
        }

        if (!TakeStop(t, HumanCodes.Codes.ContainsKey(action) ? action : "other", text))
        {
            CallHuman(t);
        }
    }

    // tells the user what happened with the task and what to do; note: the words of the goal session about it
    private void CallHuman(JsonObject t, string note = "")
    {
        var id = JsonRead.Str(t["id"]);
        var text = JsonRead.Str(t["human_reason"]);
        var todo = JsonRead.AsString(t["human_action"]) ?? string.Empty;
        var what = (note.Length > 0 ? Lang.L($" Сессия цели: {HumanCodes.ShortReason(note)}.", $" The goal session: {HumanCodes.ShortReason(note)}.") : string.Empty)
            + (todo.Length > 0 ? Lang.L($" Что сделать: {todo}", $" What to do: {todo}") : string.Empty);
        Emit(t, "needs_human", Lang.L($"{id}: нужен человек — {text}.{what}", $"{id}: needs you — {text}.{what}"),
            key: $"human:{Head(Iso(), 16)}:{Head(text, 40)}");
    }

    /// <summary>The PR number of the task; throws when the task has none.</summary>
    internal static int PrNumber(JsonObject t) =>
        (int)(JsonRead.Int(t["pr"]) ?? throw new FormatException($"invalid literal for int(): {TextTools.Quoted(JsonRead.Str(t["pr"]))}"));

    // the paths of path_request and the asked ones, each once, sorted
    private static JsonArray MergePaths(JsonObject t, IEnumerable<string> asked)
    {
        var all = (JsonRead.Or(t["path_request"], null) as JsonArray ?? []).Select(JsonRead.Str).Concat(asked).Distinct();
        return new JsonArray([.. TextTools.Sorted(all).Select(p => (JsonNode)p)]);
    }

    // without the white space at both ends
    private static string Trimmed(string s) => s.Trim();

    [GeneratedRegex(@"allow-path\s+[\w.\-]+\s+[`""']?([^`""'\s]+)", RegexOptions.CultureInvariant)]
    private static partial Regex AllowPathArg();

    [GeneratedRegex(@"[`""']([^`""'\s]+/[^`""'\s]*)[`""']", RegexOptions.CultureInvariant)]
    private static partial Regex QuotedPath();

    [GeneratedRegex(@"^(\./)+", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingDotSlash();
}
