using System.Text.Json.Nodes;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>The planner, its reports and the first worker.</summary>
public sealed class PlanningTests : ProjectCase
{
    [Fact]
    public void NewTaskGetsAPlannerWithinConcurrency()
    {
        foreach (var tid in new[] { "a", "b", "c" })
        {
            Add(tid);
        }

        Tick();
        Assert.Equal(["planning", "planning", "new"], new[] { "a", "b", "c" }.Select(State));
        Assert.Equal(["aiflow:planner", "aiflow:planner"], Claude.Launched.Select(x => JsonRead.Str(x["agent"])));
    }

    [Fact]
    public void PlanReadyWaitsForApproval()
    {
        ToPlanReview("a", 7);
        Assert.Equal("plan_review", State("a"));
        Assert.Equal(7, JsonRead.Int(Task("a")["pr"]));
        Assert.Equal("complex", JsonRead.Str(Task("a")["complexity"]));
    }

    [Fact]
    public void DelegateStartsAWorkerWithoutAPlan()
    {
        Add("a");
        Tick();
        Report("a", "planner", "delegate", summary: "мелочь", details: "поправь README.md:3");
        Tick();
        Assert.Equal("in_progress", State("a"));
        Assert.Contains("поправь README.md:3", JsonRead.Str(LastLaunched["prompt"]));
    }

    [Fact]
    public void DelegatedTrivialTaskGoesToTheCheapestWorker()
    {
        Add("a");
        Tick();
        Report("a", "planner", "delegate", summary: "опечатка", details: "README.md:3", complexity: "trivial");
        Tick();
        Assert.Equal("trivial", JsonRead.Str(Task("a")["complexity"]));
        var last = LastLaunched;
        Assert.Equal(("aiflow:worker", "haiku", "high"),
            (JsonRead.Str(last["agent"]), JsonRead.Str(last["model"]), JsonRead.Str(last["effort"])));
    }

    [Fact]
    public void DelegatedTaskWithoutALevelGoesToSonnet()
    {
        Add("a");
        Tick();
        Report("a", "planner", "delegate", summary: "мелочь", details: "указания");
        Tick();
        Assert.Equal(("sonnet", "medium"), (JsonRead.Str(LastLaunched["model"]), JsonRead.Str(LastLaunched["effort"])));
    }

    [Fact]
    public void TrivialIsNotALevelForATaskWithAPlan()
    {
        Add("a");
        Tick();
        Gh.AddPr(7, "a");
        Report("a", "planner", "plan_ready", 7, complexity: "trivial");
        Tick();
        Assert.Equal("simple", JsonRead.Str(Task("a")["complexity"]));
        Assert.False(TaskStates.IsDirect(Task("a")));
    }

    [Fact]
    public void PlannerNotesSurviveAReportWithoutNotes()
    {
        Add("a");
        Tick();
        Gh.AddPr(7, "a");
        Report("a", "planner", "plan_ready", 7, complexity: "simple", details: "Base commit: abc\n## Code map");
        Tick();
        var notes = Store.NotesPath("a");
        Assert.Contains("## Code map", File.ReadAllText(notes));
        Report("a", "planner", "plan_ready", 7); // the plan is reworked without new notes
        Tick();
        Assert.Contains("## Code map", File.ReadAllText(notes));
    }

    [Fact]
    public void PlannerDoingTheTaskItselfStaysInPlanning()
    {
        Add("a");
        Tick();
        var row = Row();
        Assert.Equal(("планирование", (long)TaskStates.Stages.ToList().IndexOf("planning")),
            (JsonRead.Str(row["label"]), JsonRead.Int(row["stage"]) ?? -1));
        Report("a", "planner", "self_execute", summary: "переношу кнопку влево");
        var events = Tick();
        Assert.Equal("planning", State("a")); // the result comes with the ready_for_review report
        Assert.Contains("self_start", Kinds(events));
        row = Row();
        Assert.Equal("планировщик делает сам", JsonRead.Str(row["label"]));
        Assert.Equal(TaskStates.Stages.ToList().IndexOf("in_progress"), JsonRead.Int(row["stage"]));
        Assert.Equal("планировщик делает сам, PR появится по готовности. Что делает: переношу кнопку влево",
            JsonRead.Str(row["activity"]));
        Gh.AddPr(7, "a", body: "Что сделано");
        Report("a", "planner", "ready_for_review", 7);
        Claude.FinishTurn(Sid("a", "planner"));
        Tick();
        Assert.Equal("in_review", State("a"));
        Assert.NotEqual("планировщик делает сам", JsonRead.Str(Row()["label"]));
    }

