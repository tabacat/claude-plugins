using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Queue.Prompts;

public static partial class Prompts
{
    /// <summary><c>STAGE_ROLE</c>: the role of the session of each working state.</summary>
    public static readonly IReadOnlyDictionary<string, string> StageRole = new Dictionary<string, string>
    {
        ["planning"] = "planner",
        ["discussing"] = "planner",
        ["goal_working"] = "planner",
        ["answered"] = "planner",
        ["in_progress"] = "worker",
        ["in_review"] = "worker",
    };

    /// <summary><c>RESUME_FINISH</c>: how a resumed session finishes, by state; <c>{id}</c> and <c>{pr}</c> are filled in.</summary>
    public static readonly IReadOnlyDictionary<string, string> ResumeFinish = new Dictionary<string, string>
    {
        ["discussing"] = "Continue the discussion with the user. Open a PR only when you agree. The result is aiflow report "
            + "{id} --role planner (plan_ready or done), as in the first message of this session.",
        ["goal_working"] = "Complete the round you were deciding: queue its tasks with aiflow enqueue --goal {id} if you did "
            + "not yet, and report aiflow report {id} --role planner (round, done or blocked), as in the first "
            + "message of this session.",
        ["planning"] = "Complete the route that you selected and report aiflow report {id} --role planner (plan_ready, "
            + "delegate, ready_for_review or done), as in the first message of this session.",
        ["interactive"] = "This task is interactive: if you were in the middle of a step, complete it, tell the user what "
            + "is ready and end your turn. Report only when the user decides how to finish, as in your "
            + "first message. Processes started with aiflow serve keep running: check them with "
            + "aiflow serve {id} --list.",
        ["in_progress"] = "Complete the implementation and report aiflow report {id} --role worker --status ready_for_review "
            + "(or --status done for a task without a plan and without repository changes), as in your instructions.",
        ["in_review"] = "Continue the review cycle of PR #{pr} (aiflow review --pr {pr}) until a final status, as in your "
            + "instructions.",
    };

    /// <summary><c>planner_prompt</c>: the first message of the planner of a task.</summary>
    public static string PlannerPrompt(Store store, JsonObject t, JsonObject cfg)
    {
        var tid = JsonRead.Str(t["id"]);
        var noCheck = JsonRead.Str(JsonRead.Or(cfg["plan_check"], "off")).ToLowerInvariant() == "off";
        return WithSearchRule(
            $"aiflow task {tid}: {Get(t, "title")}\n"
            + TaskText(store, t) + UserMessageNote(t)
            + $"Base branch: {JsonRead.Str(cfg["base_branch"])}. Task branch: ai/{tid}.\n"
            + DepsNote(store, t) + SplitNote(store, t) + NeighboursNote(store, tid) + GoalNote(store, t, cfg, "planner")
            + PlannerProtectedNote(t, cfg)
            + (JsonRead.Truthy(t["interactive"])
                ? "This task is interactive: the worker works on it together with the user in its session. Do not take the "
                  + "route \"do it yourself\": make a plan or delegate.\n"
                : string.Empty)
            + "First assess the task (section \"Task assessment\" of your instructions) and select one route:\n"
            + $"- complex: read the plan rules ({AiflowPaths.PlannerPlanMd()}) and make a draft PR with a plan. Then run "
            + $"aiflow report {tid} --role planner --status plan_ready "
            + "--pr <number> --complexity simple|complex --summary \"<one line>\" "
            + "--details-file <notes for the worker, in $CLAUDE_JOB_DIR/tmp/>"
            + (noCheck ? " (this project has no plan check: the plan goes to the user for approval at once)" : string.Empty)
            + ";\n"
            + "- the user wants to do the work live together with an agent (interactively, with a running dev server, "
            + $"\"I will dictate the edits\"): this is not your route. Run aiflow report {tid} --role planner --status session "
            + "--summary \"<one line>\" (--details-file <what you already found: files, commands>, optional). If the user "
            + "named a model, an effort or a context window for this work anywhere in the task or the chat (\"with opus\", "
            + "\"с опусом\", \"1M context\"), add --model <alias, e.g. opus>, --effort <level> and --context <tokens, "
            + "e.g. 200k or 1M>: without them the session gets the defaults. End your turn: aiflow starts an interactive "
            + "session (agent aiflow:session) in this task worktree, and the user works there.\n"
            + $"- simple, delegate to the worker: aiflow report {tid} --role planner --status delegate "
            + "--complexity trivial|simple --summary \"<one line>\" "
            + "--details-file <instructions for the worker, in $CLAUDE_JOB_DIR/tmp/>;\n"
            + "- simple, do it yourself: obey the section \"Do it yourself\" and report "
            + $"aiflow report {tid} --role planner --status ready_for_review --pr <number> --summary \"<1-2 lines>\" "
            + $"(or --status done if the repository did not have to change). Worker instructions: {AiflowPaths.WorkerMd()}. "
            + $"When you decide to do it yourself, before the first edit open a draft PR and run aiflow report {tid} "
            + "--role planner --status self_execute --pr <number> --summary \"<what you do, one line>\" and continue: "
            + "then the queue shows work and the PR, not planning.\n"
            + "End your turn after the report.",
            cfg);
    }

