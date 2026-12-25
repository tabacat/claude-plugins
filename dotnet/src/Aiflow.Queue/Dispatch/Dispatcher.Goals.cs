using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;
using P = Aiflow.Queue.Prompts.Prompts;

namespace Aiflow.Queue.Dispatch;

/// <summary>A goal (kind goal): its session queues tasks in rounds until it reaches the result.</summary>
public partial class Dispatcher
{
    /// <summary>The tasks of the goal; of the round <paramref name="roundNo"/> when it is given.</summary>
    public List<JsonObject> GoalChildren(JsonObject t, long? roundNo = null)
    {
        var id = JsonRead.Str(t["id"]);
        return [.. Tasks.Where(c => JsonRead.AsString(c["goal"]) == id && (roundNo is null || Count(c, "goal_round") == roundNo))];
    }

    /// <summary>The report of the goal session: a round is queued, the goal is reached, or a human is needed.</summary>
    public void GoalReport(JsonObject t, JsonObject rep)
    {
        var id = JsonRead.Str(t["id"]);
        var status = JsonRead.AsString(rep["status"]);
        var notes = (JsonRead.AsString(JsonRead.Or(rep["details"], null)) ?? string.Empty).Trim();
        if (notes.Length > 0)
        {
            var folder = Path.Combine(Store.Runs, id);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "goal-notes.md"), notes + "\n", new UTF8Encoding(false));
        }

        var summary = JsonRead.AsString(JsonRead.Or(rep["summary"], null)) ?? string.Empty;
        if (status == "round")
        {
            var n = Count(t, "goal_round") + (JsonRead.AsString(t["state"]) == "goal_waiting" ? 0 : 1);
            var queued = GoalChildren(t, n).Where(c => !TaskStates.Terminal.Contains(JsonRead.AsString(c["state"]) ?? string.Empty)).ToList();
            if (queued.Count == 0)
            {
                if (HeldWake(t, "planner"))
                {
                    Unread(t);
                    return;
                }

                // a round report without tasks: one reminder, then a human
                Nudge(t, "planner", "goal_working", Lang.L("сессия цели отчиталась о круге, но не поставила задач",
                    "the goal session reported a round but queued no tasks"));
                return;
            }

            var ids = queued.Select(c => JsonRead.Str(c["id"])).ToList();
            t["goal_round"] = n;
            SetDefaultArray(t, "goal_log").Add(new JsonObject
            {
                ["round"] = n,
                ["at"] = Iso(),
                ["summary"] = summary,
                ["tasks"] = new JsonArray([.. ids.Select(x => (JsonNode)x)]),
            });
            t.Remove("nudged");
            SetState(t, "goal_waiting", Lang.L($"круг {n}", $"round {n}"));
            var list = string.Join(", ", ids);
            Emit(t, "goal_round", Lang.L($"{id}: круг {n} — {list}", $"{id}: round {n}: {list}")
                + (summary.Length > 0 ? $". {summary}" : string.Empty), key: $"goal_round:{JsonRead.Str(rep["rid"])}");
            return;
        }

        if (status == "done")
        {
            t["answer"] = new JsonObject { ["summary"] = summary, ["details"] = notes, ["at"] = Iso() };
            SetState(t, "done", summary.Length > 0 ? summary : Lang.L("цель достигнута", "goal reached"));
            Emit(t, "goal_done", Lang.L($"{id}: цель достигнута — {(summary.Length > 0 ? summary : "итог в сессии цели")}",
                $"{id}: goal reached: {(summary.Length > 0 ? summary : "the result is in the goal session")}"), key: "goal_done");
            return;
        }

        if (status is "error" or "blocked")
        {
            ToHuman(t, summary.Length > 0 ? summary : Lang.L("сессия цели не может продолжать без вас",
                "the goal session cannot go on without you"), "asks");
        }
    }

    /// <summary>The goal session decides a round: its report is awaited; stopped or silent — as the planner.</summary>
    public void AdvGoalWorking(JsonObject t)
    {
        if (NewReport(t, "planner") is { } rep)
        {
            GoalReport(t, rep);
            return;
        }

        var e = Cur(t, "planner");
        var st = SState(e);
        if (st is "failed" or "stopped")
        {
            if (!CheckLimit(e, t))
            {
                Lost(t, "planner", "goal_working", Lang.L($"сессия {st}", $"session {st}"),
                    Lang.L("сессия цели остановилась", "the goal session stopped"));
            }
        }
        else if (st == "done" && AgeMinutes(JsonRead.Or(Sess(e)?["updatedAt"], t["state_at"])) > 2)
        {
            Nudge(t, "planner", "goal_working", Lang.L("сессия цели закончила ход без aiflow report",
                "the goal session ended its turn without aiflow report"));
        }
        else if (st == "blocked")
        {
            Blocked(t, "planner", e!);
        }
        else if (e is not null && st is null && AgeMinutes(JsonRead.Or(e["resumed_at"], e["started_at"])) > 10)
        {
            Lost(t, "planner", "goal_working", Lang.L("сессия пропала", "session gone"),
                Lang.L("сессия цели пропала", "the goal session is gone"));
        }
    }

    /// <summary>
    /// A round of the goal's tasks runs. When all of them are finished (or wait for a human), the goal session is woken
    /// with the result of the round.
    /// </summary>
    public void AdvGoalWaiting(JsonObject t)
    {
        if (NewReport(t, "planner") is { } rep)
        {
            GoalReport(t, rep); // the session was woken with an amendment of the user and decided something
            return;
        }

        if (Cur(t, "planner") is { } asking && QuestionOf(asking) is not null)
        {
            Blocked(t, "planner", asking); // woken with an amendment, it asked: the queue answers
            return;
        }

        var n = Count(t, "goal_round");
        var children = GoalChildren(t, n);
        if (children.Any(c => JsonRead.AsString(c["state"]) is var s && !TaskStates.Terminal.Contains(s ?? string.Empty) && s != "needs_human"))
        {
            return;
        }

        if (SState(Cur(t, "planner")) == "working")
        {
            return; // the session still works (an amendment of the user): the round result waits for the end of its turn
        }

        if (n >= Goals.Rounds(t, Cfg))
        {
            var more = Goals.Rounds([], Cfg);
            ToHuman(t, Lang.L($"цель прошла все {n} кругов и не отчиталась о результате. «Повторить» даст ещё {more}",
                $"the goal went through all {n} rounds and did not report a result. Retry gives {more} more"), "goal_rounds");
            return;
        }

        if (HeldWake(t, "planner"))
        {
            return; // not a stop of the goal: the round result waits with it
        }

        t.Remove("nudged");
        t.Remove("auto_resumed");
        if (Wake(t, "planner", P.GoalRoundPrompt(Store, t, Cfg, children), why: "goal_round"))
        {
            SetState(t, "goal_working", Lang.L($"круг {n} закончен", $"round {n} finished"));
            t["state_at"] = Iso();
        }
    }
}
