using System.Text.Json.Nodes;
using Aiflow.Queue.Dispatch;
using Aiflow.View;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>What the base-branch tests share: the queue, its pauses and the repair record.</summary>
public abstract class BaseCase : ProjectCase
{
    protected const string Sha = "abc1234def5678";

    protected const string RunUrl = "https://example.test/runs/7";

    /// <summary>The last build of the base branch failed.</summary>
    protected void Red(int attempt = 1, string? sha = null) => Gh.PushRun = new JsonObject
    {
        ["status"] = "completed",
        ["conclusion"] = "failure",
        ["url"] = RunUrl,
        ["headSha"] = sha ?? Sha,
        ["databaseId"] = 7,
        ["attempt"] = attempt,
        ["displayTitle"] = "Merge ui",
    };

    /// <summary>The repair record <c>base_fix</c> of the queue, or an empty object.</summary>
    protected JsonObject Fix() => Store.Queue()["base_fix"] as JsonObject ?? [];

    /// <summary>The reasons to pause, sorted.</summary>
    protected List<string> Pauses() =>
        [.. (Store.Queue()["pauses"] as JsonObject ?? []).Select(p => p.Key).Order(StringComparer.Ordinal)];

    protected List<string> BaseFixTasks() =>
        [.. Store.Tasks().Where(t => JsonRead.Truthy(t["base_fix"])).Select(t => JsonRead.Str(t["id"]))];

    protected List<string> TaskIds() => [.. Store.Tasks().Select(t => JsonRead.Str(t["id"]))];

    protected JsonObject? Hold() => PanelState()["review_hold"] as JsonObject;

    protected static string Joined(IEnumerable<JsonObject> events, string? kind = null) =>
        string.Join(" ", events.Where(e => kind is null || JsonRead.Str(e["kind"]) == kind).Select(e => JsonRead.Str(e["text"])));

    protected void ToQueue(Action<JsonObject> change)
    {
        var q = Store.Queue();
        change(q);
        Store.SaveQueue(q);
    }
}

/// <summary>The pause of a red base branch.</summary>
public sealed class RedBranchPausesTests : BaseCase
{
    [Fact]
    public void RedBaseBranchHoldsReviewsAndGreenReleasesThem()
    {
        Gh.PushRun = new JsonObject { ["status"] = "completed", ["conclusion"] = "failure", ["url"] = "u" };
        Add("a");
        var events = Tick();
        Assert.Equal(["integration_red"], Pauses());
        Assert.Contains("paused", Kinds(events));
        Assert.Equal("planning", State("a")); // the red branch does not hold planning
        Assert.DoesNotContain("paused", Kinds(Tick())); // not again each pass
        Store.Command(new JsonObject { ["cmd"] = "resume" });
        Tick();
        Assert.Equal(["integration_red"], Pauses()); // a manual "resume" does not lift the red branch
        Assert.Equal("u", JsonRead.Str(Store.Queue()["pauses"]!["integration_red"]!["note"])); // the build address, for the panel
        Gh.PushRun = new JsonObject { ["status"] = "completed", ["conclusion"] = "success" };
        events = Tick();
        Assert.Empty(Pauses());
        Assert.Contains("unpaused", Kinds(events));
    }

    [Fact]
    public void ManualResumeWithTheRedBranchLeft()
    {
        Gh.PushRun = new JsonObject { ["status"] = "completed", ["conclusion"] = "failure" };
        Store.Command(new JsonObject { ["cmd"] = "pause" });
        Add("a");
        Tick();
        Assert.Equal(["integration_red", "manual"], Pauses());
        Assert.Equal("new", State("a")); // the manual pause holds everything
        Store.Command(new JsonObject { ["cmd"] = "resume" });
        var events = Tick();
        Assert.Equal(["integration_red"], Pauses());
        var text = Texts(events, "unpaused")[0]; // the queue goes on: this is not "the pause stays"
        Assert.Contains("ревью и мерж ждут", text);
        Assert.Equal("planning", State("a"));
    }
}

/// <summary>The CI of the base branch in the project header.</summary>
public sealed class BaseBranchCiTests : BaseCase
{
    private static JsonObject RunOf(string name, string? conclusion = "success", string status = "completed") => new()
    {
        ["workflowName"] = name,
        ["status"] = status,
        ["conclusion"] = conclusion,
        ["createdAt"] = "2026-01-01T10:00:00Z",
        ["headSha"] = "abc1234def",
        ["url"] = $"https://example.test/runs/{name}",
    };

    private int ListCalls() => Gh.Calls.Count(c => c.Count >= 2 && c[0] == "run" && c[1] == "list");

    private JsonObject? BaseCi() => Store.Queue()["base_ci"] as JsonObject;

    [Fact]
    public void RedWorkflowMakesTheStateRedAndPointsAtIt()
    {
        Gh.Runs = [RunOf("ci"), RunOf("deploy", "failure")];
        Tick();
        var b = BaseCi()!;
        Assert.Equal(("master", "fail", "https://example.test/runs/deploy"),
            (JsonRead.Str(b["branch"]), JsonRead.Str(b["state"]), JsonRead.Str(b["url"])));
        Assert.Equal([("ci", "ok"), ("deploy", "fail")],
            ((JsonArray)b["workflows"]!).Select(w => (JsonRead.Str(w!["name"]), JsonRead.Str(w["state"]))));
        Assert.True(JsonRead.Truthy(b["checked_at"]));
    }