    /// <summary>
    /// <c>plan_check_prompt</c>: the findings of the plan reviewer, for the planner. <paramref name="again"/>: the
    /// reviewer looks at the corrected plan once more.
    /// </summary>
    public static string PlanCheckPrompt(JsonObject t, JsonObject result, bool again = false)
    {
        var findings = Items(result["findings"]).Select((node, i) =>
        {
            var f = node as JsonObject ?? [];
            return $"{i + 1}. [{JsonRead.Str(f["severity"])}]"
                + (JsonRead.Truthy(f["section"]) ? $" ({JsonRead.Str(f["section"])})" : string.Empty)
                + $" {Get(f, "text")}";
        });
        var pr = JsonRead.Str(t["pr"]);
        var id = JsonRead.Str(t["id"]);
        return $"Another model reviewed your plan in PR #{pr} (task {id}) before the user sees it. Its findings:\n\n"
            + $"{string.Join("\n", findings)}\n\n"
            + "Obey the section \"Plan check\" of the plan rules. For each finding: check it against the code, then fix "
            + "the plan, or disagree and say why. The reviewer can be wrong. A `question` is for the user: put it into "
            + "the plan where the user will see it, do not decide it yourself. Update the PR description "
            + "(gh pr edit --body-file), add a line to \"Plan change history\", and reply in the PR with one comment "
            + "whose first line is <!-- aiflow:planner -->: one line for each finding, \"fixed: how\" or \"disagree: why\". "
            + $"Then run aiflow report {id} --role planner --status plan_ready --pr {pr} "
            + "--summary \"<what changed>\" and end your turn. "
            + (again
                ? "Then the reviewer looks at the corrected plan again; the request to approve the plan comes after that. "
                  + "Say so in your last message."
                : "The reviewer does not look at the plan again: after this report the plan goes to the user for approval. "
                  + "In your last message, say what you changed and that the plan waits for the user's approval in the PR.");
    }

    /// <summary><c>revise_prompt</c>: new comments on the plan, for the planner.</summary>
    public static string RevisePrompt(JsonObject t, IEnumerable<JsonObject> comments)
    {
        var quoted = string.Join("\n\n", comments.Select(c =>
        {
            var author = c.TryGetPropertyValue("author", out var a) ? a as JsonObject : [];
            return $"- {(author is null ? "?" : Get(author, "login", "?"))} ({Get(c, "createdAt")}):\n{Get(c, "body").Trim()}";
        }));
        var pr = JsonRead.Str(t["pr"]);
        var id = JsonRead.Str(t["id"]);
        return $"New comments on the plan in PR #{pr} (task {id}):\n\n{quoted}\n\n"
            + "Include them: update the plan in the PR description (gh pr edit --body-file), add a line to "
            + "\"Plan change history\", and reply in the PR with one comment whose first line is <!-- aiflow:planner -->. "
            + $"Then run aiflow report {id} --role planner --status plan_ready --pr {pr} "
            + "--summary \"<what changed>\".";
    }

