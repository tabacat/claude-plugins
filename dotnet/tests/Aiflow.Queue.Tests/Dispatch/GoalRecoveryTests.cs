using System.Text.Json.Nodes;
using Aiflow.Queue.Dispatch;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>A stopped task of a goal: the queue retries a transient failure, the goal session gets the others.</summary>
public sealed class GoalStopTests : GoalCase
{
    [Theory]
    [InlineData("tool")]
    [InlineData("session")]
    [InlineData("silent")]
    [InlineData("stall")]
    public void FirstTransientStopIsRetriedByTheQueueAndTheNextOneGoesToTheGoalSession(string code)
    {
        Round("a", "b");

        var events = Stop("a", code);

        Assert.Single(Texts(events, "goal_stop"));
        Assert.DoesNotContain("needs_human", Kinds(events));
        Tick();
        Assert.Equal("needs_human", State("a")); // the two minutes are not over
        var row = LiveRow("a");
        Assert.Null(row["needs"]);
        Assert.Contains("aiflow скоро повторит сам", JsonRead.Str(row["activity"]));
        Assert.Equal(0, GoalWakes);

        RetryTimeCame("a");
        Tick();
        Assert.Equal("planning", State("a"));
        Assert.Equal(1, JsonRead.Int(Task("a")["goal_retries"]));
        Assert.Contains("сломалось", LastResumed);
        Assert.Equal(0, GoalWakes);

        Assert.Single(Texts(Stop("a", code), "goal_stop"));
        Assert.Contains("решает сессия цели", JsonRead.Str(LiveRow("a")["activity"]));
        Tick();
        Assert.Equal(1, GoalWakes);
        Assert.Contains("automatic retries left: 1", LastResumed);
        Assert.Equal("goal_waiting", State("g"));
    }

    [Theory]
    [InlineData("rounds")]
    [InlineData("ci")]
    [InlineData("noci")]
    [InlineData("merge")]
    [InlineData("report")]
    [InlineData("deps")]
    [InlineData("closed")]
    [InlineData("asks")]
    [InlineData("denied")]
    [InlineData("other")]
    public void AnyOtherStopWakesTheGoalSessionOnceWhileTheRoundRuns(string code)
    {
        Round("a", "b");

        var events = Stop("a", code, "не выходит");
        Assert.Contains("goal_stop", Kinds(events));
        Assert.DoesNotContain("needs_human", Kinds(events));
        Tick();

        Assert.Equal(1, GoalWakes);
        foreach (var part in new[] { "- a (a) — stopped: не выходит", "--status resolve", "Do not report round" })
        {
            Assert.Contains(part, LastResumed);
        }

        Assert.Equal("goal_waiting", State("g"));
        Tick();
        Assert.Equal(1, GoalWakes);
        Assert.Equal("planning", State("b"));
    }

    [Theory]
    [InlineData("label")]
    [InlineData("changes_requested")]
    public void StopByAPersonWaitsForAPerson(string code)
    {
        Round("a", "b");

        var events = Stop("a", code);

        Assert.Contains("needs_human", Kinds(events));
        Assert.DoesNotContain("goal_stop", Kinds(events));
        Tick();
        Assert.Equal(0, GoalWakes);
        Assert.Contains("сломалось", JsonRead.Str(LiveRow("a")["needs"]));
        Resolve(Decision("a", "retry"));
        Assert.Equal("needs_human", State("a")); // the goal session cannot send it on either
    }

    [Fact]
    public void AfterTwoRetriesTheTaskWaitsForTheUserAndHisRetryStartsTheCountOver()
    {
        Round("a", "b");
        Patch("a", new JsonObject { ["goal_retries"] = Dispatcher.GoalRetryMax });

        var events = Stop("a", "session");

        Assert.Contains("needs_human", Kinds(events));
        Assert.DoesNotContain("goal_stop", Kinds(events));
        Store.Command(new JsonObject { ["cmd"] = "retry", ["id"] = "a" });
        Tick();
        Assert.Equal("planning", State("a"));
        Assert.Contains("goal_stop", Kinds(Stop("a", "session")));
        Assert.False(Task("a").ContainsKey("goal_retries"));
    }

