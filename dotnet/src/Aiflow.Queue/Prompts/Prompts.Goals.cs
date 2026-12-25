using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Prompts;

public static partial class Prompts
{
    /// <summary>
    /// A task of a goal runs unattended (the goal runs at night) and the queue approves its plan: a question to a human
    /// would stop the whole goal until the morning. <paramref name="role"/> is <c>planner</c> or <c>worker</c>.
    /// </summary>
    public static string GoalNote(Store store, JsonObject t, JsonObject cfg, string role)
    {
        if (!JsonRead.Truthy(t["goal"]))
        {
            return string.Empty;
        }

        var goalId = JsonRead.Str(t["goal"]);
        var goal = store.Task(goalId) ?? [];
        var head = $"This task is a step of the goal {goalId} ({StrOr(goal["title"])}), round {JsonRead.Str(JsonRead.Or(t["goal_round"], 1))}. "
            + "The goal runs unattended: nobody answers questions until the morning, so do not wait for a human and do not "
            + "use the question tool of your CLI. ";
        if (role == "planner")
        {
            var auto = !cfg.TryGetPropertyValue("goal_auto_approve", out var value) || JsonRead.Truthy(value);
            return head
                + (auto ? "aiflow approves the plan by itself as soon as it has no Open questions: " : string.Empty)
                + "decide every question yourself — take the option you would recommend and record it in \"Options "
                + "considered\" — and leave \"Open questions\" empty. A task that is too large for one PR: split it "
                + "yourself (aiflow enqueue --split-of, as the plan rules say) without asking. If the task cannot be done "
                + "as written, do the closest useful part and say in the plan what is left: the goal session reads it.\n";
        }

        return head + "Decide yourself where the plan is silent and record it in the section \"Decisions\" of the PR. "
            + "Report blocked only for what no decision can solve (a missing secret or account).\n";
    }

    /// <summary>A task of kind <c>goal</c>: its session leads it in rounds of queued tasks.</summary>
    public static string GoalPrompt(Store store, JsonObject t, JsonObject cfg)
    {
        var gid = JsonRead.Str(t["id"]);
        var rounds = Goals.Rounds(t, cfg);
        var bb = JsonRead.Str(cfg["base_branch"]);
        return WithSearchRule(
            $"aiflow goal {gid}: {Get(t, "title")}\n"
            + TaskText(store, t) + UserMessageNote(t)
            + $"Base branch: {bb}.\n"
            + "You lead this goal to its result over several rounds, unattended: the user is away (for example overnight) "
            + "and looks at the result later. You do not write the code yourself: you decide the work, and aiflow plans, "
            + "implements, reviews and merges it. Plans of the goal's tasks are approved automatically. After each round "
            + "aiflow wakes you here with its result. Nobody answers you: do not use the question tool of your CLI.\n"
            + "Each round:\n"
            + "1. Look at the current state of the project: git fetch origin, then git switch --detach "
            + $"origin/{bb} in your working directory (do not commit there). Read the code, the docs, "
            + "the CI state; run the build, the tests and the app when the state is not clear. In the first round also "
            + "write down the acceptance criteria of the goal: concrete and checkable (a command that passes, a screen "
            + "that works, a document that exists).\n"
            + "2. Decide the next tasks: what brings the goal closest now. One task is one PR of a reasonable size. "
            + "Usually 1-5 tasks per round; tasks that can go in parallel are independent, the others get depends_on. "
            + "A new or empty repository: the first round makes the skeleton (project layout, build, tests, a CI workflow "
            + "that runs them, README), so that the following rounds have CI to rely on. Each task text is a complete brief: "
            + "its planner sees only that text — what to do, why, the acceptance criteria, what not to touch.\n"
            + $"3. Queue them in one command: aiflow enqueue --goal {gid} with a JSON list of tasks on stdin (the fields as "
            + "in /aiflow:intake: id, title, text, depends_on; ids: lowercase Latin letters, digits, hyphens).\n"
            + $"4. Report and end your turn: aiflow report {gid} --role planner --status round --summary \"<round N: what "
            + "and why, one line>\" --details-file <your goal notes in $CLAUDE_JOB_DIR/tmp/: the criteria with their "
            + "status, what is done, what is next>. aiflow keeps these notes and gives them back to you each round.\n"
            + "aiflow retries a crashed task by itself, allows its tasks most protected paths and queues a task that repairs a "
            + "red base branch. When a task stops for another cause, aiflow wakes you in the middle of the round with the stop, and "
            + "you decide it (report --status resolve; the message says how).\n"
            + "When every criterion is met and you checked it on the base branch: aiflow report "
            + $"{gid} --role planner --status done --summary \"<the result, one line>\" --details-file <the final report: "
            + "what is done, how to run and check it, what is left or could be better>.\n"
            + "If the goal cannot go on without the user (a secret, an account, a paid service, a choice that changes the "
            + $"goal): aiflow report {gid} --role planner --status blocked --summary \"<what you need>\".\n"
            + $"Limits: at most {rounds} rounds. Do not create branches, PRs or code changes yourself. Touch only the "
            + "tasks of this goal. Plan the work so that it converges: fix what is broken before adding new features.",
            cfg);
    }