    /// <summary><c>worker_prompt</c>: the first message of the worker of a planned task. <paramref name="retry"/>: a new attempt after a stop.</summary>
    public static string WorkerPrompt(Store store, JsonObject t, JsonObject cfg, bool retry = false)
    {
        var id = JsonRead.Str(t["id"]);
        var pr = JsonRead.Str(t["pr"]);
        var text = $"aiflow task {id}: {Get(t, "title")}\n"
            + $"PR #{pr}, branch ai/{id}, base branch {JsonRead.Str(cfg["base_branch"])}. "
            + $"The plan is in the PR description (gh pr view {pr}). Task file: {store.TaskPath(id)}.\n";
        if (File.Exists(store.NotesPath(id)))
        {
            text += $"The planner's notes about the code: {store.NotesPath(id)}. Read them before you search: they "
                + "contain what the planner already found (where things are, signatures, commands that work, pitfalls). "
                + "Search only for what the notes do not answer. The notes name the commit they were written at: files "
                + "that changed in the base branch after it can differ from the notes.\n";
        }

        text += DepsNote(store, t).TrimStart('\n') + GoalNote(store, t, cfg, "worker") + ProtectedNote(t, cfg);
        if (retry)
        {
            var rep = JsonRead.Or(store.Report(id), new JsonObject());
            text += "This is a new attempt after a stop. Read the open review threads in the PR and the last report: "
                + $"{AiflowJson.Line(rep)}\n"
                + "If the PR was already in review, fix the open blocking findings and report ready_for_review again.\n";
        }

        text += "When the implementation is complete, the PR is ready (not a draft) and the checks pass, run "
            + $"aiflow report {id} --role worker --status ready_for_review --pr {pr} --summary \"<1-2 lines>\" "
            + "and end your turn. Do not start the review yourself: aiflow wakes you when it is your turn.";
        return WithSearchRule(text + InteractiveNote(t, cfg), cfg);
    }

    /// <summary>
    /// <c>base_fix_text</c>: the text of the task the queue makes itself when the base branch is red after a merge.
    /// <paramref name="run"/> is the failed run of <c>gh run list</c>, <paramref name="recent"/> the tasks merged last.
    /// </summary>
    public static string BaseFixText(string baseBranch, JsonObject run, string log, IEnumerable<JsonObject> recent, long reruns)
    {
        var merged = string.Join("\n", recent.Select(t =>
            $"- {JsonRead.Str(t["id"])}: {Get(t, "title")}" + (JsonRead.Truthy(t["pr"]) ? $", PR #{JsonRead.Str(t["pr"])}" : string.Empty)));
        var runId = JsonRead.Str(JsonRead.Or(run["databaseId"], "<run id>"));
        string?[] lines =
        [
            $"The CI of the base branch {baseBranch} is red after a merge. The aiflow queue is stopped until it is green again. "
                + "Make it green.",
            string.Empty,
            $"Failed run: {StrOr(run["url"])}",
            $"Commit: {StrOr(run["headSha"])}" + (JsonRead.Truthy(run["displayTitle"]) ? $" ({JsonRead.Str(run["displayTitle"])})" : string.Empty),
            reruns != 0 ? "aiflow ran the failed jobs again, and they failed again." : null,
            string.Empty,
            log.Trim().Length > 0 ? "The end of the log of the failed jobs:\n```\n" + log.Trim() + "\n```\n" : null,
            merged.Length > 0 ? "The tasks that were merged last (the cause is probably in one of them):\n" + merged + "\n" : null,
            "What to do:",
            $"1. Read the full log: gh run view {runId} --log-failed",
            $"2. Find the cause in the code of {baseBranch} and correct it. Run the failed tests locally before the push.",
            "3. If a test fails without a relation to the last changes (it is unstable), make it stable. Do not delete it, "
                + "do not skip it and do not weaken what it checks.",
            "4. Change only what the correction needs.",
            "If the cause is outside the repository (a service that does not respond, a secret, the runner), report "
                + "blocked and say what is necessary.",
        ];
        return string.Join("\n", lines.Where(x => x is not null));
    }

