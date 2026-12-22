using System.Text.Json.Nodes;
using P = Aiflow.Queue.Prompts.Prompts;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>
/// <c>Goal</c> of <c>test_goal.py</c>: the goal session queues tasks in rounds, and the result of a round wakes it.
/// The approval of the plans of goal tasks is in <see cref="GoalApprovalTests"/>.
/// </summary>
public sealed class GoalTests : ProjectCase
{
    private static readonly string Questions =
        FakeGh.Plan + "\n## Open questions\n- Postgres или SQLite?\n## Acceptance criteria\n- [ ] работает\n";

    private string StartGoal(JsonObject? fields = null)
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

    // aiflow enqueue --goal g (the command is ported by dotnet-cli): the tasks get the goal and the round as
    // cmd_enqueue gives them, then the goal session reports the round
    private void QueueRound(params string[] ids)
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

    private void Plan(string tid, int pr, string? body = null)
    {
        Gh.AddPr(pr, tid, body: body ?? FakeGh.Plan);
        Report(tid, "planner", "plan_ready", pr, complexity: "complex");
        Claude.FinishTurn(Sid(tid, "planner"));
    }

    private string Woken(string sid) => JsonRead.Str(Claude.Resumed.Last(r => JsonRead.Str(r["sid"]) == sid)["prompt"]);

    [Fact]
    public void GoalSessionStartsWithoutASlotAndGetsTheGoalBrief()
    {
        SetConfig(new JsonObject { ["concurrency"] = 1 });
        Add("busy");
        Tick(); // an ordinary task took the only slot
        StartGoal();
        Assert.Equal("goal_working", State("g"));
        var launched = LastLaunched;
        Assert.Equal("aiflow:planner", JsonRead.Str(launched["agent"]));
        Assert.Equal("planner: g", JsonRead.Str(launched["name"]));
        Assert.Equal("opus", JsonRead.Str(launched["model"]));
        foreach (var part in new[] { "aiflow enqueue --goal g", "--status round", "--status done", "at most 10 rounds" })
        {
            Assert.Contains(part, JsonRead.Str(launched["prompt"]));
        }
    }

    [Fact]
    public void RoundIsQueuedAndTheGoalWaitsForIt()
    {
        StartGoal();
        QueueRound();
        var events = Tick();
        Assert.Equal("goal_waiting", State("g"));
        foreach (var id in new[] { "a", "b" })
        {
            Assert.Equal("g", JsonRead.Str(Task(id)["goal"]));
            Assert.Equal(1, JsonRead.Int(Task(id)["goal_round"]));
        }

        Assert.Contains("goal_round", Kinds(events));
        Assert.Equal(["a", "b"], ((JsonArray)((JsonArray)Task("g")["goal_log"]!)[0]!["tasks"]!).Select(x => JsonRead.Str(x)));
        Assert.Contains("критерии", File.ReadAllText(Path.Combine(Store.Runs, "g", "goal-notes.md")));
        // the tasks of a goal are ordinary tasks: their planners already work
        Assert.Equal("planning", State("a"));
        Assert.Equal("planning", State("b"));
        Assert.Contains("step of the goal g", JsonRead.Str(LastLaunched["prompt"]));
    }

    [Fact]
    public void OpenQuestionsAreDecidedByThePlannerItself()
    {
        StartGoal();
        QueueRound("a");
        Tick();
        Plan("a", 12, Questions);
        Tick();
        Tick();
        Assert.Equal("plan_review", State("a"));
        Assert.Contains("Nobody will answer the Open questions", LastResumed);
        Assert.Contains("Postgres или SQLite?", LastResumed);
        // the planner decided itself and removed the questions from the plan
        Gh.Prs[12]["body"] = FakeGh.Plan;
        Report("a", "planner", "plan_ready", 12, complexity: "complex");
        Claude.FinishTurn(Sid("a", "planner"));
        Tick();
        Tick();
        Assert.Contains(State("a"), new[] { "approved", "in_progress" });
    }

    [Fact]
    public void FinishedRoundWakesTheGoalSessionWithItsResult()
    {
        var sid = StartGoal();
        QueueRound();
        Tick();
        Patch("a", new JsonObject { ["state"] = "merged", ["pr"] = 21 });
        Tick();
        Assert.Equal("goal_waiting", State("g")); // b still runs
        Patch("b", new JsonObject { ["state"] = "needs_human", ["human_reason"] = "нет доступа к базе" });
        Tick();
        Assert.Equal("goal_working", State("g"));
        var woke = Woken(sid);
        foreach (var part in new[]
        {
            "Round 1 of the goal g is finished", "- a (a): merged, PR #21", "нет доступа к базе", "aiflow cancel",
            "Rounds left: 9", "goal-notes.md",
        })
        {
            Assert.Contains(part, woke);
        }
    }

    [Fact]
    public void GoalReached()
    {
        // the toast of the event (toast_items of the service) is ported by dotnet-service
        StartGoal();
        QueueRound("a");
        Tick();
        Patch("a", new JsonObject { ["state"] = "merged", ["pr"] = 21 });
        Tick();
        Report("g", "planner", "done", summary: "заметки работают", details: "как запустить: npm start");
        var events = Tick();
        Assert.Equal("done", State("g"));
        var kinds = Kinds(events);
        Assert.Contains("goal_done", kinds);
        Assert.Contains("заметки работают", JsonRead.Str(events.First(e => JsonRead.Str(e["kind"]) == "goal_done")["text"]));
        Assert.Contains("batch_done", kinds); // the batch ended when the goal ended
    }