    /// <summary>
    /// A round of the goal is finished: the result of its tasks and what to do next. <paramref name="waits"/>: the tasks
    /// that did not start because they wait for a stopped one, with its id.
    /// </summary>
    public static string GoalRoundPrompt(Store store, JsonObject t, JsonObject cfg, IReadOnlyList<JsonObject> children,
        IReadOnlyDictionary<string, string>? waits = null)
    {
        var gid = JsonRead.Str(t["id"]);
        var n = JsonRead.Int(JsonRead.Or(t["goal_round"], 0)) ?? 0;
        var rows = new List<string>();
        foreach (var c in children)
        {
            var st = c["state"];
            var line = $"- {JsonRead.Str(c["id"])} ({StrOr(c["title"])}): {JsonRead.Str(st)}{Pr(c)}";
            if (JsonRead.AsString(st) == "needs_human")
            {
                line += StopNote(c, store, cfg);
            }
            else if (waits?.GetValueOrDefault(JsonRead.Str(c["id"])) is { } dep)
            {
                line += $" — not started: it waits for {dep}, which does not go on";
            }
            else if (JsonRead.AsString(st) == "done")
            {
                var history = JsonRead.Or(c["history"], null) as JsonArray;
                var last = history is { Count: > 0 } ? history[^1] as JsonObject : null;
                line += $" — {StrOr(last?["note"])}";
            }

            rows.Add(line);
        }

        var notes = Path.Combine(store.Runs, gid, "goal-notes.md");
        var left = Goals.Rounds(t, cfg) - n;
        var bb = JsonRead.Str(cfg["base_branch"]);
        return $"Round {n} of the goal {gid} is finished. Its tasks:\n" + (rows.Count > 0 ? string.Join("\n", rows) : "- (none)") + "\n"
            + (File.Exists(notes) ? $"Your goal notes from the last report: {notes}.\n" : string.Empty)
            + (children.Any(c => JsonRead.AsString(c["state"]) == "needs_human")
                ? "A stopped task will not get a person tonight. " + Decisions(gid, cfg)
                  + "When at least one task goes on (retry or allow_paths), end your turn after resolve: the round goes on, and "
                  + "aiflow wakes you when it is finished again. When none goes on, resolve with leave gives the user your notes, but "
                  + "it does not finish your turn: you still owe round, done or blocked. aiflow keeps only the last report, so put "
                  + "what the user must do into that report too. A task without a decision is left to the user.\n"
                : string.Empty)
            + "Now check the result on the base branch (git fetch origin; git switch --detach "
            + $"origin/{bb}; build, tests, run the app) against the criteria, and continue as in your "
            + $"first message: the next round (aiflow enqueue --goal {gid}, then report --status round), or report done, "
            + $"or blocked. Rounds left: {left}."
            + (left <= 1
                ? " This is the last round: make it the one that finishes the most important criteria, and in the report "
                  + "say what is still left."
                : string.Empty)
            + GoalRefusedNote(t);
    }
}