    /// <summary><c>direct_prompt</c>: a task without a plan: the worker does it at once, by the planner's instructions when there are any.</summary>
    public static string DirectPrompt(Store store, JsonObject t, JsonObject cfg)
    {
        var id = JsonRead.Str(t["id"]);
        var brief = StrOr(t["brief"]).Trim();
        var head = brief.Length > 0
            ? $"The planner already studied the code and delegated the task to you. Its instructions:\n\n{brief}\n\n"
            : string.Empty;
        return WithSearchRule(
            $"aiflow task {id}: {Get(t, "title")}\n"
            + TaskText(store, t) + UserMessageNote(t)
            + "There is no plan: do the task now by the section \"Task without a plan\" of your instructions.\n" + head
            + GoalNote(store, t, cfg, "worker") + ProtectedNote(t, cfg)
            + $"Base branch: {JsonRead.Str(cfg["base_branch"])}. Task branch, if the repository must change: ai/{id}.\n"
            + $"If the repository does not have to change, when the work is done run: aiflow report {id} --role worker "
            + "--status done --summary \"<what was done and how it was checked>\" and end your turn.\n"
            + "If the repository must change: open a draft PR before the first edit and run "
            + $"aiflow report {id} --role worker --status started --pr <number>. Then do the work, commit, push, "
            + "gh pr ready, and run "
            + $"aiflow report {id} --role worker --status ready_for_review --pr <number> --summary \"<1-2 lines>\" "
            + "and end your turn. Do not start the review yourself: aiflow wakes you when it is your turn."
            + InteractiveNote(t, cfg),
            cfg);
    }

    /// <summary><c>serve_note</c>: how to keep a dev server: only with aiflow serve, never with a background Bash command.</summary>
    public static string ServeNote(JsonObject t, JsonObject cfg)
    {
        var id = JsonRead.Str(t["id"]);
        var dev = StrOr(cfg["dev_server"]).Trim();
        return $"Long-running processes (a dev server, a watcher): start them only with aiflow serve {id}, never "
            + "with Bash, also not with run_in_background: aiflow stops a session that waits on a silent background "
            + "command. "
            + (dev.Length > 0
                ? $"The project dev server: aiflow serve {id} (the command from dev_server: {dev}). "
                : $"The project has no dev_server setting: aiflow serve {id} -- <command>, with {{port}} where "
                  + "the command takes its port (vite: npm run dev -- --port {port} --strictPort). ")
            + "It prints the URL: give it to the user. --list, --stop [--name N]; the same command again restarts "
            + "the process. aiflow restarts a process that exits and stops them all when the task is finished.\n";
    }

    /// <summary><c>interactive_note</c>: a task with <c>interactive: true</c>: after the implementation the worker waits for the user in its session.</summary>
    public static string InteractiveNote(JsonObject t, JsonObject cfg)
    {
        if (!JsonRead.Truthy(t["interactive"]) || JsonRead.AsString(t["kind"]) == "session")
        {
            return string.Empty;
        }

        return "\nThis task is interactive, and this changes the end of the work above: the user works with you in "
            + "this session. When the implementation is ready, do not report ready_for_review yet. Commit and push, tell the user what is ready and where to "
            + "look, and end your turn. Make the changes the user asks for in the same way, one turn each. Between "
            + "the user's edits do not run tests, the build, the linter or the type check — no exception, also not "
            + "for a risky edit or after changing tests: the user waits for each check, and the full checks find "
            + "the rest at the end. Run them only when the user asks. When the user says the work is done, run the "
            + "full checks, correct the failures, push, and only then report ready_for_review (or --status done --pr <number> if the user "
            + "wants the PR left open without the review and the merge). " + ServeNote(t, cfg);
    }

    /// <summary><c>session_prompt</c>: a task of kind <c>session</c>: an interactive session; the task text is its scenario.</summary>
    public static string SessionPrompt(Store store, JsonObject t, JsonObject cfg)
    {
        var tid = JsonRead.Str(t["id"]);
        var bb = JsonRead.Str(cfg["base_branch"]);
        var brief = StrOr(t["brief"]).Trim();
        return WithSearchRule(
            $"aiflow interactive session {tid}: {Get(t, "title")}\n"
            + TaskText(store, t) + UserMessageNote(t)
            + "The task is the scenario of this session. "
            + $"Base branch: {bb}. Task branch: ai/{tid}. Run git fetch origin and git branch --list ai/{tid}. If the "
            + $"branch does not exist, create it before the first edit: git switch -c ai/{tid} origin/{bb}. If it exists, "
            + "this is a new attempt after a stop: git switch to it, read git log and git status, keep the work that is "
            + "there, tell the user where the work stopped and ask how to continue — do not start the scenario again.\n"
            + DepsNote(store, t).TrimStart('\n') + ServeNote(t, cfg) + ProtectedNote(t, cfg)
            + (brief.Length > 0 ? $"The planner looked at the task first and sent it here. Its notes:\n\n{brief}\n\n" : string.Empty)
            + $"Worker instructions (read the sections \"Tool calls\" and \"Turn 2: review\" when you need them): {AiflowPaths.WorkerMd()}.\n"
            + "Do the first part of the scenario now. Then tell the user what is ready and where to look, and end your turn: "
            + "the user replies in this session. Finish only as your instructions say (section \"Finish\").",
            cfg);
    }

