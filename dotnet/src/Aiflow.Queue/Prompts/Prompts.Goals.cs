using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Prompts;

public static partial class Prompts
{
    /// <summary>
    /// <c>goal_note</c>: a task of a goal runs unattended (the goal runs at night) and the queue approves its plan: a
    /// question to a human would stop the whole goal until the morning. <paramref name="role"/> is <c>planner</c> or
    /// <c>worker</c>.
    /// </summary>
    public static string GoalNote(Store store, JsonObject t, JsonObject cfg, string role)
    {
        if (!Py.Truthy(t["goal"]))
        {
            return string.Empty;
        }

        var goalId = Py.Str(t["goal"]);
        var goal = store.Task(goalId) ?? [];
        var head = $"This task is a step of the goal {goalId} ({StrOr(goal["title"])}), round {Py.Str(Py.Or(t["goal_round"], 1))}. "
            + "The goal runs unattended: nobody answers questions until the morning, so do not wait for a human. ";
        if (role == "planner")
        {
            var auto = !cfg.TryGetPropertyValue("goal_auto_approve", out var value) || Py.Truthy(value);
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

    /// <summary><c>goal_prompt</c>: a task of kind <c>goal</c>: its session leads it in rounds of queued tasks.</summary>
    public static string GoalPrompt(Store store, JsonObject t, JsonObject cfg)
    {
        var gid = Py.Str(t["id"]);
        var rounds = GoalRounds(t, cfg);
        var bb = Py.Str(cfg["base_branch"]);
        return WithSearchRule(
            $"aiflow goal {gid}: {Get(t, "title")}\n"
            + TaskText(store, t) + UserMessageNote(t)
            + $"Base branch: {bb}.\n"
            + "You lead this goal to its result over several rounds, unattended: the user is away (for example overnight) "
            + "and looks at the result later. You do not write the code yourself: you decide the work, and aiflow plans, "
            + "implements, reviews and merges it. Plans of the goal's tasks are approved automatically. After each round "
            + "aiflow wakes you here with its result.\n"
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
    /// <c>goal_rounds</c>: the rounds of a goal: its own setting or the project's (10 when neither is a number), plus
    /// the rounds given by "Retry" after they ran out.
    /// </summary>
    public static long GoalRounds(JsonObject t, JsonObject cfg)
    {
        var setting = Py.Or(Py.Or(t["goal_max_rounds"], cfg["goal_max_rounds"]), 10);
        return (Py.Int(setting) ?? 10) + (Py.Int(Py.Or(t["goal_extra_rounds"], 0)) ?? 0);
    }

    /// <summary><c>goal_round_prompt</c>: a round of the goal is finished: the result of its tasks and what to do next.</summary>
    public static string GoalRoundPrompt(Store store, JsonObject t, JsonObject cfg, IReadOnlyList<JsonObject> children)
    {
        var gid = Py.Str(t["id"]);
        var n = Py.Int(Py.Or(t["goal_round"], 0)) ?? 0;
        var rows = new List<string>();
        foreach (var c in children)
        {
            var st = c["state"];
            var line = $"- {Py.Str(c["id"])} ({StrOr(c["title"])}): {Py.Str(st)}";
            if (Py.Truthy(c["pr"]))
            {
                line += $", PR #{Py.Str(c["pr"])}";
            }

            if (Py.AsString(st) == "needs_human")
            {
                line += $" — stopped: {Py.Str(Py.Or(c["human_reason"], "needs a human"))}";
            }
            else if (Py.AsString(st) == "done")
            {
                var history = Py.Or(c["history"], null) as JsonArray;
                var last = history is { Count: > 0 } ? history[^1] as JsonObject : null;
                line += $" — {StrOr(last?["note"])}";
            }

            rows.Add(line);
        }

        var notes = Path.Combine(store.Runs, gid, "goal-notes.md");
        var left = GoalRounds(t, cfg) - n;
        var bb = Py.Str(cfg["base_branch"]);
        return $"Round {n} of the goal {gid} is finished. Its tasks:\n" + (rows.Count > 0 ? string.Join("\n", rows) : "- (none)") + "\n"
            + (File.Exists(notes) ? $"Your goal notes from the last report: {notes}.\n" : string.Empty)
            + "A task that needs a human will not get one tonight. Decide for each: cancel it (aiflow cancel <id>) and "
            + "queue a replacement that avoids the cause, or go on without it.\n"
            + "Now check the result on the base branch (git fetch origin; git switch --detach "
            + $"origin/{bb}; build, tests, run the app) against the criteria, and continue as in your "
            + $"first message: the next round (aiflow enqueue --goal {gid}, then report --status round), or report done, "
            + $"or blocked. Rounds left: {left}."
            + (left <= 1
                ? " This is the last round: make it the one that finishes the most important criteria, and in the report "
                  + "say what is still left."
                : string.Empty);
    }
}