    [Fact]
    public void RunningWorkflowAndGreen()
    {
        Gh.Runs = [RunOf("ci"), RunOf("deploy", null, "in_progress")];
        Tick();
        Assert.Equal("run", JsonRead.Str(BaseCi()!["state"]));
        Assert.Equal("https://example.test/runs/deploy", JsonRead.Str(BaseCi()!["url"]));
        Gh.Runs = [RunOf("ci"), RunOf("deploy", "cancelled")];
        Tick();
        Assert.Equal("ok", JsonRead.Str(BaseCi()!["state"]));
    }

    [Fact]
    public void NoPushWorkflowsNoField()
    {
        Tick();
        Assert.False(Store.Queue().ContainsKey("base_ci"));
        Gh.Runs = [RunOf("ci")];
        Tick();
        Assert.NotNull(BaseCi());
        Gh.Runs = [];
        Tick();
        Assert.Null(BaseCi());
    }

    [Fact]
    public void GhFailureKeepsTheLastValue()
    {
        Gh.Runs = [RunOf("ci")];
        Tick();
        var checkedAt = JsonRead.Str(BaseCi()!["checked_at"]);
        Gh.RunsDown = true;
        Tick();
        Assert.Equal(checkedAt, JsonRead.Str(BaseCi()!["checked_at"]));
        Assert.Equal("ok", JsonRead.Str(BaseCi()!["state"]));
    }

    [Fact]
    public void WatchingIntegrationReadsOncePerTick()
    {
        Gh.Runs = [RunOf("ci")];
        Tick();
        Tick();
        Assert.Equal(2, ListCalls());
    }

    [Fact]
    public void WithoutWatchingTheGreenStateIsReadAtMostEveryTwoMinutes()
    {
        SetConfig(new JsonObject { ["watch_integration"] = false });
        Gh.Runs = [RunOf("ci")];
        Tick();
        Tick();
        Assert.Equal(1, ListCalls());
        ToQueue(q => q["base_ci_read_at"] = Ago(3));
        Tick();
        Assert.Equal(2, ListCalls());
    }

    [Fact]
    public void WithoutWatchingARunningStateIsReadEveryTick()
    {
        SetConfig(new JsonObject { ["watch_integration"] = false });
        Gh.Runs = [RunOf("ci", null, "in_progress")];
        Tick();
        Tick();
        Assert.Equal(2, ListCalls());
        Assert.Empty(Pauses());
    }

    [Fact]
    public void RenamedBaseBranchDropsTheOldValue()
    {
        Gh.Runs = [RunOf("ci")];
        Tick();
        Gh.RunsDown = true;
        Dispatcher.SeeBase(Store.Root, "main", true, DateTimeOffset.UtcNow);
        SetConfig(new JsonObject { ["base_branch"] = "main" });
        Tick();
        Assert.Null(BaseCi());
    }

    [Fact]
    public void ABranchWithTheSameLastPartIsNotTheBaseBranch()
    {
        var branch = JsonRead.Str(Store.Config()["base_branch"]);
        void Git(params string[] args) =>
            Assert.Equal(0, ProcessRunner.Run(["git", "-c", "user.name=t", "-c", "user.email=t@example.com", .. args], Store.Root, timeoutSeconds: 30).ExitCode);
        Git("init", "-q", "-b", "feature/" + branch);
        Git("commit", "-q", "--allow-empty", "-m", "start");
        Git("remote", "add", "origin", Store.Root);

        Dispatcher.SeeBase(Store.Root, branch, true, DateTimeOffset.UnixEpoch); // checked long ago: the pass asks origin
        Tick();
        Assert.Contains("base_missing", Pauses());

        Git("branch", branch);
        Dispatcher.SeeBase(Store.Root, branch, false, DateTimeOffset.UnixEpoch);
        Tick();
        Assert.DoesNotContain("base_missing", Pauses());
    }

    [Fact]
    public void StateCarriesIt()
    {
        Assert.False(PanelState().ContainsKey("base_ci"));
        Gh.Runs = [RunOf("ci", "failure")];
        Tick();
        Assert.Equal("fail", JsonRead.Str(PanelState()["base_ci"]!["state"]));
    }
}

/// <summary>With a red base branch tasks are planned and written, only review and merge wait.</summary>
public sealed class RedBaseHoldsOnlyReviewsTests : BaseCase
{
    private const string Url = "https://example.test/runs/1";

    private List<JsonObject> RedTick()
    {
        Gh.PushRun = new JsonObject { ["status"] = "completed", ["conclusion"] = "failure", ["url"] = Url };
        return Tick();
    }

    private List<JsonObject> GreenTick()
    {
        Gh.PushRun = new JsonObject { ["status"] = "completed", ["conclusion"] = "success" };
        return Tick();
    }

    [Fact]
    public void PlanningAndImplementationGoOn()
    {
        Add("a");
        ToPlanReview("p", 3);
        Gh.AddLabel(3, "plan-approved");
        RedTick();
        Tick();
        Assert.Equal("planning", State("a"));
        Assert.Equal("in_progress", State("p"));
        var worker = Claude.Launched.First(x => JsonRead.Str(x["agent"]) == "aiflow:worker");
        Assert.Contains("The CI of the base branch master is red now", JsonRead.Str(worker["prompt"])); // not to fix it
        Assert.Contains(Url, JsonRead.Str(worker["prompt"]));
        var planner = Claude.Launched.First(x => JsonRead.Str(x["name"]) == "planner: a");
        Assert.DoesNotContain("is red now", JsonRead.Str(planner["prompt"]));
    }