    [Fact]
    public void PlannerThatAnnouncedAndWentSilentIsStillReminded()
    {
        Add("a");
        Tick();
        Report("a", "planner", "self_execute", summary: "делаю");
        Tick();
        Claude.FinishTurn(Sid("a", "planner"), minutesAgo: 5);
        Age("a", 5);
        Tick();
        Assert.Single(Claude.Resumed);
        Assert.Equal("planning", State("a"));
    }

    [Fact]
    public void PlanReadyThenLabelThenWorker()
    {
        ToPlanReview("a", 7);
        Assert.Equal("plan_review", State("a"));
        Gh.AddLabel(7, "plan-approved");
        Tick();
        Assert.Equal("in_progress", State("a")); // approved → waits for a worker → the slot is free
        Assert.Equal("aiflow:worker", JsonRead.Str(LastLaunched["agent"]));
        var history = ((JsonArray)Task("a")["history"]!).Select(h => JsonRead.AsString(h?["to"]));
        Assert.Contains("approved", history);
    }

    [Fact]
    public void ApprovedWaitsForASlot()
    {
        ToPlanReview("a", 7);
        Add("b");
        Add("c");
        Tick(); // b and c took both slots with planning
        Gh.AddLabel(7, "plan-approved");
        Tick();
        Assert.Equal("approved", State("a"));
        Report("b", "planner", "done", summary: "готово");
        Tick();
        Assert.Equal("in_progress", State("a"));
    }

    [Fact]
    public void ComplexPlanGoesToOpusAndSimplePlanToSonnet()
    {
        foreach (var (tid, pr, cx, model) in new[] { ("a", 7, "complex", "opus"), ("b", 8, "simple", "sonnet") })
        {
            Add(tid);
            Tick();
            Gh.AddPr(pr, tid);
            Report(tid, "planner", "plan_ready", pr, complexity: cx);
            Claude.FinishTurn(Sid(tid, "planner"));
            Tick();
            Gh.AddLabel(pr, "plan-approved");
            Tick();
            var last = LastLaunched;
            Assert.Equal(("aiflow:worker", model, "medium"),
                (JsonRead.Str(last["agent"]), JsonRead.Str(last["model"]), JsonRead.Str(last["effort"])));
        }
    }

    [Fact]
    public void PlannerNotesReachTheWorker()
    {
        Add("a");
        Tick();
        Gh.AddPr(7, "a");
        Report("a", "planner", "plan_ready", 7, complexity: "simple", details: "Base commit: abc\n## Code map");
        Tick();
        Report("a", "planner", "plan_ready", 7); // the plan is reworked without new notes
        Tick();
        Assert.Contains("## Code map", File.ReadAllText(Store.NotesPath("a")));
        Claude.FinishTurn(Sid("a", "planner"));
        Gh.AddLabel(7, "plan-approved");
        Tick();
        Assert.Contains(Store.NotesPath("a"), JsonRead.Str(LastLaunched["prompt"]));
    }

    [Fact]
    public void WorkerPromptHasNoNotesLineWithoutNotes()
    {
        ToPlanReview("a", 7);
        Gh.AddLabel(7, "plan-approved");
        Tick();
        Assert.DoesNotContain("notes", JsonRead.Str(LastLaunched["prompt"]));
    }

    [Fact]
    public void OldHiddenStateBecomesApproved()
    {
        // a record of an older version: plan_review with the flag plan_approved
        ToPlanReview("a", 7);
        Patch("a", new JsonObject { ["plan_approved"] = true });
        Claude.FailLaunch = true;
        Tick();
        Assert.Equal("approved", State("a"));
    }

    [Fact]
    public void ClosedPrWhileWaitingForWorkerCancels()
    {
        ToPlanReview("a", 7);
        Claude.FailLaunch = true;
        Gh.AddLabel(7, "plan-approved");
        Tick();
        Gh.Prs[7]["state"] = "CLOSED";
        Tick();
        Assert.Equal("cancelled", State("a"));
    }
}

/// <summary>The slots are shared between the goals and the tasks without a goal.</summary>
public sealed class SlotLevelsTests : ProjectCase
{
    private void AddOf(string? goal, params string[] ids)
    {
        foreach (var id in ids)
        {
            // the ids go in the order of creation: the tasks of a goal are older than what the user gave later
            Add(id, new JsonObject { ["goal"] = goal, ["created_at"] = Ago(100 - Store.Tasks().Count) });
        }
    }

    private string[] Working() => [.. Store.Tasks().Where(t => JsonRead.Str(t["state"]) == "planning").Select(t => JsonRead.Str(t["id"]))];

    private void Finish(string tid)
    {
        Report(tid, "planner", "done", summary: "готово");
        Tick();
    }