    [Fact]
    public void GoalThatEndedLeavesTheStopToTheUser()
    {
        Round("a", "b");
        Stop("a", "session");
        Patch("g", new JsonObject { ["state"] = "cancelled" });

        var events = Tick();

        Assert.Contains("needs_human", Kinds(events));
        Assert.False(Task("a").ContainsKey("goal_stop"));
        Tick();
        Assert.Equal("needs_human", State("a"));
    }

    [Theory]
    [InlineData("tool")]
    [InlineData("session")]
    [InlineData("silent")]
    [InlineData("stall")]
    [InlineData("ci")]
    public void TaskOutsideTheGoalStopsAsUsual(string code)
    {
        SetConfig(new JsonObject { ["concurrency"] = 3 });
        Add("x");
        Round("a", "b");
        Assert.Equal("planning", State("x"));

        var events = Stop("x", code);

        Assert.Contains("needs_human", Kinds(events));
        Assert.DoesNotContain("goal_stop", Kinds(events));
        Assert.False(Task("x").ContainsKey("goal_stop"));
        Tick();
        Assert.Equal("needs_human", State("x"));
        Assert.Contains("сломалось", JsonRead.Str(LiveRow("x")["needs"]));
        Assert.Equal(0, GoalWakes);
    }

    [Theory]
    [InlineData("tool")]
    [InlineData("session")]
    [InlineData("silent")]
    public void StoppedGoalSessionIsRetriedByTheQueueUnderTheSameLimit(string code)
    {
        StartGoal();

        Assert.Contains("goal_stop", Kinds(Stop("g", code)));
        Assert.Equal("deciding", JsonRead.Str(LiveRow("g")["goal_info"]!["state"]));
        RetryTimeCame("g");
        Tick();
        Assert.Equal("goal_working", State("g"));
        Stop("g", code);
        RetryTimeCame("g");
        Tick();
        Assert.Equal(2, JsonRead.Int(Task("g")["goal_retries"]));

        var events = Stop("g", code);
        Assert.Contains("needs_human", Kinds(events));
        Assert.Equal("human", JsonRead.Str(LiveRow("g")["goal_info"]!["state"]));
    }

    [Fact]
    public void ReportOfTheGoalSessionStartsItsCountOver()
    {
        StartGoal();
        Patch("g", new JsonObject { ["goal_retries"] = 2 });
        QueueRound("a");
        Tick();
        Assert.Equal("goal_waiting", State("g"));
        Assert.False(Task("g").ContainsKey("goal_retries"));
    }

    [Fact]
    public void GoalThatAsksTheUserIsNotRetried()
    {
        StartGoal();
        Report("g", "planner", "blocked", summary: "какой хостинг?");
        var events = Tick();
        Assert.Contains("needs_human", Kinds(events));
        Assert.False(Task("g").ContainsKey("goal_stop"));
    }
}

/// <summary>When a round with stopped tasks is finished, and which prompt the goal session gets.</summary>
public sealed class GoalRoundEndTests : GoalCase
{
    [Fact]
    public void StopInAFinishedRoundComesOnlyWithTheRoundPrompt()
    {
        Round("a", "b");
        Patch("b", new JsonObject { ["state"] = "merged", ["pr"] = 21 });
        Stop("a", "ci", "сборка падает");

        Tick();

        Assert.Equal(1, GoalWakes);
        Assert.Equal("goal_working", State("g"));
        Assert.Contains("Round 1 of the goal g is finished", LastResumed);
        Assert.Contains("сборка падает", LastResumed);
        Assert.Contains("--status resolve", LastResumed);
    }

    [Fact]
    public void RetryAfterAFinishedRoundOpensTheSameRoundAgain()
    {
        Round("a");
        Stop("a", "ci");
        Tick();
        Assert.Equal("goal_working", State("g"));

        Resolve(Decision("a", "retry", "собери локально"));
        Tick();

        Assert.Equal("goal_waiting", State("g"));
        Assert.Equal(1, JsonRead.Int(Task("g")["goal_round"]));
        Assert.Equal("planning", State("a"));

        // the round ends again, and the next report belongs to round 2
        Patch("a", new JsonObject { ["state"] = "merged", ["pr"] = 21 });
        GoalTurnEnds();
        Tick();
        Assert.Equal("goal_working", State("g"));
        QueueRound("c");
        Tick();
        Assert.Equal(2, JsonRead.Int(Task("g")["goal_round"]));
        Assert.Equal(2, JsonRead.Int(Task("c")["goal_round"]));
        Assert.Equal("goal_waiting", State("g"));
    }