    [Fact]
    public void ReadyPrWaitsForTheGreenBranch()
    {
        ToReady("a", 5);
        RedTick();
        Tick();
        Assert.Equal("ready", State("a"));
        Assert.Empty(Spawned);
        Assert.Equal("ревью начнётся, когда базовая ветка позеленеет", JsonRead.Str(Row("a")["activity"]));
        GreenTick();
        Assert.Equal("in_review", State("a"));
    }

    [Fact]
    public void QueueIsNotCalledPaused()
    {
        var events = RedTick();
        var text = Texts(events, "paused")[0];
        Assert.Contains(Url, text);
        Assert.Contains("Задачи планируются и пишутся как обычно", text);
        Assert.Contains("продолжатся сами", text);
        var state = PanelState();
        Assert.Null(state["paused"]); // the icon, the status line and the chat say "pause" by it
        var hold = (JsonObject)state["review_hold"]!;
        Assert.Equal(["integration_red"], ((JsonArray)hold["reasons"]!).Select(x => JsonRead.Str(x)));
        Assert.Equal(Url, JsonRead.Str(hold["url"]));
        Assert.Contains("почините ветку", JsonRead.Str(hold["lifts"])); // aiflow does not fix it in these tests (base_fix: off)
        Assert.Null(PanelState([])["paused"]);
        GreenTick();
        Assert.Null(PanelState()["review_hold"]);
    }

    [Fact]
    public void ManualPauseOnTopIsAPause()
    {
        RedTick();
        Store.Command(new JsonObject { ["cmd"] = "pause" });
        Tick();
        var state = PanelState();
        Assert.Equal(["manual"], ((JsonArray)state["paused"]!["reasons"]!).Select(x => JsonRead.Str(x)));
        Assert.Equal(["integration_red"], ((JsonArray)state["review_hold"]!["reasons"]!).Select(x => JsonRead.Str(x)));
    }

    [Fact]
    public void ResumePressedWithOnlyTheRedBranchSaysNothingFalse()
    {
        RedTick();
        Store.Command(new JsonObject { ["cmd"] = "resume" });
        Assert.DoesNotContain("pause_kept", Kinds(Tick())); // the queue works anyway
    }
}

/// <summary>
/// The base branch turned red after a merge: aiflow reruns the failed jobs, and when they fail again it adds a fix
/// task, which goes through the pause.
/// </summary>
public sealed class BaseFixTests : BaseCase
{
    public BaseFixTests() => SetConfig(new JsonObject { ["base_fix"] = "auto" });

    [Fact]
    public void FailedJobsAreRunAgainFirst()
    {
        Red();
        var events = Tick();
        Assert.Equal(["integration_red"], Pauses());
        Assert.Equal([7L], Gh.Reruns);
        Assert.Contains("base_fix", Kinds(events));
        Assert.Equal(1, JsonRead.Int(Fix()["reruns"]));
        Assert.False(Fix().ContainsKey("task"));
        Tick(); // GitHub still shows the former, failed attempt: no rerun again and no task
        Assert.Equal([7L], Gh.Reruns);
        Assert.Empty(TaskIds());
    }

    [Fact]
    public void GreenRerunResumesTheQueueWithoutATask()
    {
        Red();
        Add("a");
        Tick();
        Gh.PushRun = new JsonObject { ["status"] = "in_progress" };
        Tick();
        Assert.Equal(["integration_red"], Pauses());
        Gh.PushRun = new JsonObject { ["status"] = "completed", ["conclusion"] = "success", ["headSha"] = Sha, ["attempt"] = 2 };
        Tick();
        Assert.Empty(Pauses());
        Assert.Empty(Fix());
        Assert.Equal(["a"], TaskIds());
        Assert.Equal("planning", State("a"));
    }

    [Fact]
    public void SecondFailureGivesATaskThatTheRedBranchDoesNotHold()
    {
        Add("m1", new JsonObject { ["state"] = "merged", ["pr"] = 11, ["title"] = "UI kit", ["state_at"] = Ago(20), ["cleaned"] = true });
        Add("a");
        Red();
        Tick();
        Red(attempt: 2);
        var events = Tick();
        const string tid = "fix-base-abc1234";
        Assert.Equal(tid, JsonRead.Str(Fix()["task"]));
        var t = Task(tid);
        Assert.True(JsonRead.Truthy(t["base_fix"]) && JsonRead.Truthy(t["direct"]));
        Assert.Equal("complex", JsonRead.Str(t["complexity"]));
        foreach (var part in new[] { RunUrl, Sha, "FAIL Tests.Login_is_limited", "m1: UI kit, PR #11", "gh run view 7 --log-failed", "failed again" })
        {
            Assert.Contains(part, JsonRead.Str(t["text"]));
        }

        Assert.Contains(tid, Joined(events, "base_fix"));

        // the worker started at once, without a plan; a usual task goes too: the red branch holds only the review
        Assert.Equal(["integration_red"], Pauses());
        Assert.Equal("in_progress", JsonRead.Str(t["state"]));
        var fixer = Claude.Launched.First(x => JsonRead.Str(x["name"]) == $"worker: {tid}");
        Assert.DoesNotContain("Another task corrects it", JsonRead.Str(fixer["prompt"])); // this is that task
        Assert.Equal("planning", State("a"));
        Tick();
        Assert.Single(BaseFixTasks()); // one build, one task
        Assert.Equal([7L], Gh.Reruns);
    }

