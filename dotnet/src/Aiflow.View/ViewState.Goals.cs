using System.Text.Json.Nodes;
using Aiflow.Core;
using static Aiflow.View.ViewNodes;

namespace Aiflow.View;

/// <summary>The goals of the panel state.</summary>
public static partial class ViewState
{
    /// <summary>
    /// The state of the goal session for the panel: <c>deciding</c> (it works on a round, or waits for its start),
    /// <c>waiting</c> (the tasks of the round run), <c>human</c> (it waits for a person: a stop or a question of the
    /// session, <paramref name="needs"/> of the row), <c>out</c> (the rounds ran out), <c>reached</c>, <c>stopped</c>.
    /// </summary>
    public static string GoalState(JsonObject t, string? needs)
    {
        var st = State(t);
        if (st is "done" or "merged")
        {
            return "reached";
        }

        if (IsIn(t["state"], TaskStates.Terminal))
        {
            return "stopped";
        }

        if (StopText(t, st) is not null)
        {
            return "deciding"; // the queue retries the session by itself
        }

        if (st == "needs_human")
        {
            return Goals.OutOfRounds(t) ? "out" : "human";
        }

        if (needs is not null)
        {
            return "human"; // the goal session is blocked on a question: the state stays goal_working
        }

        return st == "goal_waiting" ? "waiting" : "deciding";
    }

    /// <summary>The goal in the panel: its round, the rounds in all, the tasks of the round and their state.</summary>
    public static JsonObject GoalView(JsonObject t, IReadOnlyList<JsonObject> tasks, JsonObject cfg, string? needs = null)
    {
        var n = Count(t["goal_round"]);
        var id = JsonRead.Str(t["id"]);
        var mine = tasks.Where(c => JsonRead.AsString(c["goal"]) == id).ToList();
        var current = mine.Where(c => Count(c["goal_round"]) == n).ToList();
        var done = mine.Count(c => JsonRead.AsString(c["state"]) is "merged" or "done");
        var top = Goals.Rounds(t, cfg);
        var text = string.Empty;
        var st = JsonRead.AsString(t["state"]);
        if (st == "goal_waiting")
        {
            var left = string.Join(", ", current.Where(c => !IsIn(c["state"], TaskStates.Terminal)).Select(c => JsonRead.Str(c["id"])));
            text = Lang.L($"круг {n} из {top}: идут {(left.Length > 0 ? left : "—")}",
                $"round {n} of {top}: running {(left.Length > 0 ? left : "-")}");
        }
        else if (st == "goal_working")
        {
            text = n != 0
                ? Lang.L($"круг {n} закончен — сессия цели решает, что дальше", $"round {n} finished: the goal session decides what is next")
                : Lang.L("сессия цели изучает проект и ставит первый круг", "the goal session studies the project and queues the first round");
        }

        var log = new JsonArray();
        foreach (var x in TextTools.Last(Items(t["goal_log"]).ToList(), 20))
        {
            var e = x as JsonObject ?? [];
            // the tasks of the round by their state now: the panel writes the result of the round from these counts
            var r = Count(e["round"]);
            var ids = Items(e["tasks"]).Select(JsonRead.Str).ToHashSet(StringComparer.Ordinal);
            var of = mine.Where(c => Count(c["goal_round"]) == r || ids.Contains(JsonRead.Str(c["id"]))).ToList();
            var merged = of.Count(c => State(c) is "merged" or "done");
            var human = of.Count(c => State(c) == "needs_human");
            var running = of.Count(c => !IsIn(c["state"], TaskStates.Terminal) && State(c) != "needs_human");
            log.Add(new JsonObject
            {
                ["round"] = C(e["round"]),
                ["at"] = C(e["at"]),
                ["summary"] = C(e["summary"]),
                ["tasks"] = C(JsonRead.Or(e["tasks"], new JsonArray())),
                ["total"] = of.Count,
                ["merged"] = merged,
                ["running"] = running,
                ["human"] = human,
                ["dropped"] = of.Count - merged - running - human,
            });
        }

        return new JsonObject
        {
            ["state"] = GoalState(t, needs),
            ["round"] = n,
            ["max"] = top,
            ["tasks"] = mine.Count,
            ["finished"] = done,
            ["text"] = text,
            ["log"] = log,
        };
    }
}