    [Fact]
    public void LeavingEverythingAfterAFinishedRoundStillOwesTheNextRound()
    {
        Round("a");
        Stop("a", "ci");
        Tick();

        var events = Resolve(Decision("a", "leave", "нужен ключ"));

        Assert.Contains("needs_human", Kinds(events));
        Assert.Equal("goal_working", State("g"));
        GoalTurnEnds();
        Tick();
        Assert.Equal(2, GoalWakes);
        Assert.Contains("without a final report", LastResumed); // one reminder, not the round prompt again
        Assert.Equal("goal_working", State("g"));

        Report("g", "planner", "resolve", summary: "решил", details: """[{"task": "a", "action": "leave"}]""");
        GoalTurnEnds();
        Tick();
        GoalTurnEnds();
        Tick();
        Assert.Equal(2, GoalWakes); // the empty decision does not bring a second reminder
        Assert.Equal("needs_human", State("g"));
    }

    [Fact]
    public void LastRoundIsDecidedBeforeTheRoundsRunOut()
    {
        StartGoal(new JsonObject { ["goal_max_rounds"] = 1 });
        QueueRound("a");
        Tick();
        Stop("a", "ci");

        Tick();

        Assert.Equal("goal_waiting", State("g"));
        Assert.Contains("it is the last one", LastResumed);
        Assert.DoesNotContain("aiflow wakes you when this one is finished", LastResumed);
        Resolve(Decision("a", "leave"));
        GoalTurnEnds();
        Tick();
        Assert.Equal("needs_human", State("g"));
        Assert.Equal("out", JsonRead.Str(LiveRow("g")["goal_info"]!["state"]));
    }

    [Fact]
    public void TaskThatWaitsForAStoppedOneDoesNotHoldTheRound()
    {
        StartGoal();
        Add("b", new JsonObject { ["goal"] = "g", ["goal_round"] = 1, ["title"] = "b", ["depends_on"] = Strings("a") });
        Add("c", new JsonObject { ["goal"] = "g", ["goal_round"] = 1, ["title"] = "c", ["depends_on"] = Strings("b") });
        QueueRound("a");
        Tick();
        Assert.Equal("new", State("b"));

        Stop("a", "label");
        Tick();

        Assert.Equal("goal_working", State("g"));
        Assert.Contains("- b (b): new — not started: it waits for a", LastResumed);
        Assert.Contains("- c (c): new — not started: it waits for b", LastResumed);
    }

    [Fact]
    public void PendingRetryHoldsTheRound()
    {
        Round("a", "b");
        Patch("b", new JsonObject { ["state"] = "merged", ["pr"] = 21 });
        Stop("a", "session");

        Tick();

        Assert.Equal("goal_waiting", State("g"));
        Assert.Equal(0, GoalWakes);
        Patch("a", new JsonObject { ["retry_requested"] = true });
        Tick();
        Assert.Equal("goal_waiting", State("g"));
        Assert.Equal(0, GoalWakes);
    }

    [Fact]
    public void TurnWithoutADecisionLeavesTheTaskToTheUserAndTheRoundGoesOn()
    {
        Round("a", "b");
        Stop("a", "ci");
        Tick();
        Assert.Equal(1, GoalWakes);

        GoalTurnEnds();
        var events = Tick();

        Assert.Contains("needs_human", Kinds(events));
        Assert.Contains("сломалось", JsonRead.Str(LiveRow("a")["needs"]));
        Assert.Equal(1, GoalWakes); // no reminder
        Assert.Equal("goal_waiting", State("g"));
        Assert.Equal("planning", State("b"));
    }
}

/// <summary><c>aiflow report &lt;goal&gt; --status resolve</c>: what the goal session decides, and what the queue refuses.</summary>
public sealed class GoalResolveTests : GoalCase
{
    /// <summary>The task a stopped, the goal session was told; b works.</summary>
    private void Told(string code = "ci", string reason = "сломалось")
    {
        Round("a", "b");
        Stop("a", code, reason);
        Tick();
        Assert.Equal(1, GoalWakes);
    }