    [Fact]
    public void OfflineRunnersHoldReviewAndMergeUntilOneIsBack()
    {
        // it happened: the runners fell twice in a night, PR builds stood an hour in the GitHub queue, and the reviews
        // waited for CI until the timeout and went to a human
        Gh.RunnerState = (0, ["home-server-2", "home-server-4"]);
        Add("a");
        Tick();
        Assert.DoesNotContain("runners_offline", Pauses()); // a minute offline is no reason
        ToQueue(q => q["runners_offline_since"] = Ago(Dispatcher.RunnersOfflineMinutes + 1));
        var events = Tick();
        Assert.Contains("runners_offline", Pauses());
        Assert.Contains("home-server-2", Joined(events));
        Assert.Equal("planning", State("a")); // planning goes on
        var hold = ViewState.ReviewHoldState(Store.Queue(), [], new Dictionary<string, JsonObject>())!;
        Assert.Equal("все раннеры CI офлайн", JsonRead.Str(hold["title"]));
        Assert.Contains("runners_offline", TaskStates.BlockingPauses((JsonObject)Store.Queue()["pauses"]!, new JsonObject { ["id"] = "a" }));
        Gh.RunnerState = (1, ["home-server-4"]);
        Tick();
        Assert.DoesNotContain("runners_offline", Pauses());
    }

    [Fact]
    public void OfflineRunnersAreNotCalledARedBranch()
    {
        ToReady("a", 5);
        Gh.RunnerState = (0, ["home-server-1"]);
        ToQueue(q => q["runners_offline_since"] = Ago(Dispatcher.RunnersOfflineMinutes + 1));
        Tick();
        Assert.Equal(["runners_offline"], Pauses());
        Assert.Equal("ready", State("a"));
        Assert.Equal("ревью ждёт: все раннеры CI офлайн", JsonRead.Str(Row("a")["activity"]));

        Store.Command(new JsonObject { ["cmd"] = "pause" });
        Tick();
        Store.Command(new JsonObject { ["cmd"] = "resume" });
        var text = Texts(Tick(), "unpaused")[0];
        Assert.Contains("ревью и мерж ждут: все раннеры CI офлайн", text);
        Assert.DoesNotContain("красная", text);
    }

    [Fact]
    public void RunnerThatDropsOutForAMinuteDoesNotPauseTheQueue()
    {
        // it happened: the only runner vanished for GitHub for a minute or two at the start of the builds after a
        // merge, and the queue stood on the pause "all CI runners are offline", which lifted itself a minute later
        Gh.RunnerState = (0, ["home-server-1"]);
        Tick();
        Gh.RunnerState = (1, []);
        Tick(); // the runner is back: read at once, not after RunnersCheckMinutes
        var q = Store.Queue();
        Assert.DoesNotContain("runners_offline", Pauses());
        Assert.False(q.ContainsKey("runners_offline_since"));
        ToQueue(x => x["runners_checked_at"] = Ago(Dispatcher.RunnersCheckMinutes + 1));
        Gh.RunnerState = (0, ["home-server-1"]);
        Tick(); // gone again: the count starts from zero, not from the first time
        Assert.DoesNotContain("runners_offline", Pauses());
    }

    [Fact]
    public void RunnerFailureIsRerunEveryFewMinutesAndGetsNoFixTask()
    {
        // it happened: the network of the runner server went down, a job failed with no step and no log, and the
        // queue added a task to fix the code
        Gh.Infra = "задания analysis упали без единого упавшего шага на раннере home-server-1";
        Red();
        var events = Tick();
        Assert.Equal([7L], Gh.Reruns);
        Assert.Contains("home-server-1", Joined(events, "base_fix"));
        Red(attempt: 2);
        Tick(); // failed the same way again: no task, and a rerun at most every BaseInfraRerunWait minutes
        Assert.Equal([7L], Gh.Reruns);
        Assert.Empty(TaskIds());
        Assert.Contains("home-server-1", ViewState.BaseFixNote(Store.Queue(), new JsonObject { ["base_fix"] = "auto" },
            new Dictionary<string, JsonObject>()));
        ToQueue(q => q["base_fix"]!["rerun_at"] = Ago(Dispatcher.BaseInfraRerunWait + 1));
        Tick();
        Assert.Equal([7L, 7L], Gh.Reruns);
        Gh.Infra = null; // the runner is back, and now the code failed: the usual way, a rerun, then a task
        Red(attempt: 3);
        Tick();
        Assert.Equal([7L, 7L, 7L], Gh.Reruns);
        Red(attempt: 4);
        Tick();
        Assert.NotEmpty(BaseFixTasks());
    }

    private void NoRunner(int reruns = 0)
    {
        Gh.Infra = "задания analysis упали без единого упавшего шага на раннере home-server-1";
        Gh.InfraNames = ["analysis"];
        for (var i = 0; i < reruns; i++)
        {
            CiInfraRecord.Bump(Store.Root, ["analysis"], "https://example.test/runs/1");
        }
    }

    [Fact]
    public void RunnerRerunsAreCountedForTheWholeProject()
    {
        NoRunner();
        Red();
        Tick();
        Assert.Equal(["integration_red"], Pauses()); // under the limit: as before
        Assert.Equal([7L], Gh.Reruns);
        Assert.Equal(1, JsonRead.Int(CiInfraRecord.Read(Store.Root)["analysis"]?["n"]));
    }

    [Fact]
    public void JobWithoutARunnerStopsAtTheLimitAndTheHumanIsToldOnce()
    {
        // so it was: a job without a runner was rerun for hours, and each merge gave a new commit and a new pause
        NoRunner(CiInfraRecord.Limit);
        Red();
        var events = Tick();
        Assert.Empty(Pauses());
        Assert.Empty(Gh.Reruns);
        var told = Joined(events, "ci_no_runner");
        Assert.Single(events, e => JsonRead.Str(e["kind"]) == "ci_no_runner");
        Assert.Contains("analysis", told);
        Assert.Contains(RunUrl, told);
        Assert.DoesNotContain("base_red", Kinds(events));
        Assert.Empty(TaskIds());
        Red(sha: "fed9876cba5432"); // the next merge
        events = Tick();
        Assert.Empty(Pauses());
        Assert.Empty(Gh.Reruns);
        Assert.DoesNotContain("ci_no_runner", Kinds(events));
    }

