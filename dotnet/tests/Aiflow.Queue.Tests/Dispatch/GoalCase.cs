using System.Text.Json.Nodes;
using Aiflow.Queue.Dispatch;
using Aiflow.Tools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>What the tests of a goal share: the goal <c>g</c>, its rounds, and stops of its tasks.</summary>
public abstract class GoalCase : BaseCase
{
    protected string StartGoal(JsonObject? fields = null)
    {
        var all = new JsonObject { ["kind"] = "goal", ["title"] = "Приложение заметок" };
        foreach (var (key, value) in fields ?? [])
        {
            all[key] = value?.DeepClone();
        }

        Add("g", all);
        Tick();
        return Sid("g", "planner");
    }

    // the tasks get the goal and the round, as aiflow enqueue --goal g gives them, then the goal session reports the
    // round
    protected void QueueRound(params string[] ids)
    {
        if (ids.Length == 0)
        {
            ids = ["a", "b"];
        }

        var n = (JsonRead.Int(Task("g")["goal_round"]) ?? 0) + (State("g") == "goal_waiting" ? 0 : 1);
        foreach (var id in ids)
        {
            Add(id, new JsonObject { ["title"] = id, ["goal"] = "g", ["goal_round"] = n });
        }

        Report("g", "planner", "round", summary: "каркас", details: "критерии: 1) собирается");
        Claude.FinishTurn(Sid("g", "planner"));
    }

    protected void Plan(string tid, int pr, string? body = null)
    {
        Gh.AddPr(pr, tid, body: body ?? FakeGh.Plan);
        Report(tid, "planner", "plan_ready", pr, complexity: "complex");
        Claude.FinishTurn(Sid(tid, "planner"));
    }

    /// <summary>The last prompt that woke the session.</summary>
    protected string Woken(string sid) => JsonRead.Str(Claude.Resumed.Last(r => JsonRead.Str(r["sid"]) == sid)["prompt"]);

    /// <summary>How many times the goal session was woken.</summary>
    protected int GoalWakes => Claude.Resumed.Count(r => JsonRead.Str(r["sid"]) == Sid("g", "planner"));

    /// <summary>The goal waits for its round 1 of these tasks, their planners work.</summary>
    protected void Round(params string[] ids)
    {
        StartGoal();
        QueueRound(ids);
        Tick();
    }

    /// <summary>A pass in which the task stops with this code; the other tasks take their usual step.</summary>
    protected List<JsonObject> Stop(string tid, string code, string reason = "сломалось") =>
        new Stopping(Store, Clis, Gh, Spawners, tid, code, reason).Tick();

    /// <summary>The wait before the retry of the queue is over.</summary>
    protected void RetryTimeCame(string tid)
    {
        var t = Task(tid);
        t["goal_stop"]!["at"] = Ago(Dispatcher.GoalRetryWait + 1);
        Store.SaveTask(t);
    }

    /// <summary>The goal session ended its turn some minutes ago: the queue looks at it again.</summary>
    protected void GoalTurnEnds()
    {
        Claude.FinishTurn(Sid("g", "planner"), minutesAgo: 5);
        Age("g", 5);
    }

    /// <summary>The goal session reports its decisions and ends its turn; returns the events of the pass that reads them.</summary>
    protected List<JsonObject> Resolve(params JsonObject[] actions)
    {
        Report("g", "planner", "resolve", summary: "решил", details: new JsonArray([.. actions]).ToJsonString());
        GoalTurnEnds();
        return Tick();
    }

    protected static JsonObject Decision(string task, string action, string note = "", params string[] paths)
    {
        var o = new JsonObject { ["task"] = task, ["action"] = action, ["note"] = note };
        if (paths.Length > 0)
        {
            o["paths"] = Strings(paths);
        }

        return o;
    }

    protected static JsonArray Strings(params string[] values) => new([.. values.Select(v => (JsonNode?)v)]);

    /// <summary>The protected paths that aiflow itself allowed to the task.</summary>
    protected List<string> Granted(string tid) =>
        [.. (Task(tid)["goal_allowed_paths"] as JsonArray ?? []).Select(x => JsonRead.Str(x))];

    /// <summary>The last words of the planner of the task.</summary>
    protected void Says(string tid, string text)
    {
        var row = new JsonObject
        {
            ["type"] = "assistant",
            ["message"] = new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
            },
        };
        Env.Transcript($"{Conversation(tid, "planner")}.jsonl", row.ToJsonString() + "\n", "p");
    }

    private sealed class Stopping(Store store, SessionClis clis, IGh gh, DispatchSpawners spawners, string tid, string code, string reason)
        : Dispatcher(store, clis, gh, spawners, mergeInspect: (_, _) => new MergeCheck("wait", string.Empty, 0, true))
    {
        protected override void Advance(JsonObject t)
        {
            if (JsonRead.Str(t["id"]) == tid)
            {
                ToHuman(t, reason, code);
                return;
            }

            base.Advance(t);
        }
    }
}
