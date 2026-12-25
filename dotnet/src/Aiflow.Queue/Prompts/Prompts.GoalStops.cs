using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Queue.Dispatch;

namespace Aiflow.Queue.Prompts;

public static partial class Prompts
{
    /// <summary>
    /// Tasks of the goal stopped, and the queue does not handle it: the goal session decides. <paramref name="finished"/>:
    /// no other task of the round runs (the last round, after which there is no other).
    /// </summary>
    public static string GoalStopPrompt(Store store, JsonObject t, JsonObject cfg, IReadOnlyList<JsonObject> stops, bool finished)
    {
        var gid = JsonRead.Str(t["id"]);
        var n = JsonRead.Str(JsonRead.Or(t["goal_round"], 0));
        return $"Tasks of the goal {gid} stopped" + (finished
                ? $"; the rest of round {n} is finished, and it is the last one:\n"
                : $" while the rest of round {n} runs:\n")
            + string.Join("\n", stops.Select(c => $"- {JsonRead.Str(c["id"])} ({StrOr(c["title"])}){Pr(c)}{StopNote(c, store, cfg)}")) + "\n"
            + "Nobody will come to them tonight. " + Decisions(gid, cfg)
            + $"A task that you queue now (aiflow enqueue --goal {gid}) belongs to this round. "
            + "Report resolve one time, with a decision for every task above, and end your turn. "
            + (finished
                ? "Do not report round: no round comes after this one. When its tasks are finished, aiflow calls the user; it wakes "
                  + "you again only if a task stops again. "
                : "Do not report round and do not start the next round now: aiflow wakes you when this one is finished. ")
            + "A task without a decision is left to the user."
            + GoalRefusedNote(t);
    }

    /// <summary>What the queue refused of the last decisions of the goal session; empty when nothing.</summary>
    public static string GoalRefusedNote(JsonObject t)
    {
        var refused = Items(t["goal_refused"]).Select(JsonRead.Str).ToList();
        return refused.Count > 0
            ? "\nOf your last decisions aiflow refused these:\n" + string.Join("\n", refused.Select(x => $"- {x}"))
            : string.Empty;
    }

    // how the goal session finds the cause and what it can do with a stopped task
    private static string Decisions(string gid, JsonObject cfg)
    {
        var kept = Items(cfg["goal_keep_paths"]).Select(JsonRead.Str).ToList();
        return "Find the cause of each stop first: the reason above, .aiflow/<task id>/log.jsonl, the PR with its review and CI. "
            + "Then decide:\n"
            + "- the task can go on: {\"task\": \"<id>\", \"action\": \"retry\", \"note\": \"<what its session must do differently>\"}. "
            + $"A task gets at most {Dispatcher.GoalRetryMax} automatic retries, so do not retry without a change that removes the cause;\n"
            + "- it needs a protected path: {\"task\": \"<id>\", \"action\": \"allow_paths\", \"paths\": [\"<glob>\"], \"note\": \"<why>\"}. "
            + (kept.Count > 0 ? $"Only the user allows {string.Join(", ", kept)};\n" : "It goes on at once;\n")
            + $"- another way is better: cancel it (aiflow cancel <id>) and queue a replacement that avoids the cause (aiflow enqueue --goal {gid});\n"
            + "- only the user can solve it: {\"task\": \"<id>\", \"action\": \"leave\", \"note\": \"<what the user must do>\"}.\n"
            + "The objects with \"action\" go as one JSON list into a file: "
            + $"aiflow report {gid} --role planner --status resolve --summary \"<one line>\" --details-file <file>. ";
    }

    private static string Pr(JsonObject c) => JsonRead.Truthy(c["pr"]) ? $", PR #{JsonRead.Str(c["pr"])}" : string.Empty;

    // why the task stopped, the paths it waits for and the retries it still has
    private static string StopNote(JsonObject c, Store store, JsonObject cfg)
    {
        var wants = ProtectedPaths.WantedPaths(c, store.Review(JsonRead.Str(c["id"])) as JsonObject, cfg);
        var left = Math.Max(0, Dispatcher.GoalRetryMax - Dispatcher.Count(c, "goal_retries"));
        return $" — stopped: {JsonRead.Str(JsonRead.Or(c["human_reason"], "needs a human"))}"
            + (wants.Count > 0 ? $"; it asks for the paths {string.Join(", ", wants)}" : string.Empty)
            + $"; automatic retries left: {left}";
    }
}