    [Fact]
    public void AFreeSlotOfAGoalGoesToATaskWithoutAGoal()
    {
        AddOf("g", "g1", "g2", "g3", "g4");
        Tick();
        AddOf(null, "own1", "own2");
        Assert.Equal(["g1", "g2"], Working());
        Finish("g1");
        Assert.Equal(["g2", "own1"], Working());
        Finish("g2");
        Assert.Equal(["g3", "own1"], Working());
        Finish("own1");
        Assert.Equal(["g3", "own2"], Working());
        Finish("own2");
        Assert.Equal(["g3", "g4"], Working()); // nobody else waits: the goal takes the whole limit
    }

    [Fact]
    public void EachGoalIsALevelOfItsOwn()
    {
        SetConfig(new JsonObject { ["concurrency"] = 3 });
        AddOf("g", "g1", "g2", "g3");
        AddOf("h", "h1", "h2");
        AddOf(null, "own1", "own2");
        Tick();
        Assert.Equal(["g1", "h1", "own1"], Working());
    }

    [Fact]
    public void WithOneSlotTheLevelsTakeTurns()
    {
        SetConfig(new JsonObject { ["concurrency"] = 1 });
        AddOf("g", "g1", "g2");
        AddOf(null, "own1", "own2");
        var order = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            Tick();
            var tid = Assert.Single(Working());
            order.Add(tid);
            var t = Task(tid);
            t["sessions"]!["planner"]![0]!["started_at"] = Ago(50 - i);
            t["state"] = "done";
            Store.SaveTask(t);
        }

        Assert.Equal(["g1", "own1", "g2", "own2"], order);
    }

    [Fact]
    public void ATaskThatCannotStartDoesNotKeepTheSlotFromTheOtherLevels()
    {
        AddOf("g", "g1", "g2");
        AddOf(null, "own1");
        Patch("own1", new JsonObject { ["depends_on"] = new JsonArray("g2") });
        Tick();
        Assert.Equal(["g1", "g2"], Working());
    }
}

/// <summary>The launch passes the context window.</summary>
public sealed class ContextWindowTests : ProjectCase
{
    [Fact]
    public void LaunchPassesTheWindow()
    {
        Add("a");
        Tick();
        Assert.Equal(400000, JsonRead.Int(Claude.Launched[0]["window"])); // the planner starts first
    }

    [Fact]
    public void LaunchRecordsTheNonzeroWindowInTheSessionEntry()
    {
        Add("a");
        Tick();
        var entry = (JsonObject)((JsonArray)((JsonObject)Task("a")["sessions"]!)["planner"]!)[0]!;
        Assert.Equal(400000, JsonRead.Int(entry["window"]));
    }

    [Fact]
    public void TheTasksWindowWinsOverTheProjects()
    {
        Add("a", new JsonObject { ["planner_context"] = "200000" });
        Tick();
        Assert.Equal(200000, JsonRead.Int(Claude.Launched[0]["window"]));
    }

    [Fact]
    public void ZeroWindowRecordsNothing()
    {
        SetConfig(new JsonObject { ["planner_context"] = 0 });
        Add("a");
        Tick();
        var entry = (JsonObject)((JsonArray)((JsonObject)Task("a")["sessions"]!)["planner"]!)[0]!;
        Assert.False(entry.ContainsKey("window"));
    }
}

/// <summary>The events of a pass in English.</summary>
public sealed class EnglishEventsTests : ProjectCase
{
    [Fact]
    public void PlanReady()
    {
        Environment.SetEnvironmentVariable("AIFLOW_LANG", "en");
        Lang.Forget();
        Add("a");
        Tick();
        Gh.AddPr(7, "a");
        Report("a", "planner", "plan_ready", 7);
        var events = Tick();
        var plan = Assert.Single(events, e => JsonRead.Str(e["kind"]) == "plan_ready");
        Assert.Equal("a: plan ready — PR #7", JsonRead.Str(plan["text"]));
        Assert.Equal(("plan_review", "complex"), (State("a"), JsonRead.Str(Task("a")["complexity"])));
    }

    [Fact]
    public void ManualPauseAndResume()
    {
        Environment.SetEnvironmentVariable("AIFLOW_LANG", "en");
        Lang.Forget();
        Store.Command(new JsonObject { ["cmd"] = "pause" });
        Assert.Equal(["queue paused manually"],
            Tick().Where(e => JsonRead.Str(e["kind"]) == "paused").Select(e => JsonRead.Str(e["text"])));
        Store.Command(new JsonObject { ["cmd"] = "resume" });
        Assert.Equal(["queue resumed"],
            Tick().Where(e => JsonRead.Str(e["kind"]) == "unpaused").Select(e => JsonRead.Str(e["text"])));
    }