    [Fact]
    public void PauseOfTheBuildIsLiftedWhenTheLimitIsReached()
    {
        NoRunner();
        Red();
        Tick();
        Assert.Equal(["integration_red"], Pauses());
        for (var i = 0; i < CiInfraRecord.Limit - 1; i++)
        {
            CiInfraRecord.Bump(Store.Root, ["analysis"], "https://example.test/runs/1"); // more reruns, from PR reviews
        }

        Red(attempt: 2);
        var events = Tick();
        Assert.Empty(Pauses());
        Assert.Contains("unpaused", Kinds(events));
        Assert.Contains("ci_no_runner", Kinds(events));
        Assert.Equal([7L], Gh.Reruns);
    }

    [Fact]
    public void UserAskedFixTaskWinsOverTheLimit()
    {
        NoRunner(CiInfraRecord.Limit);
        Red();
        Tick();
        ToQueue(q => q["base_fix"]!["wanted"] = true);
        Tick();
        Assert.NotEmpty(BaseFixTasks());
    }

    [Fact]
    public void GreenBuildClearsTheRunnerRecord()
    {
        NoRunner(2);
        Gh.PushRun = new JsonObject { ["status"] = "completed", ["conclusion"] = "success", ["headSha"] = Sha, ["attempt"] = 1 };
        Tick();
        Assert.Empty(CiInfraRecord.Read(Store.Root));
    }

    [Fact]
    public void CancelledFixTaskIsNotQueuedAgainButARunnerFailureIsStillRerun()
    {
        Red();
        Tick();
        Red(attempt: 2);
        Tick();
        var tid = JsonRead.Str(Fix()["task"]);
        Patch(tid, new JsonObject { ["state"] = "cancelled" }); // the user cancelled it: a runner failed, not the code
        ToQueue(q => q["base_fix"]!["rerun_at"] = Ago(Dispatcher.BaseInfraRerunWait + 1));
        Gh.Infra = "задания analysis упали без единого упавшего шага";
        Red(attempt: 3);
        Tick();
        Assert.Equal([7L, 7L], Gh.Reruns);
        Assert.Single(BaseFixTasks());
        Gh.Infra = null;
        Red(attempt: 4);
        Tick();
        Assert.Single(BaseFixTasks()); // no second one
    }

    private void Network()
    {
        Gh.Infra = "задания install-linux упали из-за сети GitHub («Failed to connect to github.com port 443») — сбой не кода";
        Gh.InfraKind = "network";
        Gh.InfraNames = ["install-linux"];
    }

    [Fact]
    public void NetworkFailureIsRerunEveryIntervalWithoutALimitAndWithoutAskingOrATask()
    {
        Network();
        for (var i = 0; i < CiInfraRecord.Limit; i++)
        {
            CiInfraRecord.Bump(Store.Root, ["install-linux"], "https://example.test/runs/1");
        }

        Red();
        var events = Tick();
        Assert.Equal([7L], Gh.Reruns);
        Assert.Equal(["integration_red"], Pauses());
        Assert.Empty(TaskIds());
        Assert.DoesNotContain("base_red", Kinds(events));
        Assert.DoesNotContain("ci_no_runner", Kinds(events));
        Assert.Contains("GitHub", Joined(events, "paused"));
        Assert.DoesNotContain("спрошу", Joined(events, "paused"), StringComparison.Ordinal);
        Assert.Contains("30", Joined(events, "base_fix"));
        Assert.Equal(RunUrl, JsonRead.Str(((JsonObject)Store.Queue()["pauses"]!["integration_red"]!)["note"]));

        for (var n = 2; n <= 6; n++)
        {
            Red(attempt: n - 1);
            Tick(); // too early: nothing
            Assert.Equal(n - 1, Gh.Reruns.Count);
            ToQueue(q => q["base_fix"]!["rerun_at"] = Ago(31));
            Tick();
            Assert.Equal(n, Gh.Reruns.Count);
        }

        Assert.Equal(6, JsonRead.Int(Fix()["infra_reruns"]));
        Assert.Empty(TaskIds());
        Assert.Equal(CiInfraRecord.Limit, JsonRead.Int(CiInfraRecord.Read(Store.Root)["install-linux"]?["n"])); // not bumped
        Assert.Equal(["integration_red"], Pauses());

        Gh.PushRun = new JsonObject { ["status"] = "completed", ["conclusion"] = "success", ["headSha"] = Sha, ["attempt"] = 7 };
        Tick();
        Assert.Empty(Pauses());
    }

    [Fact]
    public void RecordOfAnEarlierVersionIsClassifiedAgain()
    {
        Red();
        Tick(); // the code failed: a rerun
        ToQueue(q =>
        {
            var fix = (JsonObject)q["base_fix"]!;
            fix.Remove("infra_kind"); // as the earlier version left it: the same attempt, already read
            fix["asked"] = Ago(1);
            fix["rerun_at"] = Ago(31);
        });
        Network();
        Tick(); // the same attempt: only the missing infra_kind makes it read again
        Assert.Equal("network", JsonRead.Str(Fix()["infra_kind"]));
        Assert.Empty(TaskIds());
        Assert.Equal(2, Gh.Reruns.Count);
    }