    // the refused decisions are named to the session in its next prompt
    private string NextStopPrompt()
    {
        Stop("b", "ci");
        Tick();
        return Woken(Sid("g", "planner"));
    }

    [Fact]
    public void RetrySendsTheTaskOnWithTheNote()
    {
        Told();

        Resolve(Decision("a", "retry", "возьми SQLite вместо Postgres"));
        Tick(); // the task can come before the goal in a pass: then it goes on in the next one

        Assert.Equal("planning", State("a"));
        Assert.Contains("сессия цели: возьми SQLite вместо Postgres", Woken(Sid("a", "planner")));
        Assert.Equal(1, JsonRead.Int(Task("a")["goal_retries"]));
        Assert.Equal(("goal_waiting", 1), (State("g"), JsonRead.Int(Task("g")["goal_round"])));
        Assert.Equal("критерии: 1) собирается\n", File.ReadAllText(Path.Combine(Store.Runs, "g", "goal-notes.md")));
    }

    [Fact]
    public void NoteReachesATaskWhoseSessionIsNotResumed()
    {
        Told();
        Patch("a", new JsonObject { ["sessions"] = new JsonObject() });

        Resolve(Decision("a", "retry", "возьми SQLite"));
        Tick();

        Assert.Equal("возьми SQLite", JsonRead.Str(Assert.Single((JsonArray)Task("a")["amendments"]!)!["text"]));
        Assert.NotEqual("needs_human", State("a"));
    }

    [Fact]
    public void AllowPathsGivesThePathWithoutUsingUpARetry()
    {
        Told();

        Resolve(Decision("a", "allow_paths", "нужен для сборки", ".github/workflows/ci.yml"));
        Tick();

        Assert.Equal([".github/workflows/ci.yml"], Granted("a"));
        Assert.Equal("planning", State("a"));
        Assert.False(Task("a").ContainsKey("goal_retries"));
        Assert.Contains("aiflow (не человек) разрешил", Woken(Sid("a", "planner")));
    }

    [Fact]
    public void LeaveCallsTheUserWithTheNoteAndTheStopIsNotSentAgain()
    {
        Told();

        var events = Resolve(Decision("a", "leave", "создайте ключ в консоли"));

        Assert.Contains("создайте ключ в консоли", Assert.Single(Texts(events, "needs_human")));
        GoalTurnEnds();
        Tick();
        Assert.Equal(1, GoalWakes);
        Assert.Equal("needs_human", State("a"));
    }

    [Fact]
    public void TasksOutsideTheGoalAndTasksThatDoNotWaitAreRefused()
    {
        SetConfig(new JsonObject { ["concurrency"] = 3 });
        Add("x");
        Add("h", new JsonObject { ["kind"] = "goal", ["title"] = "h", ["hold"] = new JsonObject { ["at"] = Ago(0) } });
        Add("y", new JsonObject { ["goal"] = "h", ["goal_round"] = 1, ["title"] = "y" }); // a task of another goal
        Told();
        Stop("x", "ci");
        Stop("y", "ci");

        var events = Resolve(Decision("x", "retry"), Decision("y", "allow_paths", string.Empty, "package.json"),
            Decision("b", "retry"), Decision("nothing", "leave"));

        Assert.Equal(4, Texts(events, "goal_refused").Count);
        Assert.Equal("needs_human", State("x"));
        Assert.Equal("needs_human", State("y"));
        Assert.Empty(Granted("y"));
        Assert.False(Task("b").ContainsKey("goal_retries"));
        var next = NextStopPrompt();
        Assert.Contains("x is not a task of this goal", next);
        Assert.Contains("y is not a task of this goal", next);
        Assert.Contains("b does not wait for a decision", next);
        Assert.False(Task("g").ContainsKey("goal_refused")); // told once
    }

    [Fact]
    public void LimitOfRetriesHoldsForTheGoalSessionToo()
    {
        Told();
        Patch("a", new JsonObject { ["goal_retries"] = Dispatcher.GoalRetryMax });

        var events = Resolve(Decision("a", "retry"));

        Assert.Single(Texts(events, "goal_refused"));
        Assert.Equal("needs_human", State("a"));
        GoalTurnEnds();
        Assert.Contains("needs_human", Kinds(Tick())); // it did not decide: the user does
    }