    [Fact]
    public void NeedsHumanWithAReason()
    {
        Environment.SetEnvironmentVariable("AIFLOW_LANG", "en");
        Lang.Forget();
        ToReady("a", 1, files: ["a.py"]);
        Tick();
        Approve("a", 1);
        Claude.FinishTurn(WorkerSid("a"));
        Tick();
        Patch("a", new JsonObject { ["approved_at"] = Ago(61) });
        var text = Assert.Single(Texts(Tick(), "needs_human"));
        Assert.StartsWith("a: needs you — PR #1 is approved but not merged within 60 min.", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Что сделать", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Merged()
    {
        Environment.SetEnvironmentVariable("AIFLOW_LANG", "en");
        Lang.Forget();
        ToReady("a", 1, files: ["a.py"]);
        Tick();
        Gh.Prs[1]["state"] = "MERGED";
        Assert.Equal(["a: merged into master — PR #1"], Texts(Tick(), "merged"));
    }
}

/// <summary>Without AIFLOW_LANG=en the events stay Russian.</summary>
public sealed class RussianStaysRussianTests : ProjectCase
{
    [Fact]
    public void Merged()
    {
        ToReady("a", 1, files: ["a.py"]);
        Tick();
        Gh.Prs[1]["state"] = "MERGED";
        Assert.Equal(["a: смержено в master — PR #1"], Texts(Tick(), "merged"));
    }
}

/// <summary>The rule of the code search in the launch prompt.</summary>
public sealed class SearchRuleTests : ProjectCase
{
    [Fact]
    public void LaunchedSessionGetsNoRuleInProjectMode()
    {
        Config(new JsonObject { ["explorer"] = "project" });
        Add("a");
        Tick();
        Assert.DoesNotContain("aiflow:explorer", JsonRead.Str(LastLaunched["prompt"]));
    }
}

/// <summary>A report is checked against its PR before it moves the task.</summary>
public sealed class ReportChecksTests : ProjectCase
{
    private void Start()
    {
        Add("a");
        Tick();
    }

    [Fact]
    public void PrOfAnotherBranchIsSentBackThenToHuman()
    {
        Start();
        Gh.AddPr(7, "a", branch: "ai/other");
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            Report("a", "planner", "plan_ready", 7);
            Claude.FinishTurn(Sid("a", "planner"));
            var events = Tick();
            Assert.Equal("planning", State("a"));
            Assert.Contains("report_rejected", Kinds(events));
            Assert.Contains("ai/other", LastResumed);
        }

        Report("a", "planner", "plan_ready", 7);
        Tick();
        Assert.Equal("needs_human", State("a"));
        Assert.Null(Task("a")["pr"]);
    }

    [Fact]
    public void PlanWithoutMarkerIsRejected()
    {
        Start();
        Gh.AddPr(7, "a", body: "просто текст");
        Report("a", "planner", "plan_ready", 7);
        Claude.FinishTurn(Sid("a", "planner"));
        Tick();
        Assert.Equal("planning", State("a"));
        Assert.Contains("ai-plan", LastResumed);
    }

    [Fact]
    public void CorrectReportAfterRejectionIsAccepted()
    {
        Start();
        Gh.AddPr(7, "a", body: "нет плана");
        Report("a", "planner", "plan_ready", 7);
        Claude.FinishTurn(Sid("a", "planner"));
        Tick();
        Gh.Prs[7]["body"] = FakeGh.Plan;
        Report("a", "planner", "plan_ready", 7);
        Tick();
        Assert.Equal("plan_review", State("a"));
    }

    [Fact]
    public void ReportSurvivesGithubOutage()
    {
        Start();
        Gh.AddPr(7, "a");
        Report("a", "planner", "plan_ready", 7);
        Gh.Down = true;
        var events = Tick();
        Assert.Equal("planning", State("a"));
        Assert.Contains("error", Kinds(events));
        Gh.Down = false;
        Tick();
        Assert.Equal("plan_review", State("a"));
    }

    [Fact]
    public void WorkerReportForDraftPrIsRejected()
    {
        ToDelegated("a");
        Gh.AddPr(7, "a", body: "Что сделано", draft: true);
        Report("a", "worker", "ready_for_review", 7);
        Claude.FinishTurn(Sid("a", "worker"));
        Tick();
        Assert.Equal("in_progress", State("a"));
        Assert.Contains("gh pr ready", LastResumed);
        Gh.Prs[7]["isDraft"] = false;
        Report("a", "worker", "ready_for_review", 7);
        Tick();
        Assert.Contains(State("a"), new[] { "ready", "in_review" });
    }

    [Fact]
    public void ReportAfterThePrWasClosedCancelsTheTask()
    {
        ToDelegated("a");
        Gh.AddPr(7, "a", draft: true);
        Report("a", "worker", "started", 7);
        Tick();
        Gh.Prs[7]["state"] = "CLOSED";
        Report("a", "worker", "done");
        Tick();
        Assert.Equal("cancelled", State("a"));
    }

    // a worker with the open PR #7; the worker comes from delegation
    private void Implementing()
    {
        ToDelegated("a");
        Gh.AddPr(7, "a");
        Report("a", "worker", "started", 7);
        Tick();
        Assert.Equal(7, JsonRead.Int(Task("a")["pr"]));
    }

    [Fact]
    public void DoneWithAnOpenPrMeansReadyForReview()
    {
        Implementing();
        Report("a", "worker", "done");
        Tick();
        Assert.Equal("ready", State("a"));
    }

    [Fact]
    public void ReadyImplementationIsToldInTheFeed()
    {
        Implementing();
        Report("a", "worker", "ready_for_review", 7);
        var events = Tick();
        Assert.Equal(["a: реализация готова — PR #7 в очереди на ревью"],
            events.Where(e => JsonRead.Str(e["kind"]) == "ready").Select(e => JsonRead.Str(e["text"])));
        Assert.DoesNotContain("ready", Settings.NotifyKinds); // in the feed, no system notification
    }

    [Fact]
    public void DoneAfterThePrWasMergedFinishesTheTask()
    {
        // the PR was merged while the task was with the worker again: done of a task with a PR must finish it
        Implementing();
        Gh.Prs[7]["state"] = "MERGED";
        Report("a", "worker", "done");
        Tick();
        Assert.Equal("merged", State("a"));
    }

    [Fact]
    public void ApprovedReviewThatMergedThePrFinishesTheTask()
    {
        Implementing();
        Gh.Prs[7]["state"] = "MERGED";
        Approve("a", 7);
        Tick();
        Assert.Equal("merged", State("a"));
    }

    [Fact]
    public void ReadyAfterThePrWasMergedFinishesTheTask()
    {
        Implementing();
        Gh.Prs[7]["state"] = "MERGED";
        Report("a", "worker", "ready_for_review", 7);
        Tick();
        Assert.Equal("merged", State("a"));
    }

    private string? PrState() => JsonRead.AsString(Task("a")["pr_state"]);

    [Fact]
    public void PrStateFollowsThePullRequest()
    {
        Implementing();
        Tick(); // the PR came with the report of the last pass: the states are read at the start of a pass
        Assert.Equal("open", PrState());
        Gh.Prs[7]["isDraft"] = true;
        Tick();
        Assert.Equal("draft", PrState());
        Gh.Prs[7]["isDraft"] = false;
        Gh.Prs[7]["state"] = "CLOSED";
        Tick();
        Assert.Equal("closed", PrState());
    }

    [Fact]
    public void MergeSetsPrStateMerged()
    {
        Implementing();
        Gh.Prs[7]["state"] = "MERGED";
        Report("a", "worker", "done");
        Tick();
        Assert.Equal("merged", PrState());
    }

    private JsonObject FinishedWithPr(string tid, int n, string state = "merged", string prState = "MERGED")
    {
        Add(tid);
        Patch(tid, new JsonObject { ["pr"] = n, ["state"] = state });
        var pr = Gh.AddPr(n, tid, state: prState);
        pr["additions"] = 30;
        pr["deletions"] = 8;
        pr["mergedAt"] = "2026-12-10T09:00:00Z";
        return pr;
    }

    private JsonObject? Lines(string tid) => Task(tid)["pr_lines"] as JsonObject;

    // without the split by kind: it is there only for a recent merge
    private JsonObject Totals(string tid)
    {
        var lines = (JsonObject)Lines(tid)!.DeepClone();
        lines.Remove("kinds");
        return lines;
    }

    private static JsonObject Counted(int n) => new()
    {
        ["pr"] = n,
        ["additions"] = 30,
        ["deletions"] = 8,
        ["merged_at"] = "2026-12-10T09:00:00Z",
    };

    [Fact]
    public void MergeRecordsTheLinesOfThePr()
    {
        Implementing();
        var pr = Gh.Prs[7];
        pr["state"] = "MERGED";
        pr["additions"] = 12;
        pr["deletions"] = 3;
        pr["mergedAt"] = "2026-12-11T10:00:00Z";
        Tick();
        Assert.True(JsonNode.DeepEquals(new JsonObject
        {
            ["pr"] = 7,
            ["additions"] = 12,
            ["deletions"] = 3,
            ["merged_at"] = "2026-12-11T10:00:00Z",
        }, Totals("a")));
        Assert.Empty(Gh.Batches); // the numbers come from the usual pass, without a backfill
    }

    private long? AddedOf(string tid, string kind) => JsonRead.Int(((Lines(tid)?["kinds"] as JsonObject)?[kind] as JsonObject)?["added"]);

    [Fact]
    public void MergeRecordsTheLinesByKindAndALaterPassKeepsThem()
    {
        Implementing();
        var pr = Gh.Prs[7];
        (pr["additions"], pr["deletions"], pr["mergedAt"]) = (12, 3, Ago(1));
        pr["state"] = "MERGED";
        Gh.Lines[7] = [new("src/a.cs", 5, 3), new("tests/a.cs", 4, 0)];
        Report("a", "worker", "done");
        Tick();
        Assert.Equal("merged", State("a"));
        Tick();
        Assert.Equal((5, 4, 0, 3), (AddedOf("a", "code"), AddedOf("a", "tests"), AddedOf("a", "docs"), AddedOf("a", "other")));
        Assert.Equal([7], Gh.LinesAsked);
    }

    // a task merged before the split was recorded
    private void MergedLongAgo(string tid, int n, double minutes)
    {
        FinishedWithPr(tid, n);
        Patch(tid, new JsonObject
        {
            ["pr_lines"] = new JsonObject { ["pr"] = n, ["additions"] = 30, ["deletions"] = 8, ["merged_at"] = Ago(minutes) },
        });
    }

    [Fact]
    public void TheSplitIsBackfilledForTheDaysOfTheStatisticsTenPrsAPass()
    {
        for (var i = 0; i < 12; i++)
        {
            MergedLongAgo($"t{i}", 100 + i, 60 + i);
        }

        MergedLongAgo("ancient", 200, 91 * 24 * 60);
        Tick();
        Assert.Equal(Enumerable.Range(100, 10), Gh.LinesAsked); // the last merged first
        Tick();
        Tick();
        Assert.Equal(Enumerable.Range(100, 12), Gh.LinesAsked);
        Assert.Equal(30, AddedOf("t11", "other"));
        Assert.Empty(Gh.Batches); // the totals are known
    }

    [Fact]
    public void APrThatGitHubDoesNotKnowIsAskedForItsFilesOnce()
    {
        MergedLongAgo("gone", 31, 60);
        Gh.Prs.Remove(31);
        Tick();
        Tick();
        Assert.Equal([31], Gh.LinesAsked);
        Assert.Null(AddedOf("gone", "code"));
        Assert.Equal(30, JsonRead.Int(Lines("gone")!["additions"]));
    }

    [Fact]
    public void WithoutAnAnswerForTheFilesThePassAsksNoMoreAndThePrWaitsAnHour()
    {
        MergedLongAgo("a", 31, 60);
        MergedLongAgo("b", 32, 70);
        Gh.LinesDown = true;
        Tick();
        Assert.Equal([31], Gh.LinesAsked);
        Gh.LinesDown = false;
        Tick();
        Assert.Equal([31, 32], Gh.LinesAsked);
        var lines = (JsonObject)Lines("a")!.DeepClone();
        lines["kinds_at"] = Ago(61);
        Patch("a", new JsonObject { ["pr_lines"] = lines });
        Tick();
        Assert.Equal([31, 32, 31], Gh.LinesAsked);
        Assert.False(Lines("a")!.ContainsKey("kinds_at"));
    }

    private string Body(int n) => JsonRead.Str(Gh.Prs[n]["body"]);

    [Fact]
    public void AnAcceptedReportPutsTheLinesOnTopOfThePrAndALaterOneUpdatesThem()
    {
        Implementing();
        Gh.Lines[7] = [new("src/a.cs", 5, 3), new("docs/a.md", 2, 0)];
        (Gh.Prs[7]["additions"], Gh.Prs[7]["deletions"]) = (7, 3);
        Report("a", "worker", "ready_for_review", 7);
        Tick();
        Assert.Equal("<!-- aiflow:lines -->\n**Lines added:** 5 code · 0 tests · 2 docs (3 removed)\n<!-- /aiflow:lines -->\n\n" + FakeGh.Plan, Body(7));

        Gh.Lines[7] = [new("src/a.cs", 9, 3)];
        (Gh.Prs[7]["additions"], Gh.Prs[7]["body"]) = (9, "## What was done\nmore"); // the agent replaced the description
        NewDispatcher().VerifyPr(Task("a"), "worker", new JsonObject { ["pr"] = 7, ["status"] = "ready_for_review" }, plan: false);
        Assert.StartsWith("<!-- aiflow:lines -->\n**Lines added:** 9 code", Body(7), StringComparison.Ordinal);
        Assert.EndsWith("-->\n\n## What was done\nmore", Body(7), StringComparison.Ordinal);

        NewDispatcher().VerifyPr(Task("a"), "worker", new JsonObject { ["pr"] = 7, ["status"] = "ready_for_review" }, plan: false);
        Assert.Equal(2, Gh.BodyEdits); // nothing changed: no edit
    }

    [Fact]
    public void APlanHasNoLines()
    {
        Start();
        Gh.AddPr(7, "a");
        Report("a", "planner", "plan_ready", 7);
        Tick();
        Assert.Equal("plan_review", State("a"));
        Assert.Equal(FakeGh.Plan, Body(7));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AFailureToWriteTheLinesDoesNotStopTheReport(bool files)
    {
        Implementing();
        (Gh.LinesDown, Gh.BodyEditFails) = (files, !files);
        Report("a", "worker", "ready_for_review", 7);
        Tick();
        Assert.Contains(State("a"), new[] { "ready", "in_review" });
        Assert.Equal(FakeGh.Plan, Body(7));
    }

    [Fact]
    public void BackfillFillsOldMergedAndDoneTasks()
    {
        FinishedWithPr("old", 21);
        FinishedWithPr("later", 22, state: "done"); // an interactive session left the PR, it was merged later
        Tick();
        foreach (var (tid, n) in new[] { ("old", 21), ("later", 22) })
        {
            Assert.True(JsonNode.DeepEquals(Counted(n), Totals(tid)), tid);
        }

        Tick();
        Assert.Single(Gh.Batches); // the result is there: not asked again
    }

    [Fact]
    public void BackfillFailedBatchMarksNothing()
    {
        FinishedWithPr("old", 21);
        Gh.Down = true;
        Tick();
        Assert.Null(Lines("old"));
        Gh.Down = false;
        Tick();
        Assert.Equal(30, JsonRead.Int(Lines("old")!["additions"]));
    }

    [Fact]
    public void BackfillMarksMissingAndClosedPrsFinal()
    {
        Add("gone");
        Patch("gone", new JsonObject { ["pr"] = 31, ["state"] = "merged" }); // no such PR in GitHub
        FinishedWithPr("shut", 32, state: "cancelled", prState: "CLOSED");
        Tick();
        Assert.Equal("not_found", JsonRead.Str(Lines("gone")!["none"]));
        Assert.Equal("closed", JsonRead.Str(Lines("shut")!["none"]));
        Tick();
        Assert.Single(Gh.Batches);
    }

    [Fact]
    public void BackfillAsksAnOpenPrAgainAfterAnHour()
    {
        FinishedWithPr("later", 22, state: "done", prState: "OPEN");
        Tick();
        Assert.True(JsonRead.Truthy(Lines("later")!["open"]));
        Tick();
        Assert.Single(Gh.Batches);
        Patch("later", new JsonObject { ["pr_lines"] = new JsonObject { ["pr"] = 22, ["open"] = true, ["at"] = Ago(61) } });
        Gh.Prs[22]["state"] = "MERGED";
        Tick();
        Assert.Equal(2, Gh.Batches.Count);
        Assert.Equal(30, JsonRead.Int(Lines("later")!["additions"]));
    }

    [Fact]
    public void BackfillCapturesAChangedPrAgain()
    {
        FinishedWithPr("old", 21);
        Patch("old", new JsonObject
        {
            ["pr_lines"] = new JsonObject { ["pr"] = 5, ["additions"] = 1, ["deletions"] = 1, ["merged_at"] = "2026-12-01T09:00:00Z" },
        });
        Tick();
        Assert.Equal(21, JsonRead.Int(Lines("old")!["pr"]));
        Assert.Equal(30, JsonRead.Int(Lines("old")!["additions"]));
    }

    [Fact]
    public void BackfillTakesAtMostThreeBatchesATick()
    {
        for (var i = 0; i < 70; i++)
        {
            FinishedWithPr($"t{i}", 100 + i);
        }

        Tick();
        Assert.Equal([20, 20, 20], Gh.Batches.Select(b => b.Count));
        Tick();
        Assert.Equal(70, Gh.Batches.Sum(b => b.Count));
    }
}

/// <summary>A turn that ended without a report: one reminder, then a human.</summary>
public sealed class TurnWithoutReportTests : ProjectCase
{
    [Fact]
    public void PlannerIsRemindedOnceThenHuman()
    {
        Add("a");
        Tick();
        var sid = Sid("a", "planner");
        Claude.FinishTurn(sid, minutesAgo: 5);
        var events = Tick();
        Assert.Equal("planning", State("a"));
        Assert.Contains("nudged", Kinds(events));
        Assert.Contains("aiflow report a --role planner", LastResumed);
        // the session snapshot is still old: no human yet
        Claude.FinishTurn(sid, minutesAgo: 5);
        Tick();
        Assert.Equal("planning", State("a"));
        Age("a", 5, "planner");
        Tick();
        Assert.Equal("needs_human", State("a"));
        Assert.Single(Claude.Resumed);
    }

    [Fact]
    public void ReportResetsTheReminder()
    {
        ToPlanReview("a", 7);
        Gh.AddLabel(7, "plan-approved");
        Tick();
        Claude.FinishTurn(Sid("a", "worker"), minutesAgo: 5);
        Age("a", 5);
        Tick();
        Assert.Single(Claude.Resumed);
        Report("a", "worker", "ready_for_review", 7);
        Tick();
        Assert.False((Task("a")["nudged"] as JsonObject)?.ContainsKey("worker") ?? false);
    }

    [Fact]
    public void WorkerThatCannotBeWokenGoesToHuman()
    {
        ToPlanReview("a", 7);
        Gh.AddLabel(7, "plan-approved");
        Tick();
        Claude.FinishTurn(Sid("a", "worker"), minutesAgo: 5);
        Age("a", 5);
        Claude.FailResume = true;
        Tick();
        Assert.Equal("needs_human", State("a"));
    }
}

/// <summary>A draft PR is shown before the result.</summary>
public sealed class EarlyPrTests : ProjectCase
{
    private static JsonObject Draft(string branch) => new()
    {
        ["state"] = "OPEN",
        ["headRefName"] = branch,
        ["isDraft"] = true,
        ["body"] = string.Empty,
        ["labels"] = new JsonArray(),
    };

    [Fact]
    public void PlannerThatDoesTheTaskItselfShowsItsDraftPrAtOnce()
    {
        Add("a");
        Tick();
        Gh.Prs[7] = Draft("ai/a");
        Report("a", "planner", "self_execute", 7, summary: "делаю");
        Tick();
        Assert.Equal(("planning", 7L), (State("a"), JsonRead.Int(Task("a")["pr"])));
        Assert.Equal(7, JsonRead.Int(Row()["pr"]));
    }

    [Fact]
    public void PrOfAnotherBranchIsNotTaken()
    {
        Add("a");
        Tick();
        Gh.Prs[7] = Draft("ai/other");
        Report("a", "planner", "self_execute", 7, summary: "делаю");
        Tick();
        Assert.Null(Task("a")["pr"]);
    }

    [Fact]
    public void WorkerWithoutAPlanReportsItsDraftPr()
    {
        ToDelegated("a");
        Gh.Prs[8] = Draft("ai/a");
        Report("a", "worker", "started", 8);
        Tick();
        Assert.Equal(("in_progress", 8L), (State("a"), JsonRead.Int(Task("a")["pr"])));
    }
}

/// <summary>A woken session keeps its model.</summary>
public sealed class SessionModelTests : ProjectCase
{
    [Fact]
    public void WokenSessionKeepsTheModelItWasStartedWith()
    {
        Add("a");
        Tick();
        var entry = (JsonObject)((JsonArray)Task("a")["sessions"]!["planner"]!)[^1]!;
        Assert.Equal(("opus", "medium"), (JsonRead.Str(entry["model"]), JsonRead.Str(entry["effort"])));
        Claude.FinishTurn(Sid("a", "planner"), minutesAgo: 5);
        Tick(); // the reminder to report is a wake
        Assert.Equal(("opus", "medium"), (JsonRead.Str(Claude.Resumed[^1]["model"]), JsonRead.Str(Claude.Resumed[^1]["effort"])));
    }

    [Fact]
    public void PlannerThatDidTheTaskGoesToReviewWithItsPr()
    {
        Add("a");
        Tick();
        Gh.AddPr(7, "a", body: "Что сделано");
        Report("a", "planner", "ready_for_review", 7);
        Claude.FinishTurn(Sid("a", "planner"));
        Tick();
        var t = Task("a");
        Assert.Equal("in_review", JsonRead.Str(t["state"]));
        Assert.Equal((7L, "simple", true), (JsonRead.Int(t["pr"]), JsonRead.Str(t["complexity"]), JsonRead.Truthy(t["self_executed"])));
        Assert.Equal("opus", JsonRead.Str(Claude.Resumed[^1]["model"])); // the review wakes it on its own model
    }

    [Fact]
    public void SessionsRecordedBeforeThisVersionGetTheConfiguredModel()
    {
        ToReady("a", 1, files: ["a.py"]); // a worker entry without the field model
        Tick();
        Assert.Equal("sonnet", JsonRead.Str(Claude.Resumed[^1]["model"]));
        ToReady("b", 2, files: ["b.py"]);
        var t = Task("b");
        t["self_executed"] = true;
        LastWorker(t)["name"] = "planner: b"; // the session of the planner that did the task itself
        Store.SaveTask(t);
        Tick();
        Assert.Equal("opus", JsonRead.Str(Claude.Resumed[^1]["model"]));
    }

    [Fact]
    public void NamedModelSurvivesAWake()
    {
        Add("a", new JsonObject { ["planner_model"] = "fable", ["planner_effort"] = "high" });
        Tick();
        Claude.FinishTurn(Sid("a", "planner"), minutesAgo: 5);
        Tick();
        Assert.Equal(("fable", "high"), (JsonRead.Str(Claude.Resumed[^1]["model"]), JsonRead.Str(Claude.Resumed[^1]["effort"])));
    }
}