    [Fact]
    public void PanelShowsTheNetworkLoopWithCountAndNextTime()
    {
        Network();
        Red();
        Tick();
        var note = ViewState.BaseFixNote(Store.Queue(), new JsonObject { ["base_fix"] = "ask" }, new Dictionary<string, JsonObject>());
        Assert.Contains("GitHub", note, StringComparison.Ordinal);
        Assert.DoesNotContain("раннер", note, StringComparison.Ordinal);
        Assert.Contains("1", note, StringComparison.Ordinal);
    }

    [Fact]
    public void TaskTheUserGaveToFixTheBaseIsUsedInsteadOfANewOne()
    {
        // it happened: "fix the CI" came 17 seconds before fix-base-<sha>, and two sessions fixed the same thing
        Add("fix-ci");
        Patch("fix-ci", new JsonObject { ["base_fix"] = true });
        Red();
        Tick();
        Red(attempt: 2);
        var events = Tick();
        Assert.Equal("fix-ci", JsonRead.Str(Fix()["task"]));
        Assert.Null(Store.Task("fix-base-abc1234"));
        Assert.Contains("fix-ci", Joined(events, "base_fix"));
        Tick();
        Assert.Equal(["fix-ci"], BaseFixTasks());
    }

    [Fact]
    public void NoRerunsMeansATaskAtOnce()
    {
        Config(new JsonObject { ["base_fix"] = "auto", ["base_fix_reruns"] = 0 });
        Red();
        Tick();
        Assert.Empty(Gh.Reruns);
        Assert.Equal("fix-base-abc1234", JsonRead.Str(Fix()["task"]));
        Assert.DoesNotContain("failed again", JsonRead.Str(Task("fix-base-abc1234")["text"]));
    }

    [Fact]
    public void RerunThatGithubRefusedGivesATask()
    {
        Gh.RerunOk = false;
        Red();
        Tick();
        Assert.Equal("fix-base-abc1234", JsonRead.Str(Fix()["task"]));
    }

    [Fact]
    public void RerunThatNeverStartedGivesATaskAfterTheWait()
    {
        Red();
        Tick();
        ToQueue(q => q["base_fix"]!["rerun_at"] = Ago(Dispatcher.BaseRerunWait + 1));
        Tick();
        Assert.Equal([7L], Gh.Reruns);
        Assert.Equal("fix-base-abc1234", JsonRead.Str(Fix()["task"]));
    }

    [Fact]
    public void AnotherRedCommitStartsOver()
    {
        Red();
        Tick();
        var next = Gh.PushRun!.DeepClone().AsObject();
        next["headSha"] = "fff0000aaa";
        next["databaseId"] = 8;
        next["url"] = "https://example.test/runs/8";
        Gh.PushRun = next;
        Tick();
        Assert.Equal([7L, 8L], Gh.Reruns);
        Assert.Equal("fff0000aaa", JsonRead.Str(Fix()["sha"]));
    }

    [Fact]
    public void PrOfTheFixIsReviewedThroughThePause()
    {
        ToReady("fix-base-abc1234", 5);
        Patch("fix-base-abc1234", new JsonObject { ["base_fix"] = true, ["direct"] = true });
        ToReady("b", 6);
        ToQueue(q =>
        {
            var pauses = q["pauses"] as JsonObject ?? [];
            pauses["integration_red"] = new JsonObject { ["at"] = Time.Iso(), ["until"] = null, ["note"] = "" };
            q["pauses"] = pauses;
            q["base_fix"] = new JsonObject { ["sha"] = Sha, ["reruns"] = 1, ["task"] = "fix-base-abc1234" };
        });
        Red(attempt: 2);
        Tick();
        Assert.Equal("in_review", State("fix-base-abc1234"));
        Assert.Equal("ready", State("b"));
    }

    [Fact]
    public void OnlyTheRedBranchPauseLetsTheFixThrough()
    {
        var fix = new JsonObject { ["base_fix"] = true };
        var usual = new JsonObject { ["id"] = "a" };
        Assert.Empty(TaskStates.BlockingPauses(new JsonObject { ["integration_red"] = new JsonObject() }, fix));
        Assert.Equal(["manual"], TaskStates.BlockingPauses(
            new JsonObject { ["integration_red"] = new JsonObject(), ["manual"] = new JsonObject() }, fix));
        Assert.Equal(["integration_red"], TaskStates.BlockingPauses(new JsonObject { ["integration_red"] = new JsonObject() }, usual));
        Assert.Equal(["integration_red"], TaskStates.BlockingPauses(new JsonObject { ["integration_red"] = new JsonObject() }, null));
        Assert.Empty(TaskStates.BlockingPauses(null, fix));
    }

    [Fact]
    public void ManualPauseStopsTheFixToo()
    {
        Store.Command(new JsonObject { ["cmd"] = "pause" });
        Config(new JsonObject { ["base_fix"] = "auto", ["base_fix_reruns"] = 0 });
        Red();
        Tick();
        Assert.Equal("new", State("fix-base-abc1234"));
    }