    [Fact]
    public void TaskOnHoldAndTaskWithAMergedPrAreNotRetried()
    {
        Told();
        Patch("a", new JsonObject { ["hold"] = new JsonObject { ["at"] = Ago(0) } });
        Assert.Single(Texts(Resolve(Decision("a", "retry")), "goal_refused"));
        Assert.Equal("needs_human", State("a"));
        Assert.False(JsonRead.Truthy(Task("a")["retry_requested"]));

        Gh.AddPr(9, "a");
        Gh.Prs[9]["state"] = "MERGED";
        Patch("a", new JsonObject { ["hold"] = null, ["pr"] = 9 });
        Report("g", "planner", "resolve", details: """[{"task": "a", "action": "retry"}]""");
        Tick();
        Assert.Equal("merged", State("a"));
        Assert.False(Task("a").ContainsKey("goal_retries"));
    }

    [Fact]
    public void PathOfAPersonIsRefusedAndAnAllowedPathIsNotANewOne()
    {
        Told();
        var events = Resolve(Decision("a", "allow_paths", string.Empty, ".claude/settings.json"));
        Assert.Contains(".claude/settings.json", Assert.Single(Texts(events, "goal_refused")));
        Assert.Equal("needs_human", State("a"));
        Assert.Empty(Granted("a"));

        Patch("a", new JsonObject { ["goal_allowed_paths"] = Strings(".github/**") });
        events = Resolve(Decision("a", "allow_paths", string.Empty, ".github/workflows/ci.yml"));
        Assert.Contains("retry", Assert.Single(Texts(events, "goal_refused")));
        Assert.Equal("needs_human", State("a"));
    }

    [Fact]
    public void UnreadableDecisionsChangeNothing()
    {
        Told();
        Report("g", "planner", "resolve", details: "повтори a");
        var events = Tick();
        Assert.Single(Texts(events, "goal_refused"));
        Assert.Equal(("needs_human", "goal_waiting"), (State("a"), State("g")));
    }
}

/// <summary>Protected paths that a task of a goal asks for.</summary>
public sealed class GoalPathTests : GoalCase
{
    private const string Ci = ".github/workflows/ci.yml";

    [Fact]
    public void StopForAPathIsAnsweredAndTheTaskGoesOn()
    {
        Round("a", "b");

        var events = Stop("a", "asks", $"protected path {Ci}: сборке нужен раннер");

        Assert.Contains("goal_stop", Kinds(events));
        Assert.DoesNotContain("needs_human", Kinds(events));
        Assert.Equal([Ci], Granted("a"));
        Assert.Empty((JsonArray)Task("a")["allowed_protected_paths"]!);
        Assert.Contains(Store.Task("a")!["history"]!.AsArray(), h => JsonRead.Str(h!["note"]).Contains($"aiflow разрешил защищённые пути (задача цели): {Ci}"));
        Tick();
        Assert.Equal("planning", State("a"));
        Assert.Contains($"aiflow (не человек) разрешил этой задаче защищённые пути: {Ci}", LastResumed);
        Assert.False(Task("a").ContainsKey("goal_retries"));
        Assert.Equal(0, GoalWakes);
        Assert.Equal([Ci], ((JsonArray)LiveRow("a")["allowed_paths"]!).Select(x => JsonRead.Str(x)));
        Assert.False(JsonRead.Truthy(LiveRow("a")["asks_paths"]));
    }

    [Theory]
    [InlineData("config/.env")]
    [InlineData(".claude/settings.json")]
    [InlineData("../other/file.txt")]
    public void PathThatOnlyAPersonAllowsGoesToTheGoalSession(string path)
    {
        Round("a", "b");

        Stop("a", "asks", $"protected path {path}: нужен");
        Tick();

        Assert.Empty(Granted("a"));
        Assert.Equal("needs_human", State("a"));
        Assert.Equal(1, GoalWakes);
        Assert.Contains($"it asks for the paths {path}", LastResumed);
        Assert.Contains("Only the user allows .aiflow/**", LastResumed);
    }

