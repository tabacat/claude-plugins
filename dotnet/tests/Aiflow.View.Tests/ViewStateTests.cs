using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;

namespace Aiflow.View.Tests;

/// <summary>
/// The state of the panel (<see cref="ViewState.BuildState"/>): the dates, the cost, the board steps, the models, the
/// pauses, the questions and the sessions of a task. No queue pass runs here: what a pass does (a change of the state,
/// the usage) is written into the task as the pass leaves it.
/// </summary>
[Collection(ProcessStateCollection.Name)]
public sealed class ViewStateTests : ViewCase
{
    private const long M = 1_000_000;
    private static readonly int Final = TaskStates.Station["done"];

    [Fact]
    public void CanDesignSaysTheProjectHasAUiPreviewAndNotItsCommand()
    {
        Assert.False((bool)State()["can_design"]!);
        Store.SetConfig("ui_preview", J("""{"command": "npm run secret-storybook"}"""));
        var state = State();
        Assert.True((bool)state["can_design"]!);
        Assert.DoesNotContain("secret-storybook", state.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void TheOldAndNewSettingsOfAJournalLineAreNotInTheState()
    {
        Store.Event("config", null, "max_rounds: 5 → 4", new Actor("acme", "Acme"), new JsonObject { ["max_rounds"] = new JsonObject { ["old"] = "s-old", ["new"] = 4 } });
        var state = State().ToJsonString();
        Assert.Contains("max_rounds: 5", state, StringComparison.Ordinal);
        Assert.DoesNotContain("s-old", state, StringComparison.Ordinal);
        Assert.Contains("s-old", File.ReadAllText(Path.Combine(Store.Runs, "events.jsonl")), StringComparison.Ordinal);
    }

    [Fact]
    public void TheStoredWorkOfTheSessionsIsNotInTheState()
    {
        AddNew("a", new JsonObject { ["state"] = "in_progress" });
        var before = Row()["activity"]?.ToJsonString();
        var t = Store.Task("a")!;
        t["session_activity"] = J("""{"s-secret": {"role": "worker", "compactions": ["2026-12-14T10:00:00Z"], "turns": [], "log": "1:2"}}""");
        Store.SaveTask(t);
        Assert.False(Row().ContainsKey("session_activity"));
        Assert.Equal(before, Row()["activity"]?.ToJsonString());
        Assert.DoesNotContain("s-secret", State().ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void AutomaticApprovalIsInTheRowOnlyOfATaskThatCanHaveIt()
    {
        AddNew("off");
        AddNew("on", new JsonObject { ["auto_approve"] = new JsonObject { ["at"] = Ago(1), ["by"] = "cli" } });
        AddNew("goal", new JsonObject { ["kind"] = "goal" });
        AddNew("live", new JsonObject { ["interactive"] = true });
        AddNew("merged", new JsonObject { ["state"] = "merged" });
        Assert.False((bool)Row("off")["auto_approve"]!);
        Assert.True((bool)Row("on")["auto_approve"]!);
        Assert.All(new[] { "goal", "live", "merged" }, id => Assert.False(Row(id).ContainsKey("auto_approve"), id));
        Assert.Contains("\nАвтоодобрение (план одобряет очередь): on\n", Status.Text(State(), Clock) + "\n", StringComparison.Ordinal);
    }

    [Fact]
    public void TheRowNamesThePluginThatQueuedTheTaskAndNotItsKey()
    {
        AddNew("mine");
        AddNew("a", new JsonObject { ["queued_by"] = new JsonObject { ["plugin"] = "acme", ["key"] = "s-secret-key" } });
        Assert.Null(Row("mine")["queued_by"]);
        Assert.Equal("acme", (string?)Row("a")["queued_by"]);
        Assert.DoesNotContain("s-secret-key", State().ToJsonString(), StringComparison.Ordinal);
    }

    // -- the PR and the last activity

    [Fact]
    public void PrStateIsNullWithoutAPr()
    {
        AddNew("a", new JsonObject { ["state"] = "planning" });
        Assert.Null(Row()["pr_state"]);
    }

    [Fact]
    public void LastActivityIsTheLastWriteOfAWorkingSession()
    {
        AddNew("a", new JsonObject
        {
            ["state"] = "in_progress",
            ["pr"] = 7,
            ["sessions"] = J("""{"planner": [{"id": "p1", "session_id": "uuid-planner-a"}], "worker": [{"id": "w1", "session_id": "uuid-worker-a"}]}"""),
        });
        JsonObject Live(string state) => new() { ["w1"] = new JsonObject { ["state"] = state } };
        Assert.Null(Row(sessions: Live("working"))["active_at"]); // no transcript yet
        var log = Env.Transcript("uuid-worker-a.jsonl", "{}\n");
        File.SetLastWriteTimeUtc(log, Clock.Now.UtcDateTime.AddMinutes(-4));
        Assert.Equal(4, Time.AgeMinutes((string?)Row(sessions: Live("working"))["active_at"], Clock), 0.5);
        Assert.Null(Row(sessions: Live("done"))["active_at"]); // the session ended its turn: no work goes on
        // the reviewer reads the PR while the session is silent: the work is its last step
        var at = Time.Iso();
        AiflowJson.Write(Path.Combine(Store.Runs, "a", "phase.json"), new JsonObject { ["pid"] = Environment.ProcessId, ["at"] = at, ["phase"] = "reviewer" });
        Assert.Equal(at, (string?)Row(sessions: Live("done"))["active_at"]);
    }

    // -- CD of the last merge

    [Theory]
    [InlineData("ok", "ok")]
    [InlineData("fail", "fail")]
    [InlineData("running", "running")]
    [InlineData("none", null)]
    public void CdIsTheStateOfTheQueueRecord(string recorded, string? expected)
    {
        var q = Store.Queue();
        q["cd"] = new JsonObject { ["task"] = "a", ["pr"] = 7, ["state"] = recorded };
        Store.SaveQueue(q);
        Assert.Equal(expected, (string?)State()["cd"]);
    }

    [Fact]
    public void CdIsNullWithoutARecord()
    {
        var state = State();
        Assert.True(state.ContainsKey("cd"));
        Assert.Null(state["cd"]);
    }

    // -- the dates of a task

    [Fact]
    public void StateGivesTheCreationTimeAndTheLastChange()
    {
        AddNew("a", new JsonObject { ["created_at"] = Ago(120), ["state_at"] = Ago(120), ["history"] = new JsonArray(new JsonObject { ["at"] = Ago(120), ["event"] = "created" }) });
        var row = Row();
        Assert.Equal((string?)row["created_at"], (string?)row["updated_at"]);
        var t = Store.Task("a")!;
        SetState(t, "planning", Ago(0)); // the pass took the task to planning: updated now, created as before
        Store.SaveTask(t);
        row = Row();
        Assert.Equal((string?)Store.Task("a")!["created_at"], (string?)row["created_at"]);
        Assert.True(Time.ParseIso((string?)row["updated_at"]) > Time.ParseIso((string?)row["created_at"]));
    }

    [Fact]
    public void AnAmendmentCountsAsAnUpdate()
    {
        var t = new JsonObject { ["created_at"] = Ago(60), ["state_at"] = Ago(50), ["amendments"] = new JsonArray(new JsonObject { ["at"] = Ago(5) }) };
        Assert.Equal(Ago(5), ViewState.TaskUpdatedAt(t));
    }

    [Fact]
    public void StatusTableShowsBothDates()
    {
        AddNew("a");
        var head = Status.Text(State(), Clock).Split('\n')[1];
        Assert.Contains("создана", head);
        Assert.Contains("обновлена", head);
        Assert.Equal("—", Formats.When(null, Clock));
    }

    // -- the cost

    [Fact]
    public void SessionInTwoRolesIsCountedOnce()
    {
        // the planner did the task itself: its session is recorded as the worker too, the usage is the same record
        AddNew("a", new JsonObject
        {
            ["state"] = "in_review",
            ["pr"] = 7,
            ["sessions"] = J("""{"planner": [{"id": "p1", "session_id": "uuid-s1"}], "worker": [{"id": "p1", "session_id": "uuid-s1"}]}"""),
            ["usage"] = J("""{"uuid-s1": {"role": "planner", "model": "claude-opus-5-5", "models": {"claude-opus-5-5": {"input": 1000, "output": 500, "cache_read": 0, "cache_write": 0, "cache_write_1h": 0}}}}"""),
        });
        var row = Row();
        Assert.Equal(500, N(row["usage"]!["claude-opus-5-5"]!["output"]));
        Assert.Equal(1500, N(row["tokens"]));
    }

    [Fact]
    public void TaskAndProjectTotals()
    {
        var fresh = """{"input": 1000000, "output": 0, "cache_read": 0, "cache_write": 0, "cache_write_1h": 0}""";
        var old = """{"input": 0, "output": 0, "cache_read": 0, "cache_write": 1000000}"""; // an older version: no split
        AddNew("a", new JsonObject { ["usage"] = J("""{"s1": {"role": "worker", "model": "claude-sonnet-5-5", "models": {"claude-sonnet-5-5": FRESH, "mystery-model": FRESH}}}""".Replace("FRESH", fresh)) });
        AddNew("b", new JsonObject
        {
            ["usage"] = J("""
                {"s2": {"role": "planner", "model": "claude-opus-5-5", "models": {"claude-opus-5-5": OLD}},
                 "s3": {"role": "worker", "model": "claude-sonnet-5-5", "models": {"claude-sonnet-5-5": FRESH}}}
                """.Replace("FRESH", fresh).Replace("OLD", old)),
        });
        var st = State();
        var tasks = (JsonArray)st["tasks"]!;
        var (a, b) = (tasks[0]!, tasks[1]!);
        Assert.Equal(2.0, (double)a["cost"]!, 6); // a model without a price is not in the sum
        Assert.Null(a["usage"]!["mystery-model"]!["cost"]);
        Assert.Equal(8.0 + 2.0, (double)b["cost"]!, 6); // the old cache write counts as the hour one: 4 × 2
        Assert.Equal(12.0, (double)st["cost"]!, 6);
        Assert.Equal("""["mystery-model"]""", Compact(st["unpriced"]));
        Assert.Equal(2 * M, N(st["usage"]!["claude-sonnet-5-5"]!["input"]));
        Assert.Equal(4.0, (double)st["usage"]!["claude-sonnet-5-5"]!["cost"]!, 6);
    }

    // -- the usage and the activity of the reviewer

    [Fact]
    public void ReviewerSpendJoinsTheTaskAndProjectTotals()
    {
        Ready("a", 1);
        WriteRuns("a", RunOf(), RunOf(("session", "ses_2"), ("round", 2), ("cost", 0.03)));
        CollectReviewer("a");
        var st = State();
        var task = ((JsonArray)st["tasks"]!)[0]!;
        Assert.Equal(0.05, (double)task["usage"]!["opencode-go/deepseek"]!["cost"]!, 6); // the price of opencode, not of the table
        Assert.Equal(2000, N(task["usage"]!["opencode-go/deepseek"]!["input"]));
        Assert.Equal(0.05, (double)task["cost"]!, 6);
        Assert.Equal(0.05, (double)st["cost"]!, 6);
        Assert.Equal("[]", Compact(st["unpriced"]));
        Assert.Equal("ses_2", (string?)task["reviewer_session"]);
    }

    [Fact]
    public void LastRoundIsCountedWhenThePrMerges()
    {
        Ready("a", 1);
        WriteRuns("a", RunOf());
        Patch("a", new JsonObject { ["state"] = "merged" });
        CollectReviewer("a"); // the merge takes the usage of the last round before the cleanup
        Assert.Equal(0.02, (double)Row()["cost"]!, 6);
    }

    [Fact]
    public void ActivityShowsWhatTheReviewerIsDoing()
    {
        Ready("a", 1);
        Patch("a", new JsonObject { ["state"] = "in_review" });
        AiflowJson.Write(Path.Combine(Store.Runs, "a", "phase.json"), new JsonObject
        {
            ["pid"] = Environment.ProcessId,
            ["at"] = Time.Iso(),
            ["since"] = Time.Iso(),
            ["phase"] = "reviewer",
            ["round"] = 2,
            ["doing"] = "читает Import.cs",
            ["steps"] = 7,
            ["tokens"] = 66000,
        });
        Assert.Equal("ревьюер opencode, раунд 2/5: читает Import.cs, шаг 7, 66k токенов",
            (string?)Row(sessions: J("""{"w-a": {"state": "done"}}"""))["activity"]);
    }

    [Fact]
    public void SessionErrorShowsWhileTheSessionIsFailed()
    {
        Ready("a", 1);
        const string Failed = """{"w-a": {"state": "blocked", "error": "fetch failed", "updatedAt": "2026-12-14T08:00:00Z"}}""";

        Assert.Equal("""{"text":"fetchfailed","at":"2026-12-14T08:00:00Z"}""", Compact(Row(sessions: J(Failed))["session_error"]));
        Assert.Null(Row(sessions: J("""{"w-a": {"state": "working"}}"""))["session_error"]);

        Patch("a", new JsonObject { ["limit_stopped"] = J("""{"at": "2026-12-14T08:00:00Z"}""") });
        Assert.Null(Row(sessions: J(Failed))["session_error"]);

        Patch("a", new JsonObject { ["limit_stopped"] = null, ["state"] = "merged" });
        Assert.Null(Row(sessions: J(Failed))["session_error"]);
    }

    [Fact]
    public void NetworkStoppedShowsActivityAndSuppressesSessionError()
    {
        Ready("a", 1);
        const string Failed = """{"w-a": {"state": "blocked", "error": "fetch failed", "updatedAt": "2026-12-14T08:00:00Z"}}""";

        Patch("a", new JsonObject { [TaskKeys.NetworkStopped] = J("""{"sid": "w-a", "role": "worker", "at": "2026-12-14T08:00:00Z", "error": "fetch failed"}""") });
        var row = Row(sessions: J(Failed));
        Assert.Null(row["session_error"]);
        Assert.Equal(Lang.L("нет сети — перезапустится автоматически при появлении связи",
            "no network — will restart automatically when online"), (string?)row["activity"]);
    }

    // the dispatcher writes review_wait when a PR with the same files is in review
    [Fact]
    public void PanelSaysWhichReviewAPrWithSharedFilesWaitsFor()
    {
        Ready("a", 1);
        Patch("a", new JsonObject { ["state"] = "in_review" });
        Ready("b", 2);
        Patch("b", new JsonObject { ["review_wait"] = "a" });
        Assert.Equal("ждёт ревью a: общие файлы", (string?)Row("b", J("""{"w-b": {"state": "done"}}"""))["activity"]);
    }

    // -- the steps of the board

    [Fact]
    public void QuestionGoesFromThePlanStepToDone()
    {
        var plan = TaskStates.Station["planning"];
        var between = Enumerable.Range(plan + 1, Final - plan - 1).ToList();
        AddNew("a", new JsonObject { ["kind"] = "ask" });
        Assert.Equal(P(0, between), Position()); // the steps after the plan are pale in advance
        Move("a", "planning");
        Assert.Equal(P(plan, between), Position());
        Move("a", "answered");
        Patch("a", new JsonObject { ["answer"] = new JsonObject { ["summary"] = "вот ответ" } });
        Assert.Equal("answered", (string?)Row()["state"]);
        Assert.Equal(P(Final, between), Position());
        Patch("a", new JsonObject { ["state"] = "done" });
        Assert.Equal(P(Final, between), Position());
    }

    [Fact]
    public void QuestionThatBecameAPlanShowsTheWholePath()
    {
        AddNew("a", new JsonObject { ["kind"] = "ask" });
        Move("a", "planning");
        Move("a", "plan_review");
        Patch("a", new JsonObject { ["pr"] = 7, ["complexity"] = "complex" });
        Assert.Equal(P(TaskStates.Station["plan_review"], []), Position());
    }

    [Fact]
    public void OrdinaryTaskHasNoSkippedStepsUntilItSkipsOne()
    {
        AddNew("a");
        Assert.Equal("[]", Compact(Row()["skipped"]));
        Move("a", "planning");
        Assert.Equal("[]", Compact(Row()["skipped"]));
    }

    [Fact]
    public void MergedTaskStandsOnDoneWithEveryStepPassed()
    {
        AddNew("a");
        foreach (var st in (string[])["planning", "plan_review", "approved", "in_progress", "ready", "in_review", "merged"])
        {
            Move("a", st);
        }

        Patch("a", new JsonObject { ["pr"] = 7 });
        Assert.Equal(P(Final, []), Position());
    }

    [Fact]
    public void DelegatedTaskSkipsThePlanDiscussion()
    {
        AddNew("a");
        Move("a", "planning");
        Move("a", "in_progress");
        Assert.Equal($"[{TaskStates.Station["plan_review"]}]", Compact(Row()["skipped"]));
    }

    [Fact]
    public void TaskDoneWithoutAPrSkipsReviewAndMerge()
    {
        AddNew("a");
        Move("a", "planning");
        Move("a", "done");
        Assert.Equal(P(Final, [2, 3, 4, 5, 6]), Position());
    }

    [Fact]
    public void PlannerThatDidTheTaskItselfPassedTheImplementationStep()
    {
        var t = J("""
            {"state": "merged", "route": "self", "history": [
             {"from": null, "to": "new"}, {"from": "new", "to": "planning"}, {"from": "planning", "to": "ready"},
             {"from": "ready", "to": "in_review"}, {"from": "in_review", "to": "merged"}]}
            """);
        Assert.Equal(P(Final, [TaskStates.Station["plan_review"]]), Board(t, true));
    }

    [Fact]
    public void SkippedStepsSurviveAHistoryLongerThanItIsKept()
    {
        var t = AddNew("a");
        SetState(t, "planning");
        SetState(t, "in_progress");
        for (var i = 0; i < TaskStates.HistoryKeep; i++)
        {
            // the task goes between the implementation and the review queue many times
            SetState(t, "ready");
            SetState(t, "in_progress");
        }

        var history = (JsonArray)t["history"]!;
        Assert.Equal(TaskStates.HistoryKeep, history.Count);
        Assert.DoesNotContain("planning", history.Select(h => (string?)h!["to"])); // the start of the history is cut
        Assert.Equal(P(TaskStates.Station["in_progress"], [TaskStates.Station["plan_review"]]), Board(t, true));
    }

    [Fact]
    public void TaskOfAnOlderVersionWithACutHistoryShowsEarlyStepsAsPassed()
    {
        var t = new JsonObject { ["state"] = "in_progress", ["history"] = new JsonArray() };
        for (var i = 0; i < TaskStates.HistoryKeep; i++)
        {
            ((JsonArray)t["history"]!).Add(new JsonObject { ["from"] = "ready", ["to"] = "in_progress" });
        }

        Assert.Equal(P(TaskStates.Station["in_progress"], []), Board(t, true));
    }

    [Fact]
    public void ApprovedPrThatWaitsForTheMergeStandsOnTheMergeStep()
    {
        var (review, merge) = (TaskStates.Station["in_review"], TaskStates.Station["merged"]);
        var t = J("""{"state": "in_review", "stations": [0, 1, 2, 3, 4, 5]}""");
        Assert.Equal(P(review, []), Board(t, true));
        t["approved_sha"] = "abc"; // the approval alone does not move the step: the commit can change, CI can fail
        Assert.Equal(P(review, []), Board(t, true));
        t["awaiting_merge"] = true;
        Assert.Equal(P(merge, []), Board(t, true)); // the review is passed, the "Review" step is behind
    }

    [Fact]
    public void ReviewThatIsMergingStandsOnTheMergeStep()
    {
        var (review, merge) = (TaskStates.Station["in_review"], TaskStates.Station["merged"]);
        Ready("a", 1);
        // the steps the dispatcher records on its transitions: everything before the review is passed
        Patch("a", new JsonObject { ["state"] = "in_review", ["stations"] = new JsonArray(0, 1, 2, 3, 4, 5) });
        Assert.Equal(P(review, []), Position());
        AiflowJson.Write(Path.Combine(Store.Runs, "a", "phase.json"),
            new JsonObject { ["pid"] = Environment.ProcessId, ["at"] = Time.Iso(), ["phase"] = "merge" });
        Assert.Equal(P(merge, []), Position()); // the "Review" step is passed, "Merge" is current
        AiflowJson.Write(Path.Combine(Store.Runs, "a", "phase.json"),
            new JsonObject { ["pid"] = Environment.ProcessId, ["at"] = Time.Iso(), ["phase"] = "ci" });
        Assert.Equal(P(review, []), Position());
    }

    [Fact]
    public void ApprovalTheQueueHasNotReadYetStandsOnTheMergeStep()
    {
        // this happened: the review process removed phase.json on approval, and the step went Merge, Review, merged
        var (review, merge) = (TaskStates.Station["in_review"], TaskStates.Station["merged"]);
        Ready("a", 1);
        Patch("a", new JsonObject { ["state"] = "in_review", ["stations"] = new JsonArray(0, 1, 2, 3, 4, 5) });
        AiflowJson.Write(Path.Combine(Store.Runs, "a", "report.json"),
            new JsonObject { ["role"] = "worker", ["status"] = "approved", ["rid"] = "r7" });
        Assert.Equal(P(merge, []), Position());

        // the dispatcher read it: without awaiting_merge (red CI) the task is back in the review
        Patch("a", new JsonObject { ["report_seen"] = "r7" });
        Assert.Equal(P(review, []), Position());

        Patch("a", new JsonObject { ["report_seen"] = "r6" });
        AiflowJson.Write(Path.Combine(Store.Runs, "a", "report.json"),
            new JsonObject { ["role"] = "worker", ["status"] = "changes_requested", ["rid"] = "r7" });
        Assert.Equal(P(review, []), Position());
    }

    [Fact]
    public void CancelledTaskStaysWhereItStopped()
    {
        var t = J("""{"state": "cancelled", "history": [{"from": "new", "to": "planning"}, {"from": "planning", "to": "cancelled"}]}""");
        Assert.Equal(P(TaskStates.Station["planning"], []), Board(t, false));
    }

    // -- the models and their cycles

    [Fact]
    public void ModelsAreVisibleInTheState()
    {
        AddNew("a", new JsonObject { ["planner_model"] = "fable" });
        Assert.Equal("""{"planner_model":"fable"}""", Compact(Row()["models"]));
    }

    [Fact]
    public void TaskFromAnOlderVersionHasNoCycles()
    {
        AddNew("a", new JsonObject
        {
            ["state"] = "merged",
            ["usage"] = J("""{"uuid": {"role": "worker", "model": "claude-sonnet-5-5", "input": 5, "output": 5, "cache_read": 0, "cache_write": 0, "models": {}}}"""),
        });
        Assert.Equal("{}", Compact(Row()["cycles"]));
    }

    [Fact]
    public void StatsGiveCyclesOfAFinishedTaskByRole()
    {
        foreach (var (tid, n) in (ReadOnlySpan<(string, int)>)[("a", 100), ("b", 200), ("c", 300)])
        {
            AddNew(tid, new JsonObject
            {
                ["state"] = "merged",
                ["usage"] = J("""{"u": {"role": "worker", "cycles": N, "sub_cycles": 10, "models": {}}, "reviewer": {"role": "reviewer", "cycles": 50, "models": {}}}""".Replace("N", $"{n}")),
            });
        }

        AddNew("d", new JsonObject { ["usage"] = J("""{"u": {"role": "worker", "cycles": 9000, "models": {}}}""") }); // not finished: not in the median
        var stats = Stats.Build(Store, Stats.DefaultDays, null, Clock);
        Assert.Equal(["worker 200 3", "reviewer 50 3", "subagents 10 3"],
            ((JsonArray)stats["cycles"]!).Select(c => $"{c!["role"]} {N(c["median"])} {N(c["tasks"])}"));
        Assert.Contains("Циклов модели на выполненную задачу (медиана): исполнитель — 200, ревьюер — 50, сабагенты — 10", Stats.Text("x", stats));
    }

    // -- the time and the cycles of a step

    [Fact]
    public void TimeIsCountedByBoardStep()
    {
        var steps = Usage.TaskSteps(MergedTask(), Clock).ToDictionary(s => (int)N(s["step"]));
        Assert.Equal(new Dictionary<int, double> { [0] = 5.0, [1] = 15.0, [2] = 40.5, [3] = 60.0, [4] = 10.0, [5] = 30.0 },
            steps.ToDictionary(p => p.Key, p => (double)p.Value["minutes"]!));
        // "needs a person" is the time of the step the task stopped at, and apart: how much of it waited for a person
        Assert.Equal(20.0, (double)steps[3]["human_minutes"]!);
        Assert.Equal(0.0, (double)steps[5]["human_minutes"]!);
    }

    [Fact]
    public void EntryWithoutATransitionDoesNotCutTheStep()
    {
        var hist = StepHistory(("10:05:00", "new", "planning"));
        hist.Add(new JsonObject { ["at"] = Day + "10:10:00+00:00", ["event"] = "split", ["into"] = new JsonArray("b") });
        hist.Add(new JsonObject { ["at"] = Day + "10:25:00+00:00", ["from"] = "planning", ["to"] = "merged" });
        AddNew("a", new JsonObject { ["state"] = "merged", ["history"] = hist });
        Assert.Equal([(0L, 5.0), (1L, 20.0)], Usage.TaskSteps(Store.Task("a")!, Clock).Select(s => (N(s["step"]), (double)s["minutes"]!)));
    }

    [Fact]
    public void CyclesArePutOnTheStepTheTaskWasAt()
    {
        var t = MergedTask(new JsonObject { ["cleaned"] = false, ["state"] = "in_review" });
        ((JsonArray)t["history"]!).RemoveAt(((JsonArray)t["history"]!).Count - 1); // still in review
        // what the queue pass leaves for the transcripts p1 p2 (10:06, 10:07), p3 (10:30), the subagent s1 (10:06:30),
        // w1 (11:10), w2 (11:55), w3 (12:20), w4 (09:00, out of the history) and the reviewer runs of 10:15 and 12:11
        t["usage"] = J("""
            {"uuid-p": {"role": "planner", "model": "claude-opus-5-5", "cycles": 3, "sub_cycles": 1, "models": {},
                        "steps": {"1": {"cycles": 2, "sub": 1}, "2": {"cycles": 1}}},
             "uuid-w": {"role": "worker", "model": "claude-opus-5-5", "cycles": 4, "models": {},
                        "steps": {"3": {"cycles": 2}, "5": {"cycles": 1}}},
             "reviewer": {"role": "reviewer", "model": "m/d", "cycles": 80, "models": {},
                          "steps": {"1": {"cycles": 30}, "5": {"cycles": 50}}}}
            """);
        Store.SaveTask(t);
        var steps = Usage.TaskSteps(Store.Task("a")!, Clock).ToDictionary(s => (int)N(s["step"]), s => Compact(s["cycles"]));
        Assert.Equal("""{"planner":2,"reviewer":30,"subagents":1}""", steps[1]); // "Plan": the planner and the plan review
        Assert.Equal("""{"planner":1}""", steps[2]);                              // "Discussion": the plan rework
        Assert.Equal("""{"worker":2}""", steps[3]);                               // "Implementation"
        Assert.Equal("""{"worker":1,"reviewer":50}""", steps[5]);                 // "Review": fixes and the reviewer
        Assert.Equal(4, N(Usage.TaskCycles(Store.Task("a")!)["worker"])); // w4 is on no step, but in the total
        var row = Row();
        Assert.Equal("""{"worker":2}""", Compact(((JsonArray)row["steps"]!).First(s => N(s!["step"]) == 3)!["cycles"]));
    }

    [Fact]
    public void TaskFromAnOlderVersionHasTimeButNoCycles()
    {
        var t = MergedTask(new JsonObject { ["usage"] = J("""{"u": {"role": "worker", "cycles": 100, "models": {}}}""") });
        Assert.All(Usage.TaskSteps(t, Clock), s => Assert.Equal("{}", Compact(s["cycles"])));
    }

    // -- the pauses

    [Fact]
    public void PanelKnowsTheButtonIsUselessAndWhatToDo()
    {
        Pause("base_missing");
        var paused = State()["paused"]!;
        Assert.Equal("""["base_missing"]""", Compact(paused["reasons"]));
        Assert.Equal(["base_missing"], ((JsonArray)paused["kept"]!).Select(k => (string?)k!["reason"]));
        Assert.Contains("появится на origin", (string?)paused["kept"]![0]!["lifts"]);
    }

    [Fact]
    public void ManualPauseIsNotKept()
    {
        Pause("manual");
        Assert.Equal("[]", Compact(State()["paused"]!["kept"]));
        Assert.Null(ViewState.PausedState(new JsonObject { ["paused"] = null }));
    }

    [Theory]
    [InlineData("queue", "Takt скоро повторит сам: ")]
    [InlineData("goal", "решает сессия цели: ")]
    public void StopThatAiflowHandlesDoesNotWaitForYou(string by, string line)
    {
        AddNew("s", new JsonObject
        {
            ["state"] = "needs_human",
            ["human_reason"] = "упала сборка",
            ["goal"] = "g",
            ["goal_stop"] = new JsonObject { ["by"] = by },
            ["allowed_protected_paths"] = new JsonArray("docs/a.md"),
            ["goal_allowed_paths"] = new JsonArray("docs/b.md", "docs/a.md"),
        });
        var row = Row("s");
        Assert.Null(row["needs"]);
        Assert.StartsWith(line, (string?)row["activity"]);
        Assert.Equal("""["docs/a.md","docs/b.md"]""", Compact(row["allowed_paths"]));

        var t = Store.Task("s")!;
        t.Remove("goal_stop"); // left to the user
        Store.SaveTask(t);
        Assert.NotNull(Row("s")["needs"]);
    }

    // -- the questions of the plan, an amendment that is not in the plan yet

    [Fact]
    public void AnsweredPlannerIsNotWaitingForYou()
    {
        // answered in the planner's chat: while it puts the answer into the plan, the task is not in "Waiting for you"
        PlanReview(new JsonObject { ["plan_questions"] = new JsonArray("Фон?", "Включена?") });
        var row = Row(sessions: J("""{"p1": {"state": "working"}}"""));
        Assert.Null(row["needs"]);
        Assert.Contains("вносит ваши ответы в план", (string?)row["activity"]);
        row = Row(sessions: J("""{"p1": {"state": "done"}}""")); // ended, the plan not updated: the questions wait again
        Assert.Contains("ответить на вопросы планировщика (2)", (string?)row["needs"]);
        Assert.StartsWith("ждёт вас: ответить на вопросы планировщика (2)", (string?)row["activity"]);
        Assert.Equal(2, ((JsonArray)row["questions"]!).Count);
    }

    [Fact]
    public void FinishingPlanReadyTurnShowsNeedsImmediately()
    {
        // planner just reported plan_ready and is still finishing that same turn (turnAt <= plan_at, not revising)
        PlanReview(new JsonObject { ["plan_at"] = "2026-04-06T12:00:05+00:00" });
        var finishing = Row(sessions: J("""{"p1": {"state": "working", "turnAt": "2026-04-06T11:58:00Z"}}"""));
        Assert.Equal("обсудить и одобрить план", (string?)finishing["needs"]);
        Assert.StartsWith("ждёт вас: обсудить и одобрить план", (string?)finishing["activity"]);

        // same turn with open plan_questions shows the questions immediately too
        var t = Store.Task("a")!;
        t["plan_questions"] = new JsonArray("Фон?");
        Store.SaveTask(t);
        var withQuestions = Row(sessions: J("""{"p1": {"state": "working", "turnAt": "2026-04-06T12:00:05+00:00"}}"""));
        Assert.Contains("ответить на вопросы планировщика (1)", (string?)withQuestions["needs"]);

        // user replied in chat / answered questions -> newer turn (turnAt > plan_at) -> reworking hides needs
        var replied = Row(sessions: J("""{"p1": {"state": "working", "turnAt": "2026-04-06T12:00:10+00:00"}}"""));
        Assert.Null(replied["needs"]);
        Assert.Contains("вносит ваши ответы в план", (string?)replied["activity"]);

        // explicit revising flag hides needs even before turnAt advances
        t = Store.Task("a")!;
        t.Remove("plan_questions");
        t[TaskKeys.Revising] = true;
        Store.SaveTask(t);
        var revising = Row(sessions: J("""{"p1": {"state": "working", "turnAt": "2026-04-06T11:58:00Z"}}"""));
        Assert.Null(revising["needs"]);
        Assert.Contains("дорабатывает план", (string?)revising["activity"]);
    }

    [Fact]
    public void RowNamesThePlanAndTheStopOnlyWhileTheyWait()
    {
        (string?, string?) Versions() => ((string?)Row()["plan_at"], (string?)Row()["stop_at"]);
        void To(string state)
        {
            var t = Store.Task("a")!;
            t["state"] = state;
            Store.SaveTask(t);
        }

        PlanReview(new JsonObject { ["plan_at"] = "p", ["state_at"] = "s" });
        Assert.Equal(("p", null), Versions());
        To("needs_human");
        Assert.Equal((null, "s"), Versions());
        To("in_progress");
        Assert.Equal((null, null), Versions());
    }

    [Fact]
    public void PanelCallsTheUserWhenTheAmendmentDoesNotReachThePlanner()
    {
        PlanReview(new JsonObject
        {
            ["plan_at"] = Ago(0),
            ["amendments"] = new JsonArray(new JsonObject
            {
                ["n"] = 1,
                ["at"] = Ago(15),
                ["text"] = "ещё пункт",
                ["source"] = "cli",
                ["author"] = null,
                ["delivered_at"] = null,
            }),
        });
        Assert.Contains("не попало в план", (string?)Row(sessions: J("""{"p1": {"state": "failed"}}"""))["needs"]);
        var working = Row(sessions: J("""{"p1": {"state": "working"}}"""));
        Assert.Null(working["needs"]); // nothing to approve yet
        Assert.Contains("вносит в план дополнение №1", (string?)working["activity"]);
    }

    // -- the sessions of a task, what waits for the queue

    [Fact]
    public void ThePanelListsEverySessionOfTheTask()
    {
        AddNew("a", new JsonObject
        {
            ["sessions"] = J("""
                {"planner": [{"id": "p1", "session_id": "s-1", "started_at": "2026-12-07T10:00:00+00:00", "model": "opus"}],
                 "worker": [{"id": "w1", "session_id": null, "started_at": "2026-12-07T11:00:00+00:00"},
                            {"id": "w2", "session_id": "s-1", "started_at": "2026-12-07T12:00:00+00:00"}]}
                """),
        });
        // a session without its full id (not started yet) is not listed: its transcript cannot be found
        Assert.Equal(["planner 1 p1", "worker 2 w2"], ((JsonArray)Row()["sessions"]!).Select(s => $"{s!["role"]} {N(s["n"])} {s["id"]}"));
    }

    [Fact]
    public void SessionsCarryContextCostAndTokensWhenTheTranscriptHasThem()
    {
        AddNew("a", new JsonObject
        {
            ["sessions"] = J("""
                {"planner": [{"id": "p1", "session_id": "uuid-meta", "started_at": "2026-12-07T10:00:00+00:00", "model": "claude-sonnet-5-5"}],
                 "worker": [{"id": "w1", "session_id": "uuid-none", "started_at": "2026-12-07T11:00:00+00:00"}]}
                """),
        });
        Env.Transcript("uuid-meta.jsonl", """{"type":"assistant","timestamp":"2026-12-07T10:00:00Z","message":{"id":"m1","model":"claude-sonnet-5-5","usage":{"input_tokens":50000,"output_tokens":1000,"cache_read_input_tokens":50000,"cache_creation_input_tokens":0}}}""" + "\n");
        var sessions = ((JsonArray)Row()["sessions"]!).Select(s => (JsonObject)s!).ToList();
        Assert.Equal(50, (int)sessions[0]["context"]!);
        Assert.Equal(51000, (long)sessions[0]["tokens"]!);
        Assert.True((double)sessions[0]["cost"]! > 0);
        Assert.False(sessions[1].ContainsKey("context") || sessions[1].ContainsKey("cost") || sessions[1].ContainsKey("tokens"));
    }

    private sealed class RecordingQueue : IMeterQueue
    {
        public List<(string Sid, bool Active)> Asked { get; } = [];

        public void Enqueue(string sessionId, bool active) => Asked.Add((sessionId, active));
    }

    [Fact]
    public void DeferredMeterLeavesTheNumbersOutAndAsksForThemWithTheTaskPriority()
    {
        const string Usage = """{"type":"assistant","timestamp":"2026-12-07T10:00:00Z","message":{"id":"m1","model":"claude-sonnet-5-5","usage":{"input_tokens":50000,"output_tokens":1000,"cache_read_input_tokens":50000,"cache_creation_input_tokens":0}}}""";
        AddNew("a", new JsonObject
        {
            ["state"] = "in_progress",
            ["sessions"] = J("""{"worker": [{"id": "w1", "session_id": "uuid-open", "started_at": "2026-12-07T10:00:00+00:00"}]}"""),
        });
        AddNew("b", new JsonObject
        {
            ["state"] = "merged",
            ["sessions"] = J("""{"worker": [{"id": "w2", "session_id": "uuid-final", "started_at": "2026-12-07T10:00:00+00:00"}]}"""),
        });
        Env.Transcript("uuid-open.jsonl", Usage + "\n");
        Env.Transcript("uuid-final.jsonl", Usage + "\n");
        var queue = new RecordingQueue();
        SessionMeter.Defer(queue);

        // nothing parsed on the request: no numbers yet, both sessions asked for, the open task's as active
        Assert.False(((JsonObject)((JsonArray)Row("a")["sessions"]!)[0]!).ContainsKey("context"));
        Assert.Contains(("uuid-open", true), queue.Asked);
        Assert.Contains(("uuid-final", false), queue.Asked);

        // the background computed them: the next state has the numbers and asks for nothing
        SessionMeter.Refresh("uuid-open");
        SessionMeter.Refresh("uuid-final");
        queue.Asked.Clear();
        Assert.Equal(50, (int)((JsonArray)Row("b")["sessions"]!)[0]!["context"]!);
        Assert.Empty(queue.Asked);
    }

    [Fact]
    public void AmendPendingSkipsMoved()
    {
        AddNew("panel-x", new JsonObject
        {
            ["state"] = "in_progress",
            ["amendments"] = J("""
                {"a": [{"n": 1, "at": "2026-12-13T08:00:00+00:00", "text": "a", "source": "cli", "author": null, "delivered_at": null, "moved_to": "panel-y"},
                       {"n": 2, "at": "2026-12-13T08:00:00+00:00", "text": "b", "source": "cli", "author": null, "delivered_at": null}]}
                """)["a"]!.DeepClone(),
        });
        Assert.Equal(1, N(Row("panel-x")["amend_pending"]));
    }

    [Fact]
    public void QueuedCancelMarksTheTaskAndItsConfirmedLocalDependentsPending()
    {
        AddNew("a");
        AddNew("b", new JsonObject { ["depends_on"] = new JsonArray("a") });
        AddNew("c");
        Store.Command(new JsonObject
        {
            ["cmd"] = "cancel",
            ["id"] = "a",
            ["with_dependents"] = true,
            ["confirmed"] = new JsonArray("b", "lib/x"),
            ["source"] = "panel",
        });
        Assert.Contains("cancel", Row("a")["pending"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("cancel", Row("b")["pending"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("cancel", Row("c")["pending"]?.ToJsonString() ?? string.Empty, StringComparison.Ordinal);
    }

    // -- the purpose of a session, the reviewer sessions

    [Fact]
    public void WhyOfTheEntryNamesTheSession() =>
        Assert.Equal(ViewState.WakeReasons()["review_fix"], ViewState.SessionPurpose([], 3, J("""{"why": "review_fix"}""")));

    [Fact]
    public void FirstSessionHasNoLabel() =>
        Assert.Null(ViewState.SessionPurpose([], 1, J("""{"started_at": "2026-11-28T18:00:17+00:00"}""")));

    [Fact]
    public void OldEntryTakesTheStateItWasWokenIn()
    {
        var t = J("""
            {"history": [{"at": "2026-11-28T18:25:00+00:00", "to": "ready"},
                         {"at": "2026-11-28T18:26:00+00:00", "to": "in_review"},
                         {"at": "2026-11-28T18:48:00+00:00", "to": "ready"}]}
            """);
        Assert.Equal(ViewState.WakeReasons()["review_fix"], ViewState.SessionPurpose(t, 2, J("""{"started_at": "2026-11-28T18:26:10+00:00"}""")));
    }

    [Fact]
    public void RunsAreGroupedBySession()
    {
        WriteRuns("t1",
            J("""{"session": "ses_a", "at": "2026-12-08T16:21:23+00:00", "kind": "plan", "model": "go/flash"}"""),
            J("""{"session": "ses_b", "at": "2026-12-08T17:01:24+00:00", "model": "go/flash"}"""),
            J("""{"session": "ses_b", "at": "2026-12-08T17:17:17+00:00", "model": "go/flash"}"""));
        var got = ViewState.ReviewerSessions(Store, "t1");
        Assert.Equal(["ses_a 1 1 flash", "ses_b 2 2 flash"], got.Select(s => $"{s["id"]} {N(s["n"])} {N(s["rounds"])} {s["model"]}"));
        Assert.All(got, s => Assert.Equal("reviewer", (string?)s["role"]));
    }

    [Fact]
    public void ReviewerRunsInAHolderCarryItsSession()
    {
        WriteRuns("t1",
            J("""{"session": "ses_a", "at": "2026-12-08T16:21:23+00:00", "model": "go/flash"}"""),
            J("""{"session": "ses_b", "hosted_sid": "opencode-0000abcd", "at": "2026-12-08T17:01:24+00:00", "model": "go/flash"}"""));

        // the id stays the session of the CLI; a run before the holder has no holder session
        Assert.Equal([("ses_a", null), ("ses_b", "opencode-0000abcd")],
            ViewState.ReviewerSessions(Store, "t1").Select(s => ((string?)s["id"], (string?)s["hosted_sid"])));
        var last = ViewState.ReviewerSession(Store, "t1")!;
        Assert.Equal(("ses_b", "opencode-0000abcd"), ((string?)last["session"], (string?)last["hosted_sid"]));
    }

    // -- the permission at a limit

    [Fact]
    public void TaskThatWaitsForThePermissionSaysSoInItsRowAndInTheStatus()
    {
        var hold = J("""{"provider": "claude", "role": "worker", "at": "2026-03-01T10:00:00+00:00"}""");
        AddNew("a", new JsonObject { ["state"] = "in_progress", ["limit_hold"] = hold.DeepClone() });
        AddNew("b", new JsonObject { ["state"] = "merged", ["limit_hold"] = hold.DeepClone() });
        var state = State();
        state["limit_holds"] = new JsonArray("claude");

        var rows = ((JsonArray)state["tasks"]!).ToDictionary(t => (string)t!["id"]!, t => (JsonObject)t!);
        Assert.Equal(("ждёт разрешения: лимит Claude", "worker"), ((string?)rows["a"]["activity"], (string?)rows["a"]["limit_hold"]!["role"]));
        Assert.Null(rows["b"]["limit_hold"]); // a finished task waits for nothing
        var text = Status.Text(state, Clock);
        Assert.Contains("ждёт разрешения по лимиту: Claude", text.Split('\n')[0]);
        Assert.Contains("  a: ждёт разрешения: лимит Claude\n", text);
        Assert.DoesNotContain("  b: ", text);
    }

    [Fact]
    public void TaskRowMarksInteractiveTasks()
    {
        AddNew("regular", new JsonObject { ["state"] = "in_progress" });
        AddNew("sess", new JsonObject { ["kind"] = "session", ["state"] = "in_progress" });
        AddNew("inter", new JsonObject { ["interactive"] = true, ["state"] = "in_progress" });

        var rows = ((JsonArray)State()["tasks"]!).ToDictionary(t => (string)t!["id"]!, t => (JsonObject)t!);
        Assert.False(JsonRead.Truthy(rows["regular"]["interactive"]));
        Assert.True(JsonRead.Truthy(rows["sess"]["interactive"]));
        Assert.True(JsonRead.Truthy(rows["inter"]["interactive"]));
    }

    // -- the cache share in the status

    [Fact]
    public void StatusShowsTheCacheShareInRussian()
    {
        var text = CachePrinted();
        Assert.Contains("кэш", text.Split('\n')[1]);
        Assert.Contains("Координатор: 2k токенов, кэш 50.0%", text);
    }

    private string CachePrinted() => CachePrinted(this, Clock);

    // the state of two tasks, one of them with spend, and a coordinator with half of its input from the cache
    internal static string CachePrinted(ViewCase c, TimeProvider clock)
    {
        c.AddNew("a", new JsonObject { ["state"] = "plan_review", ["pr"] = 7 });
        c.Patch("a", new JsonObject { ["usage"] = J("""{"s": {"role": "worker", "input": 10, "output": 5, "cache_read": 80, "cache_write": 10}}""") });
        c.AddNew("b", new JsonObject { ["state"] = "plan_review", ["pr"] = 8 }); // no spend
        var state = c.State();
        state["coordinator"] = J("""{"tokens": 2000, "usage": {"m": {"input": 50, "cache_read": 50, "cache_write": 0}}}""");
        return Status.Text(state, clock);
    }

    // -- helpers

    private const string Day = "2026-03-01T";

    // the step and the skipped steps as one comparable text
    private static string P(int? stage, IEnumerable<int> skipped) => $"{stage} [{string.Join(", ", skipped)}]";

    private string Position()
    {
        var row = Row();
        return P((int?)N(row["stage"]), ((JsonArray)row["skipped"]!).Select(i => (int)N(i)));
    }

    private static string Board(JsonObject t, bool hasPr)
    {
        var (stage, skipped) = ViewState.BoardPosition(t, hasPr);
        return P(stage, skipped);
    }

    // a change of the state as the dispatcher makes it: a transition in the history, the steps passed, the state time
    private void SetState(JsonObject t, string state, string? at = null)
    {
        if ((string?)t["state"] == state)
        {
            return;
        }

        var history = t["history"] as JsonArray ?? [];
        t["history"] = history;
        history.Add(new JsonObject { ["at"] = at ?? Ago(0), ["from"] = t["state"]?.DeepClone(), ["to"] = state, ["note"] = string.Empty });
        var seen = TaskStates.VisitedStations(t);
        foreach (var s in new[] { (string?)t["state"], state })
        {
            if (s is not null && s != "done" && TaskStates.Station.TryGetValue(s, out var i))
            {
                seen.Add(i);
            }
        }

        t["stations"] = new JsonArray([.. seen.Select(i => (JsonNode?)i)]);
        while (history.Count > TaskStates.HistoryKeep)
        {
            history.RemoveAt(0);
        }

        t["state"] = state;
        t["state_at"] = at ?? Ago(0);
    }

    private void Move(string tid, string state)
    {
        var t = Store.Task(tid)!;
        SetState(t, state);
        Store.SaveTask(t);
    }

    // a PR in the review queue, the worker ended its turn
    private void Ready(string tid, int pr) => AddNew(tid, new JsonObject
    {
        ["state"] = "ready",
        ["pr"] = pr,
        ["plan_approved"] = true,
        ["ready_at"] = Ago(0),
        ["sessions"] = J($$"""{"planner": [], "worker": [{"id": "w-{{tid}}", "name": "worker: {{tid}}", "session_id": "uuid-w-{{tid}}", "started_at": "{{Ago(30)}}"}]}"""),
    });

    // a plan that waits for the user, with the planner session p1
    private void PlanReview(JsonObject fields)
    {
        fields["state"] = "plan_review";
        fields["pr"] = 3;
        fields["complexity"] = "complex";
        fields["sessions"] = J("""{"planner": [{"id": "p1", "name": "planner: a", "session_id": "uuid-p1"}]}""");
        AddNew("a", fields);
    }

    private static JsonObject RunOf(params (string Key, JsonNode? Value)[] more)
    {
        var run = J("""{"session": "ses_1", "round": 1, "model": "opencode-go/deepseek", "input": 1000, "output": 200, "cache_read": 5000, "cache_write": 0, "cost": 0.02}""");
        foreach (var (key, value) in more)
        {
            run[key] = value;
        }

        return run;
    }

    private void WriteRuns(string tid, params JsonObject[] runs) =>
        AiflowJson.Write(Path.Combine(Store.Runs, tid, "reviewer.json"), new JsonObject { ["runs"] = new JsonArray([.. runs]) });

    // the usage of the reviewer in the task, as the dispatcher records it
    private void CollectReviewer(string tid)
    {
        var t = Store.Task(tid)!;
        var usage = t["usage"] as JsonObject ?? [];
        usage["reviewer"] = Usage.ReviewerUsage(Store, tid);
        t["usage"] = usage;
        Store.SaveTask(t);
    }

    private void Pause(string reason)
    {
        var q = Store.Queue();
        q["pauses"] = new JsonObject { [reason] = new JsonObject { ["at"] = Ago(0), ["until"] = null, ["note"] = string.Empty } };
        Store.SaveQueue(q);
    }

    private static JsonArray StepHistory(params (string At, string? From, string? To)[] steps)
    {
        var output = new JsonArray(new JsonObject { ["at"] = Day + "10:00:00+00:00", ["event"] = "created", ["by"] = "intake" });
        foreach (var (at, from, to) in steps)
        {
            output.Add(new JsonObject { ["at"] = Day + at + "+00:00", ["from"] = from, ["to"] = to });
        }

        return output;
    }

    private JsonObject MergedTask(JsonObject? more = null)
    {
        var fields = new JsonObject
        {
            ["state"] = "merged",
            ["pr"] = 1,
            ["history"] = StepHistory(
                ("10:05:00", "new", "planning"), ("10:20:00", "planning", "plan_review"),
                ("11:00:00", "plan_review", "approved"), ("11:00:30", "approved", "in_progress"),
                ("11:30:30", "in_progress", "needs_human"), ("11:50:30", "needs_human", "in_progress"),
                ("12:00:30", "in_progress", "ready"), ("12:10:30", "ready", "in_review"),
                ("12:40:30", "in_review", "merged")),
        };
        foreach (var (k, v) in (more ?? []).ToList())
        {
            more!.Remove(k);
            fields[k] = v;
        }

        AddNew("a", fields);
        return Store.Task("a")!;
    }
}

/// <summary>
/// The English state of the panel and of <c>aiflow status</c>; Russian stays when ru. The statistics are in
/// <see cref="EnglishStatsTests"/>.
/// </summary>
[Collection(ProcessStateCollection.Name)]
public sealed class EnglishViewStateTests() : ViewCase("en")
{
    [Fact]
    public void StageLabelsAndActivityAreEnglish()
    {
        AddNew("a");
        AddNew("b", new JsonObject { ["depends_on"] = new JsonArray("a") });
        Assert.Equal("queued", (string?)Row("a")["label"]);
        Assert.Equal("waits for task: a", (string?)Row("b")["activity"]);
        Patch("a", new JsonObject { ["state"] = "planning", ["route"] = "self", ["route_note"] = "moving the button" });
        var row = Row("a");
        Assert.Equal("the planner does it", (string?)row["label"]);
        Assert.Equal("the planner does it, the PR appears when it is ready. Doing: moving the button", (string?)row["activity"]);
        Assert.Equal("en", (string?)State()["lang"]);
    }

    [Fact]
    public void NeedsAreEnglish()
    {
        AddNew("a", new JsonObject { ["state"] = "plan_review", ["pr"] = 7 });
        var row = Row("a");
        Assert.Equal("discuss and approve the plan", (string?)row["needs"]);
        Assert.Equal("waiting for you: discuss and approve the plan", (string?)row["activity"]);
        Patch("a", new JsonObject { ["plan_questions"] = new JsonArray("Which colour?") });
        Assert.Equal("answer the planner's questions (1): the plan cannot be approved while they are open", (string?)Row("a")["needs"]);
        AddNew("q", new JsonObject { ["kind"] = "ask", ["state"] = "discussing", ["sessions"] = J("""{"planner": [{"id": "p1", "session_id": "s1"}]}""") });
        Assert.Equal("question", (string?)Row("q")["label"]);
        // just after the start the session has no state yet, and while it works the question waits for nobody
        Assert.Null(Row("q")["needs"]);
        JsonObject Live(string id, string state) => new() { [id] = new JsonObject { ["state"] = state } };
        Assert.Null(Row("q", Live("p1", "working"))["needs"]);
        Assert.Equal("the question is waiting for you — open the session", (string?)Row("q", Live("p1", "done"))["needs"]);
        Assert.Equal("the question is waiting for you — open the session", (string?)Row("q", Live("p1", "blocked"))["needs"]);
        AddNew("d", new JsonObject { ["kind"] = "discuss", ["state"] = "discussing", ["sessions"] = J("""{"planner": [{"id": "p2", "session_id": "s2"}]}""") });
        Assert.Null(Row("d")["needs"]);
        Assert.Equal("the discussion is waiting for you — open the session", (string?)Row("d", Live("p2", "done"))["needs"]);
        AddNew("h", new JsonObject { ["state"] = "needs_human" });
        row = Row("h");
        Assert.Equal(("needs you", "needs you"), ((string?)row["label"], (string?)row["needs"]));
    }

    [Fact]
    public void PlanCheckAndReviewActivity()
    {
        AddNew("a", new JsonObject { ["state"] = "plan_check", ["plan_check"] = J("""{"phase": "answering", "findings": 3}""") });
        Assert.Equal("the planner is answering the reviewer's comments (3)", (string?)Row("a")["activity"]);
        AddNew("b", new JsonObject { ["state"] = "ready", ["pr"] = 8, ["ci"] = J("""{"total": 3, "passed": 2, "failed": 1}""") });
        Assert.Equal("queued for review; CI: 2 of 3 passed, 1 failed", (string?)Row("b")["activity"]);
        AddNew("c", new JsonObject { ["state"] = "in_review", ["pr"] = 9, ["approved_sha"] = "x" });
        Assert.Equal("approved, waiting for merge", (string?)Row("c")["activity"]);
    }

    [Fact]
    public void PauseAndBaseFixTexts()
    {
        var q = Store.Queue();
        q["pauses"] = new JsonObject
        {
            ["base_missing"] = new JsonObject { ["at"] = Ago(1) },
            ["integration_red"] = new JsonObject { ["at"] = Ago(1), ["note"] = "https://ci/1" },
        };
        Store.SaveQueue(q);
        var state = State();
        var lifts = (string?)state["paused"]!["kept"]![0]!["lifts"];
        Assert.Equal(TaskStates.PauseLifts["base_missing"], lifts);
        Assert.StartsWith("the pause lifts on its own", lifts);
        Assert.Equal(
            "review and merge resume on their own when the base branch build turns green: fix the branch or rerun the failed build",
            (string?)state["review_hold"]!["lifts"]);
        Assert.Equal("no base branch", TaskStates.KeptPauseText(["base_missing"]).Split(" — ")[0]);
        var note = ViewState.BaseFixNote(J("""{"base_fix": {"reruns": 1, "failed": "test A.b"}}"""), J("""{"base_fix": "auto"}"""), new Dictionary<string, JsonObject>(), Clock);
        Assert.StartsWith("test A.b failed, Takt reran the failed build jobs", note);
    }

    private const string NetworkQueue = """
        {"review_hold": {"reasons": ["integration_red"], "at": "2026-12-18T10:00:00+00:00", "note": "https://ci/1"},
         "base_fix": {"infra": "the jobs a failed because of the GitHub network", "infra_kind": "network", "infra_reruns": 3,
                      "rerun_at": "2026-12-18T10:00:00+00:00", "asked": "2026-12-18T09:00:00+00:00"}}
        """;

    [Fact]
    public void NetworkLoopNoteHasTheCauseTheCountAndTheNextTime()
    {
        var note = ViewState.BaseFixNote(J(NetworkQueue), J("""{"base_fix": "ask"}"""), new Dictionary<string, JsonObject>(), Clock);
        Assert.Contains("GitHub network failure", note, StringComparison.Ordinal);
        Assert.Contains("every 30 min", note, StringComparison.Ordinal);
        Assert.Contains("3 reruns", note, StringComparison.Ordinal);
        Assert.Contains("at " + Formats.When("2026-12-18T10:30:00+00:00", Clock), note, StringComparison.Ordinal); // 30 minutes after the last
        Assert.DoesNotContain("runner", note, StringComparison.Ordinal);
        var every10 = ViewState.BaseFixNote(J(NetworkQueue), J("""{"base_fix": "ask", "base_infra_rerun_minutes": 10}"""),
            new Dictionary<string, JsonObject>(), Clock);
        Assert.Contains("at " + Formats.When("2026-12-18T10:10:00+00:00", Clock), every10, StringComparison.Ordinal);
    }

    [Fact]
    public void NetworkLoopNoteGivesWayToTheFixTheUserAskedFor()
    {
        var wanted = J(NetworkQueue);
        wanted["base_fix"]!["wanted"] = true;
        var note = ViewState.BaseFixNote(wanted, J("""{"base_fix": "ask"}"""), new Dictionary<string, JsonObject>(), Clock);
        Assert.Contains("added on the next queue pass", note, StringComparison.Ordinal);
        Assert.DoesNotContain("runner", note, StringComparison.Ordinal);
        var queued = J(NetworkQueue);
        queued["base_fix"]!["task"] = "fix-base-abc1234";
        note = ViewState.BaseFixNote(queued, J("""{"base_fix": "ask"}"""), new Dictionary<string, JsonObject>(), Clock);
        Assert.Contains("fix-base-abc1234", note, StringComparison.Ordinal);
    }

    [Fact]
    public void ReviewHoldDoesNotAskWhileTheNetworkLoopRuns()
    {
        var hold = ViewState.ReviewHoldState(J(NetworkQueue), J("""{"base_fix": "ask"}"""), new Dictionary<string, JsonObject>(), Clock)!;
        Assert.False(JsonRead.Truthy(hold["ask"])); // the old record has "asked" set, but nothing is left to decide
        Assert.Equal("https://ci/1", JsonRead.Str(hold["url"]));
        var code = J(NetworkQueue);
        code["base_fix"]!["infra_kind"] = string.Empty;
        code["base_fix"]!["infra"] = string.Empty;
        hold = ViewState.ReviewHoldState(code, J("""{"base_fix": "ask"}"""), new Dictionary<string, JsonObject>(), Clock)!;
        Assert.True(JsonRead.Truthy(hold["ask"]));
    }

    [Fact]
    public void TablesFollowTheLanguage()
    {
        Assert.Equal("merged", TaskStates.StageLabel["merged"]);
        Assert.Equal("needs you", TaskStates.StageLabel["needs_human"]);
        Assert.Equal("CI could not be fixed", HumanCodes.Codes["ci"]);
        Assert.StartsWith("This is a tool failure", HumanCodes.WhatToDo["tool"]);
        Assert.Equal("base branch is red", TaskStates.PauseNames["integration_red"]);
        UseLanguage("ru");
        Assert.Equal("смержено", TaskStates.StageLabel["merged"]);
        Assert.Equal("CI не удалось починить", HumanCodes.Codes["ci"]);
        Assert.Equal("базовая ветка красная", TaskStates.PauseNames["integration_red"]);
        Assert.Equal("прошло 1 из 2", Ci.CiText(J("""{"total": 2, "passed": 1}""")));
    }

    [Fact]
    public void StatusPrintsEnglish()
    {
        AddNew("a", new JsonObject { ["state"] = "plan_review", ["pr"] = 7 });
        var text = Status.Text(State(), Clock);
        Assert.Contains("base master", text);
        Assert.Contains("task", text.Split('\n')[1]);
        Assert.Contains("Waiting for you:", text);
        Assert.DoesNotMatch("[а-яё]", text);
    }

    [Fact]
    public void StatusShowsTheCacheShare()
    {
        var text = ViewStateTests.CachePrinted(this, Clock);
        var lines = text.Split('\n');
        Assert.Contains("cache hit", lines[1]);
        Assert.Contains("80.0%", lines.First(l => l.StartsWith("a ", StringComparison.Ordinal)));
        Assert.DoesNotContain("%", lines.First(l => l.StartsWith("b ", StringComparison.Ordinal)));
        Assert.Contains("Coordinator: 2k tokens, cache hit 50.0%", text);
        Assert.DoesNotMatch("[а-яё]", text);
    }

    [Fact]
    public void RussianStaysWhenRu()
    {
        UseLanguage("ru");
        AddNew("a", new JsonObject { ["state"] = "plan_review", ["pr"] = 7 });
        var row = Row("a");
        Assert.Equal(("обсуждение плана", "обсудить и одобрить план"), ((string?)row["label"], (string?)row["needs"]));
        Assert.Equal("ждёт вас: обсудить и одобрить план", (string?)row["activity"]);
    }
}