    [Fact]
    public void PanelSaysWhatAiflowDoes()
    {
        string Note() => JsonRead.Str(Hold()!["lifts"]);

        Red();
        var events = Tick();
        Assert.Contains("перезапустил упавшие задания", Note());
        Assert.Contains("упал тест Tests.Login_is_limited", Note()); // what failed, not only "the branch is red"
        Assert.True(JsonRead.Truthy(Hold()!["rerun"]));
        Assert.Contains("упал тест Tests.Login_is_limited", Joined(events, "base_fix"));
        Red(attempt: 2);
        Tick();
        Assert.Contains("чинит задача fix-base-abc1234", Note());
        Assert.False(JsonRead.Truthy(Hold()!["rerun"])); // the rerun is over: the branch is red
        Patch("fix-base-abc1234", new JsonObject { ["state"] = "needs_human" });
        Assert.Contains("ей нужны вы", Note());
        Patch("fix-base-abc1234", new JsonObject { ["state"] = "cancelled" });
        Assert.Contains("решите: поставить задачу на починку или продолжить ревью и мерж", Note()); // the user chooses
        Assert.True(JsonRead.Truthy(Hold()!["can_fix"]));
    }

    [Fact]
    public void OffMeansOnlyThePause()
    {
        Config(new JsonObject { ["base_fix"] = "off" });
        Red();
        var events = Tick();
        Assert.Equal(["integration_red"], Pauses());
        Assert.Empty(Gh.Reruns);
        Assert.Empty(Fix());
        Assert.Empty(Store.Tasks());
        Assert.DoesNotContain("Чиню сам", Texts(events, "paused")[0]);
    }
}

/// <summary>With <c>base_fix</c> "ask" the queue asks the user and adds no task itself.</summary>
public sealed class RedBaseAsksTheUserTests : BaseCase
{
    public RedBaseAsksTheUserTests() => SetConfig(new JsonObject { ["base_fix"] = "ask" });

    /// <summary>Two builds in a row failed: the rerun did not help, the queue asked the user.</summary>
    private List<JsonObject> Asked()
    {
        Red();
        Tick();
        Red(attempt: 2);
        return Tick();
    }

    [Fact]
    public void DefaultIsToAsk()
    {
        Assert.Equal("ask", JsonRead.Str(Settings.DefaultConfig()["base_fix"]));
        Assert.Equal(["ask", "auto", "off", "off", "off", "ask"],
            new JsonNode?[] { "ask", "auto", "off", "", null, "yes" }.Select(v => TaskStates.BaseFixMode(new JsonObject { ["base_fix"] = v })));
    }

    [Fact]
    public void FormerDefaultIsToldOnce()
    {
        Assert.Contains("ask", JsonRead.Str(Settings.StaleSettings(new JsonObject { ["base_fix"] = "auto" })["base_fix"]));
        Assert.False(Settings.StaleSettings(new JsonObject { ["base_fix"] = "ask" }).ContainsKey("base_fix"));
    }

    [Fact]
    public void NetworkFailureIsNotAskedAboutWhenTheModeIsAsk()
    {
        Gh.Infra = "задания install-linux упали из-за сети GitHub («Failed to connect to github.com port 443») — сбой не кода";
        Gh.InfraKind = "network";
        Gh.InfraNames = ["install-linux"];
        Red();
        var events = Tick();
        Red(attempt: 2);
        events = [.. events, .. Tick()];
        ToQueue(q => q["base_fix"]!["rerun_at"] = Ago(31));
        events = [.. events, .. Tick()];
        Assert.Empty(TaskIds());
        Assert.DoesNotContain("base_red", Kinds(events));
        Assert.Contains("GitHub", Joined(events, "paused"));
        Assert.DoesNotContain("спрошу", Joined(events, "paused"), StringComparison.Ordinal);
        Assert.False(Fix().ContainsKey("asked"));
        Assert.False(JsonRead.Truthy(Hold()!["ask"]));
    }

    [Fact]
    public void FailedJobsAreRunAgainAndThenTheUserIsAsked()
    {
        Red();
        var events = Tick();
        Assert.Equal([7L], Gh.Reruns);
        Assert.Contains("спрошу вас", Joined(events));
        Assert.False(JsonRead.Truthy(Hold()!["ask"]));
        Red(attempt: 2);
        events = Tick();
        Assert.Empty(TaskIds()); // no task: the user decides
        var ask = Assert.Single(Texts(events, "base_red"));
        foreach (var part in new[] { "aiflow fix-base", "aiflow resume --red", RunUrl, "после перезапуска" })
        {
            Assert.Contains(part, ask);
        }

        var hold = Hold()!;
        Assert.True(JsonRead.Truthy(hold["ask"]) && JsonRead.Truthy(hold["can_fix"]));
        Assert.False(JsonRead.Truthy(hold["rerun"]));
        Assert.Contains("решите", JsonRead.Str(hold["lifts"]));
        Assert.DoesNotContain("base_red", Kinds(Tick())); // the question is asked once
    }

    [Fact]
    public void UserAsksForTheFixTask()
    {
        Asked();
        Store.Command(new JsonObject { ["cmd"] = "fix_base" });
        Tick();
        const string tid = "fix-base-abc1234";
        Assert.Equal(tid, JsonRead.Str(Fix()["task"]));
        Assert.False(Fix().ContainsKey("wanted"));
        Assert.True(JsonRead.Truthy(Task(tid)["base_fix"]));
        var hold = Hold()!;
        Assert.False(JsonRead.Truthy(hold["ask"]) || JsonRead.Truthy(hold["can_fix"]));
        Assert.Contains(tid, JsonRead.Str(hold["lifts"]));
    }

    [Fact]
    public void UserContinuesReviewAndMergeOnTheRedBranch()
    {
        ToReady("a", 5);
        Asked();
        Assert.Equal("ready", State("a"));
        Store.Command(new JsonObject { ["cmd"] = "accept_red" });
        var events = Tick();
        Assert.Empty(Pauses());
        Assert.Contains("продолжены вручную", Joined(events, "unpaused"));
        Assert.Null(Hold());
        Tick(); // the same build is still red: the pause does not come back, the review goes
        Assert.Empty(Pauses());
        Assert.Equal("in_review", State("a"));
    }