    [Fact]
    public void MixedRequestGetsWhatIsAllowedAndTheRestIsDecided()
    {
        Round("a", "b");

        Stop("a", "asks", $"protected path {Ci}, .claude/settings.json: нужны");
        Tick();

        Assert.Equal([Ci], Granted("a"));
        Assert.Equal(1, GoalWakes);
        Assert.Contains("it asks for the paths .claude/settings.json;", LastResumed);
    }

    [Fact]
    public void AutomaticPermissionCanBeTurnedOff()
    {
        SetConfig(new JsonObject { ["goal_keep_paths"] = Strings("**") });
        Round("a", "b");
        Stop("a", "asks", $"protected path {Ci}: нужен");
        Tick();
        Assert.Empty(Granted("a"));
        Assert.Equal(1, GoalWakes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SessionThatAsksForAPathGetsTheAnswerOfAiflow(bool inTheCard)
    {
        Round("a", "b");
        Asks("a", $"Можно менять защищённый путь `{Ci}`?", inTheCard);

        var events = Tick();

        Assert.Equal([Ci], Granted("a"));
        Assert.Contains("aiflow itself, not a person, allowed", LastResumed);
        Assert.Contains(Ci, LastResumed);
        Assert.Empty(Texts(events, "needs_input"));
        Assert.Equal("planning", State("a"));
    }

    [Fact]
    public void KeptPathInAQuestionIsAnsweredThatNobodyIsThere()
    {
        Round("a", "b");
        Asks("a", "Можно менять защищённый путь `.claude/settings.json`?", inTheCard: true);
        Tick();
        Assert.Empty(Granted("a"));
        Assert.Contains("Nobody will answer the question", LastResumed);
    }

    [Theory]
    [InlineData("aiflow allow-path a .github/**", ".github/**")]
    [InlineData("protected path '.github/**': раннер", ".github/**")]
    [InlineData("protected path 'package.json': новая зависимость", "package.json")]
    [InlineData("protected path 'tsconfig*.json': строгий режим", "tsconfig*.json")]
    public void PathOfThePlanIsAllowedBeforeTheQueueApprovesIt(string line, string path)
    {
        Round("a", "b");
        Says("a", "План готов, для ревью нужно разрешение:\n" + line);
        Plan("a", 12);
        Tick();
        Tick();
        Assert.Contains(State("a"), new[] { "approved", "in_progress" });
        Assert.Equal([path], Granted("a"));
        Assert.False(JsonRead.Truthy(Task("a")["path_asked"]));
    }

    [Fact]
    public void PermissionOfAPersonIsKeptApartAndOpensAKeptPath()
    {
        Round("a", "b");
        Patch("a", new JsonObject { ["goal_allowed_paths"] = Strings(".github/**"), ["goal_retries"] = 2 });
        Stop("a", "ci");
        Store.Command(new JsonObject
        {
            ["cmd"] = "allow_paths",
            ["id"] = "a",
            ["paths"] = Strings(".github/**", ".claude/settings.json"),
        });

        Tick();

        var t = Task("a");
        Assert.Equal([".github/**", ".claude/settings.json"], ((JsonArray)t["allowed_protected_paths"]!).Select(x => JsonRead.Str(x)));
        Assert.False(t.ContainsKey("goal_retries"));
        Assert.Equal("planning", State("a"));
        Assert.True(ProtectedPaths.Allows(t, Store.Config(), ".claude/settings.json"));
    }

    [Fact]
    public void TaskOutsideTheGoalWaitsForTheUser()
    {
        SetConfig(new JsonObject { ["concurrency"] = 3 });
        Add("x");
        Round("a", "b");

        var events = Stop("x", "asks", $"protected path {Ci}: нужен");

        Assert.Contains("needs_human", Kinds(events));
        Tick();
        Assert.Equal("needs_human", State("x"));
        Assert.Empty(Granted("x"));
        Assert.True(JsonRead.Truthy(LiveRow("x")["asks_paths"]));
        Assert.Equal(0, GoalWakes);
    }

    [Fact]
    public void GrantStaysWhenTheGoalIsCancelled()
    {
        Round("a", "b");
        Stop("a", "asks", $"protected path {Ci}: нужен");
        Tick();
        Patch("g", new JsonObject { ["state"] = "cancelled" });
        var events = Stop("a", "asks", "protected path package.json: нужен");
        Assert.Contains("needs_human", Kinds(events));
        Assert.Equal([Ci], Granted("a"));
    }

    private void Asks(string tid, string text, bool inTheCard)
    {
        var session = Claude.Sessions[Sid(tid, "planner")];
        session["state"] = "blocked";
        session["waitingFor"] = "ответ";
        if (inTheCard)
        {
            session["question"] = text;
        }
        else
        {
            Says(tid, text);
        }
    }
}

/// <summary>A red base branch while a goal works.</summary>
public sealed class GoalRedBaseTests : GoalCase
{
    private const string FixTask = "fix-base-abc1234";

    public GoalRedBaseTests() => SetConfig(new JsonObject { ["base_fix"] = "ask" });

    /// <summary>The build failed, and failed again after the rerun.</summary>
    private List<JsonObject> StillRed()
    {
        Red();
        var events = Tick();
        Red(attempt: 2);
        return [.. events, .. Tick()];
    }

    [Fact]
    public void FixTaskIsQueuedWithoutAQuestionAndBelongsToTheGoal()
    {
        Round("a");

        var events = StillRed();

        Assert.Equal([7L], Gh.Reruns); // the rerun comes first, as always
        Assert.DoesNotContain("base_red", Kinds(events));
        Assert.DoesNotContain("спрошу", Joined(events), StringComparison.Ordinal);
        Assert.Equal([FixTask], BaseFixTasks());
        var t = Task(FixTask);
        Assert.Equal(("g", 1), (JsonRead.Str(t["goal"]), JsonRead.Int(t["goal_round"])));
        Assert.Contains("goal_stop", Kinds(Stop(FixTask, "session")));
        Assert.False(JsonRead.Truthy(Hold()!["ask"]));
    }

    [Fact]
    public void WhileTheGoalDecidesTheFixBelongsToTheNextRound()
    {
        StartGoal();
        StillRed();
        Assert.Equal(1, JsonRead.Int(Task(FixTask)["goal_round"]));
        Assert.Null(Task("g")["goal_round"]);
    }

    [Theory]
    [InlineData("hold")]
    [InlineData("done")]
    public void GoalThatDoesNotWorkChangesNothing(string how)
    {
        Round("a");
        Patch("g", how == "hold" ? new JsonObject { ["hold"] = new JsonObject { ["at"] = Ago(0) } } : new JsonObject { ["state"] = "done" });
        Assert.Contains("base_red", Kinds(StillRed()));
        Assert.Empty(BaseFixTasks());
    }

    [Fact]
    public void OffStaysOff()
    {
        SetConfig(new JsonObject { ["base_fix"] = "off" });
        Round("a");
        StillRed();
        Assert.Empty(Gh.Reruns);
        Assert.Empty(BaseFixTasks());

        // the user asks for it: his task, not the goal's
        Store.Command(new JsonObject { ["cmd"] = "fix_base" });
        Tick();
        Assert.Equal([FixTask], BaseFixTasks());
        Assert.Null(Task(FixTask)["goal"]);
        Assert.Null(Task("g")["goal_base_fixes"]);
    }

    [Fact]
    public void AfterThreeFixTasksInARowTheUserIsAskedUntilAGreenBuild()
    {
        SetConfig(new JsonObject { ["base_fix_reruns"] = 0 });
        Round("a");
        for (var i = 1; i <= Goals.BaseFixes; i++)
        {
            Red(sha: $"{i}bc1234def5678");
            Tick();
            Assert.Equal(i, BaseFixTasks().Count);
            Patch(BaseFixTasks()[^1], new JsonObject { ["state"] = "merged" });
        }

        Red(sha: "9bc1234def5678");
        Assert.Contains("base_red", Kinds(Tick()));
        Assert.Equal(Goals.BaseFixes, BaseFixTasks().Count);

        Gh.PushRun = new JsonObject { ["status"] = "completed", ["conclusion"] = "success", ["headSha"] = "fff0000aaa1111" };
        Tick();
        Assert.False(Task("g").ContainsKey("goal_base_fixes"));
        Red(sha: "8bc1234def5678");
        Tick();
        Assert.Equal(Goals.BaseFixes + 1, BaseFixTasks().Count);
    }
}