    /// <summary><c>discuss_prompt</c>: a task of kind <c>discuss</c>: a discussion with the user, a PR only when they agree.</summary>
    public static string DiscussPrompt(Store store, JsonObject t, JsonObject cfg)
    {
        var tid = JsonRead.Str(t["id"]);
        return WithSearchRule(
            $"aiflow discussion {tid}: {Get(t, "title")}\n"
            + TaskText(store, t) + UserMessageNote(t)
            + $"Base branch: {JsonRead.Str(cfg["base_branch"])}.\n"
            + DepsNote(store, t) + NeighboursNote(store, tid)
            + $"Discussion mode: read the talk rules ({AiflowPaths.PlannerTalkMd()}). When the work becomes a plan, read the plan rules "
            + $"({AiflowPaths.PlannerPlanMd()}). The user wants to discuss how to do this, not to get a plan immediately. "
            + "Study the code and the documentation as much as a useful conversation needs (send documentation questions "
            + "to the aiflow:researcher subagent). Then write to the user: how you understand the task, 2 or 3 options "
            + "with advantages and disadvantages, your recommendation and your questions. Then end your turn: the user "
            + "replies in this session. Do not create a branch, a PR or files until the user clearly says that you agree.\n"
            + "How to finish when you agree:\n"
            + $"- one task: write the plan by the plan rules (branch ai/{tid}, draft PR) and run "
            + $"aiflow report {tid} --role planner --status plan_ready --pr <number> --complexity simple|complex "
            + "--summary \"<one line>\";\n"
            + "- two or more independent tasks: put them into the queue with one aiflow enqueue command (the format is in "
            + $"/aiflow:intake) and run aiflow report {tid} --role planner --status done --summary \"queued: <id>…\";\n"
            + $"- nothing to do: aiflow report {tid} --role planner --status done --summary \"<result of the discussion>\";\n"
            + "- the user wants to do the work live together with an agent (interactively, with a running dev server, "
            + $"\"I will dictate the edits\"): this is not your route. Run aiflow report {tid} --role planner --status session "
            + "--summary \"<one line>\" (--details-file <what you already found: files, commands>, optional). If the user "
            + "named a model, an effort or a context window for this work anywhere in the task or the chat (\"with opus\", "
            + "\"с опусом\", \"1M context\"), add --model <alias, e.g. opus>, --effort <level> and --context <tokens, "
            + "e.g. 200k or 1M>: without them the session gets the defaults. End your turn: aiflow starts an interactive "
            + "session (agent aiflow:session) in this task worktree, and the user works there.",
            cfg);
    }

    /// <summary><c>ask_prompt</c>: a task of kind <c>ask</c>: a question about the code; a plan only when the user asks for a change.</summary>
    public static string AskPrompt(Store store, JsonObject t, JsonObject cfg)
    {
        var tid = JsonRead.Str(t["id"]);
        return WithSearchRule(
            $"aiflow question {tid}: {Get(t, "title")}\n"
            + TaskText(store, t) + UserMessageNote(t)
            + $"Base branch: {JsonRead.Str(cfg["base_branch"])}.\n"
            + DepsNote(store, t)
            + $"This is a question, not a task: read the talk rules ({AiflowPaths.PlannerTalkMd()}). Find the answer in the code and the "
            + "documentation (send documentation questions to the aiflow:researcher subagent). Answer the user here: "
            + "directly, with paths and line numbers. Do not create a branch, a PR or files. Then run "
            + $"aiflow report {tid} --role planner --status answered --summary \"<the answer in 1-3 lines>\" "
            + "--details-file <file with the full answer, in $CLAUDE_JOB_DIR/tmp/> and end your turn.\n"
            + $"If the user then asks for a change, write a plan by the plan rules ({AiflowPaths.PlannerPlanMd()}; "
            + $"branch ai/{tid}, draft PR) and run aiflow report {tid} --role planner --status plan_ready "
            + "--pr <number> --complexity simple|complex --summary \"<one line>\". For a new question, answer again and "
            + "report --status answered.",
            cfg);
    }