    [Fact]
    public void NextRedCommitBringsThePauseBack()
    {
        Asked();
        Store.Command(new JsonObject { ["cmd"] = "accept_red" });
        Tick();
        Red(sha: "fff0000aaa1111");
        Tick();
        Assert.Equal(["integration_red"], Pauses());
        Assert.False(Store.Queue().ContainsKey("base_red_ok"));
    }

    [Fact]
    public void GreenBranchForgetsTheDecision()
    {
        Asked();
        Store.Command(new JsonObject { ["cmd"] = "accept_red" });
        Tick();
        Gh.PushRun = new JsonObject { ["status"] = "completed", ["conclusion"] = "success", ["headSha"] = "fff0000aaa1111" };
        Tick();
        var q = Store.Queue();
        foreach (var key in new[] { "base_fix", "base_red", "base_red_ok" })
        {
            Assert.False(q.ContainsKey(key), key);
        }
    }

    [Fact]
    public void DecisionMadeOnAQueueOfAnEarlierVersion()
    {
        // it happened: the pause was written by a version that did not keep the red commit; "continue" must work at once
        ToQueue(q => q["pauses"] = new JsonObject
        {
            ["integration_red"] = new JsonObject { ["at"] = Time.Iso(), ["until"] = null, ["note"] = RunUrl },
        });
        Red(attempt: 3);
        Store.Command(new JsonObject { ["cmd"] = "accept_red" });
        Tick();
        Assert.Empty(Pauses());
        Tick();
        Assert.Empty(Pauses());
    }

    [Fact]
    public void CancelledFixTaskLeavesTheChoiceToTheUser()
    {
        // it happened: the fix task was cancelled, since the PR of another task already fixed the branch, and the
        // review of that PR waited for a green branch: the queue stood with no way out
        Asked();
        Store.Command(new JsonObject { ["cmd"] = "fix_base" });
        Tick();
        const string tid = "fix-base-abc1234";
        Patch(tid, new JsonObject { ["state"] = "cancelled" });
        Tick();
        var hold = Hold()!;
        Assert.True(JsonRead.Truthy(hold["can_fix"]));
        Assert.Contains("решите", JsonRead.Str(hold["lifts"]));
        Store.Command(new JsonObject { ["cmd"] = "fix_base" });
        Tick();
        Assert.Equal(tid + "-2", JsonRead.Str(Fix()["task"])); // a new task, not the cancelled one
        Assert.Equal("in_progress", State(tid + "-2"));
    }

    [Fact]
    public void SecondFixTaskIsNotAddedWhileOneWorks()
    {
        Asked();
        Store.Command(new JsonObject { ["cmd"] = "fix_base" });
        Tick();
        Store.Command(new JsonObject { ["cmd"] = "fix_base" });
        var events = Tick();
        Assert.Contains("уже чинит задача fix-base-abc1234", Joined(events));
        Assert.Single(BaseFixTasks());
    }

    [Fact]
    public void CommandsWithoutARedBranchDoNothing()
    {
        Store.Command(new JsonObject { ["cmd"] = "accept_red" });
        Store.Command(new JsonObject { ["cmd"] = "fix_base" });
        var events = Tick();
        Assert.Equal(2, Kinds(events).Count(k => k == "pause_kept"));
        Assert.Empty(Store.Tasks());
    }

    [Fact]
    public void FixTaskCanBeAskedForWhenBaseFixIsOff()
    {
        Config(new JsonObject { ["base_fix"] = "off" });
        Red();
        Tick();
        Assert.Empty(Gh.Reruns);
        Assert.True(JsonRead.Truthy(Hold()!["can_fix"]));
        Store.Command(new JsonObject { ["cmd"] = "fix_base" });
        Tick(); // the command wrote the wish; the check of the same pass reads the build
        Assert.Equal("fix-base-abc1234", JsonRead.AsString(Fix()["task"]));
    }
}

/// <summary>The texts of the repair in English.</summary>
public sealed class EnglishBaseFixTests : BaseCase
{
    public EnglishBaseFixTests()
    {
        Environment.SetEnvironmentVariable("AIFLOW_LANG", "en");
        Lang.Forget();
        SetConfig(new JsonObject { ["base_fix"] = "auto" });
    }

    [Fact]
    public void RedBaseBranchIsRerunThenGetsATask()
    {
        Red();
        var events = Tick();
        var paused = Assert.Single(Texts(events, "paused"));
        Assert.StartsWith("the branch master turned red after a merge: https://example.test/runs/7.", paused);
        Assert.Contains("I fix it myself", paused);
        var rerun = Assert.Single(Texts(events, "base_fix"));
        Assert.StartsWith("branch master: the build failed", rerun);
        Assert.Contains("reran the failed jobs https://example.test/runs/7", rerun);
        Red(attempt: 2);
        events = Tick();
        var task = Assert.Single(Texts(events, "base_fix"));
        Assert.Equal("fix-base-abc1234: branch master is red after the build rerun too — added a task to "
            + "fix it. Build: https://example.test/runs/7", task);
        Assert.Equal("Fix master: CI red on abc1234", JsonRead.Str(Task("fix-base-abc1234")["title"]));
        Gh.PushRun = new JsonObject { ["status"] = "completed", ["conclusion"] = "success", ["headSha"] = Sha, ["attempt"] = 3 };
        events = Tick();
        Assert.Equal(["the branch master is green again: review and merge continue"], Texts(events, "unpaused"));
    }
}