    [Fact]
    public void NoBatchDoneBetweenRounds()
    {
        StartGoal();
        QueueRound("a");
        Tick();
        Patch("a", new JsonObject { ["state"] = "merged", ["pr"] = 21 });
        Assert.DoesNotContain("batch_done", Kinds(Tick()));
    }

    [Fact]
    public void RoundsRunOutThenRetryGivesMore()
    {
        var sid = StartGoal(new JsonObject { ["goal_max_rounds"] = 1 });
        QueueRound("a");
        Tick();
        Patch("a", new JsonObject { ["state"] = "merged", ["pr"] = 21 });
        Tick();
        Assert.Equal("needs_human", State("g"));
        Assert.Contains("«Повторить» даст ещё кругов", JsonRead.Str(Task("g")["human_action"]));
        Patch("g", new JsonObject { ["retry_requested"] = true });
        var before = Claude.Resumed.Count;
        Tick();
        Tick();
        Assert.Equal("goal_working", State("g"));
        Assert.True(Claude.Resumed.Count > before);
        Assert.Contains("Rounds left: 10", Woken(sid));
    }

    [Fact]
    public void MoreRoundsResumeAGoalWhoseRoundsRanOut()
    {
        var sid = StartGoal(new JsonObject { ["goal_max_rounds"] = 1 });
        QueueRound("a");
        Tick();
        Patch("a", new JsonObject { ["state"] = "merged", ["pr"] = 21 });
        Tick();
        Assert.Equal("needs_human", State("g"));
        Assert.Equal("out", JsonRead.Str(LiveRow("g")["goal_info"]!["state"]));

        Store.Command(new JsonObject { ["cmd"] = "goal_rounds", ["id"] = "g", ["n"] = 3 });
        var events = Tick();
        Tick();

        Assert.Contains("goal_rounds_added", Kinds(events));
        Assert.Equal("goal_working", State("g"));
        Assert.Equal(3, JsonRead.Int(Task("g")["goal_extra_rounds"]));
        Assert.Contains("Rounds left: 3", Woken(sid)); // only the rounds given, no default extra on top
    }

    [Fact]
    public void MoreRoundsOfARunningGoalOnlyRaiseItsLimit()
    {
        StartGoal();
        QueueRound("a");
        Tick();
        Assert.Equal("goal_waiting", State("g"));

        Store.Command(new JsonObject { ["cmd"] = "goal_rounds", ["id"] = "g", ["n"] = 5 });
        Tick();

        Assert.Equal("goal_waiting", State("g"));
        Assert.Equal(5, JsonRead.Int(Task("g")["goal_extra_rounds"]));
        Assert.NotEqual(true, Task("g")["retry_requested"]?.GetValue<bool>());
        Assert.Equal(15, JsonRead.Int(LiveRow("g")["goal_info"]!["max"]));
    }

    [Fact]
    public void MoreRoundsOfAGoalThatAsksTheHumanOnlyRaiseItsLimit()
    {
        var sid = StartGoal();
        QueueRound("a");
        Tick();
        // the goal waits for an answer to its question, not for more rounds
        Patch("g", new JsonObject { ["state"] = "needs_human", ["human_reason"] = "Postgres или SQLite?" });
        Assert.Equal("human", JsonRead.Str(LiveRow("g")["goal_info"]!["state"]));
        int Woke() => Claude.Resumed.Count(r => JsonRead.Str(r["sid"]) == sid);
        var resumed = Woke();

        Store.Command(new JsonObject { ["cmd"] = "goal_rounds", ["id"] = "g", ["n"] = 4 });
        Tick();
        Tick();

        Assert.Equal("needs_human", State("g"));
        Assert.Equal(4, JsonRead.Int(Task("g")["goal_extra_rounds"]));
        Assert.NotEqual(true, Task("g")["retry_requested"]?.GetValue<bool>());
        Assert.Equal(resumed, Woke()); // the goal session is not woken
        Assert.Equal("human", JsonRead.Str(LiveRow("g")["goal_info"]!["state"]));
    }

    [Fact]
    public void RoundWithoutTasksIsNotAccepted()
    {
        StartGoal();
        Report("g", "planner", "round", summary: "ничего");
        Claude.FinishTurn(Sid("g", "planner"));
        Tick();
        Assert.Equal("goal_working", State("g"));
        Assert.Contains("without a final report", LastResumed);
    }

    [Fact]
    public void PanelShowsTheRound()
    {
        StartGoal();
        QueueRound();
        Tick();
        var g = LiveRow("g");
        Assert.Equal(1, JsonRead.Int(g["goal_info"]!["round"]));
        Assert.Equal(2, JsonRead.Int(g["goal_info"]!["tasks"]));
        Assert.Contains("круг 1 из 10", JsonRead.Str(g["activity"]));
        Assert.Equal("waiting", JsonRead.Str(g["goal_info"]!["state"]));
        var round = (JsonObject)g["goal_info"]!["log"]![0]!;
        Assert.Equal((2, 2, 0), (JsonRead.Int(round["total"]), JsonRead.Int(round["running"]), JsonRead.Int(round["merged"])));
        Assert.False(string.IsNullOrEmpty(JsonRead.Str(round["at"])));
        var a = LiveRow("a");
        Assert.Equal("g", JsonRead.Str(a["goal"]));
        Assert.Equal(1, JsonRead.Int(a["goal_round"]));
    }

    [Fact]
    public void GoalAmendmentChangesTheCourse()
    {
        StartGoal();
        QueueRound("a");
        Tick();
        var text = P.AmendPrompt(Task("g"), "planner", "goal_waiting",
            [new JsonObject { ["n"] = 1, ["at"] = Ago(0), ["text"] = "без логина" }], live: false);
        Assert.Contains("course of the goal", text);
        Assert.Contains("aiflow enqueue --goal g", text);
    }
}