    /// <summary><c>review_prompt</c>: the worker's turn for the review of its PR.</summary>
    public static string ReviewPrompt(JsonObject t, JsonObject cfg)
    {
        var where = JsonRead.Truthy(t["self_executed"]) || JsonRead.AsString(t["kind"]) == "session"
            ? $"by the section \"Turn 2: review\" of the worker instructions ({AiflowPaths.WorkerMd()}; read it if you did not)"
            : "as your instructions tell you";
        var pr = JsonRead.Str(t["pr"]);
        return $"It is your turn for the review of PR #{pr} (task {JsonRead.Str(t["id"])}). "
            + $"git fetch origin, then git merge origin/{JsonRead.Str(cfg["base_branch"])} as separate commands (do not rebase and do not force-push); "
            + "resolve the conflicts; if there were conflicts, run the checks of the changed files; git push. Then run aiflow review --pr "
            + $"{pr} and act on the status {where}, until a final status.";
    }

    /// <summary>
    /// <c>review_result_prompt</c>: aiflow ran the review itself, and its <paramref name="status"/> needs work of the
    /// model: fixes, a merge, an answer to a human.
    /// </summary>
    public static string ReviewResultPrompt(Store store, JsonObject t, JsonObject cfg, string status)
    {
        var where = JsonRead.Truthy(t["self_executed"]) || JsonRead.AsString(t["kind"]) == "session"
            ? $"by the section \"Turn 2: review\" of the worker instructions ({AiflowPaths.WorkerMd()}; read it if you did not)"
            : "by the status table in your instructions (\"Turn 2: review\")";
        var pr = JsonRead.Str(t["pr"]);
        var id = JsonRead.Str(t["id"]);
        return $"aiflow already ran the review of PR #{pr} (task {id}) without you: the branch was not behind "
            + $"{JsonRead.Str(cfg["base_branch"])}. The result is the status {status}. The details are in the file "
            + $"{Path.Combine(store.Runs, id, "review.json")} (read it). Act {where}: do what this status needs, then run "
            + $"aiflow review --pr {pr} yourself and continue until a final status.";
    }

    /// <summary><c>ci_fix_prompt</c>: the PR is approved, but CI checks failed after that.</summary>
    public static string CiFixPrompt(JsonObject t, IReadOnlyList<string> failed)
    {
        var pr = JsonRead.Str(t["pr"]);
        var names = string.Join(", ", failed);
        return $"PR #{pr} is approved, but CI checks failed after that: {(names.Length > 0 ? names : "see gh pr checks")}. "
            + "Look at gh pr checks and the logs of the failed jobs. Fix, run the failed tests by name, push and run "
            + $"aiflow review --pr {pr} again.";
    }

    /// <summary>
    /// <c>resume_prompt</c>: the prompt that resumes the same session after a stop. <paramref name="why"/> is the cause
    /// as the panel shows it, <paramref name="baseBranch"/> the base branch now.
    /// </summary>
    public static string ResumePrompt(JsonObject t, string state, string why, string baseBranch)
    {
        if (state == "in_progress" && TaskStates.IsInteractive(t))
        {
            state = "interactive";
        }

        var id = JsonRead.Str(t["id"]);
        var pr = JsonRead.Str(t["pr"]);
        var finish = ResumeFinish.GetValueOrDefault(state, "Continue by your instructions.");
        return $"The work on task {id} was interrupted ({why}). The base branch now is {baseBranch}: "
            + "if a different one was given before, use this one. Continue from where you stopped: "
            + "check git status and git log in your working directory. Uncommitted edits are still there. "
            + "Complete what you started. Do not start again. "
            + FormatFields().Replace(finish, m => m.Groups[1].Value == "id" ? id : pr);
    }

    // the fields of str.format in RESUME_FINISH
    [GeneratedRegex(@"\{(id|pr)\}", RegexOptions.CultureInvariant)]
    private static partial Regex FormatFields();
}
