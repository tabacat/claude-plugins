using System.Text.Json.Nodes;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>
/// <c>ReviewQueue</c> of <c>test_dispatcher.py</c>: the order and the limit of the reviews, shared files, the hold. The
/// panel halves (build_state: <c>activity</c>, <c>hold</c>) → dotnet-view-state; the resume through the panel actions
/// (<c>Actions.hold</c>) → dotnet-service.
/// </summary>
public sealed class ReviewQueueTests : ProjectCase
{
    private List<string> InReview() =>
        [.. Store.Tasks().Where(t => JsonRead.Str(t["state"]) == "in_review").Select(t => JsonRead.Str(t["id"])).Order(StringComparer.Ordinal)];

    private void Hold(string tid, string? reason = null)
    {
        var cmd = new JsonObject { ["cmd"] = "hold", ["id"] = tid };
        if (reason is not null)
        {
            cmd["reason"] = reason;
        }

        Store.Command(cmd);
    }

    [Fact]
    public void DisjointPrsAreReviewedTogether()
    {
        ToReady("a", 1, files: ["src/a.py"], readyMinutesAgo: 3);
        ToReady("b", 2, files: ["src/b.py"], readyMinutesAgo: 2);
        Tick();
        Assert.Equal(["a", "b"], InReview());
        Assert.Equal(["a", "b"], ReviewLocks);
    }

    [Fact]
    public void PrsWithSharedFilesAreReviewedTogether()
    {
        // a PR waited for another PR with shared files through three review rounds, and then merged the base anyway
        ToReady("a", 1, files: ["src/a.py", "src/shared.py"], readyMinutesAgo: 3);
        ToReady("b", 2, files: ["src/shared.py"], readyMinutesAgo: 2);
        Tick();
        Assert.Equal(["a", "b"], InReview());
        Assert.False(Task("b").ContainsKey("review_wait"));
    }

    [Fact]
    public void SharedFilesDoNotLiftTheLimitOfReviews()
    {
        var n = 1;
        foreach (var tid in new[] { "a", "b", "c" })
        {
            ToReady(tid, n, files: ["src/shared.py"], readyMinutesAgo: 5 - n);
            n++;
        }

        Tick();
        Assert.Equal(["a", "b"], InReview()); // review_concurrency: 2
        Assert.Null(Task("c")["review_wait"]); // waits for room, not for the files of others
        Gh.Prs[1]["state"] = "MERGED";
        Tick();
        Assert.Equal(["b", "c"], InReview());
    }

    [Fact]
    public void UnknownFilesDoNotHoldAReview()
    {
        ToReady("a", 1, files: ["a.py"], readyMinutesAgo: 3);
        ToReady("b", 2, files: ["b.py"], readyMinutesAgo: 2);
        Gh.Files[2] = null;
        Tick();
        Assert.Equal(["a", "b"], InReview());
    }

    [Fact]
    public void OverlappingPrsGoOneByOne()
    {
        SetConfig(new JsonObject { ["review_shared_files"] = "in_turn" });
        ToReady("a", 1, files: ["src/a.py", "src/shared.py"], readyMinutesAgo: 3);
        ToReady("b", 2, files: ["src/shared.py"], readyMinutesAgo: 2);
        Tick();
        Assert.Equal(["a"], InReview());
        Gh.Prs[1]["state"] = "MERGED";
        Tick();
        Assert.Equal("merged", State("a"));
        Assert.Equal(["b"], InReview());
    }

    [Fact]
    public void UnknownFilesMeanOverlap()
    {
        SetConfig(new JsonObject { ["review_shared_files"] = "in_turn" });
        ToReady("a", 1, files: ["a.py"], readyMinutesAgo: 3);
        ToReady("b", 2, files: ["b.py"], readyMinutesAgo: 2);
        Gh.Files[2] = null;
        Tick();
        Assert.Equal(["a"], InReview());
    }

    [Fact]
    public void LimitOfOneKeepsStrictOrder()
    {
        Config(new JsonObject { ["review_concurrency"] = 1 });
        ToReady("a", 1, files: ["a.py"], readyMinutesAgo: 3);
        ToReady("b", 2, files: ["b.py"], readyMinutesAgo: 2);
        Tick();
        Assert.Equal(["a"], InReview());
    }

    [Fact]
    public void LaterPrDoesNotJumpOverAnEarlierOneItTouches()
    {
        Config(new JsonObject { ["review_concurrency"] = 3, ["review_shared_files"] = "in_turn" });
        ToReady("a", 1, files: ["a.py"], readyMinutesAgo: 5);
        ToReady("b", 2, files: ["a.py", "b.py"], readyMinutesAgo: 4); // waits for a
        ToReady("c", 3, files: ["b.py"], readyMinutesAgo: 3); // does not touch a, but touches b
        ToReady("d", 4, files: ["d.py"], readyMinutesAgo: 2);
        Tick();
        Assert.Equal(["a", "d"], InReview());
    }

    [Fact]
    public void SessionStillWorkingIsNotWoken()
    {
        ToReady("a", 1, files: ["a.py"]);
        Claude.Sessions[WorkerSid("a")]["state"] = "working";
        Tick();
        Assert.Equal("ready", State("a"));
        Assert.Empty(Claude.Resumed);
    }

    [Fact]
    public void PausedQueueTakesNothing()
    {
        ToReady("a", 1, files: ["a.py"]);
        Store.Command(new JsonObject { ["cmd"] = "pause" });
        Tick();
        Assert.Equal("ready", State("a"));
    }

    [Fact]
    public void HeldTaskIsNotMovedUntilResumed()
    {
        ToReady("a", 1, files: ["a.py"]);
        Hold("a", "из панели");
        var events = Tick();
        Assert.Equal("ready", State("a")); // the review did not start
        Assert.Contains("held", Kinds(events));
        Assert.True(JsonRead.Truthy(Task("a")["hold"]));
        Store.Command(new JsonObject { ["cmd"] = "unhold", ["id"] = "a" });
        Tick();
        Assert.Equal("in_review", State("a"));
        Assert.False(Task("a").ContainsKey("hold"));
    }

    [Fact]
    public void HoldTurnsAutoMergeOff()
    {
        ToReady("a", 1, files: ["a.py"]);
        Hold("a");
        Tick();
        Assert.Contains(Gh.Calls, c => c.SequenceEqual(["pr", "merge", "1", "--disable-auto"]));
    }

    [Fact]
    public void ReviewPostponedByATaskHoldIsNotedAsSuch()
    {
        ToReady("a", 1, files: ["a.py"]);
        Tick();
        Assert.Equal("in_review", State("a"));
        AiflowJson.Write(Path.Combine(Store.Runs, "a", "review.json"),
            new JsonObject { ["status"] = "paused", ["reasons"] = new JsonArray("task_hold") });
        Report("a", "worker", "paused", 1);
        Tick();
        Assert.Equal("ready", State("a"));
        Assert.Contains("задача была на паузе", JsonRead.Str(((JsonArray)Task("a")["history"]!)[^1]!["note"]));
    }

    [Fact]
    public void FailedDisableAutoIsLoggedAndHoldStillHolds()
    {
        ToReady("a", 1, files: ["a.py"]);
        Gh.CallRc = 1;
        Hold("a");
        Tick();
        Assert.True(JsonRead.Truthy(Task("a")["hold"]));
        var log = File.ReadAllText(Path.Combine(Store.Runs, "a", "log.jsonl"));
        Assert.Contains("disable_auto_failed", log);
        Assert.Contains("gh failed", log);
    }

    [Fact]
    public void HeldTaskWhosePrIsMergedBecomesMerged()
    {
        ToReady("a", 1, files: ["a.py"]);
        Tick();
        Assert.Equal("in_review", State("a"));
        Patch("a", new JsonObject
        {
            ["amendments"] = new JsonArray(new JsonObject
            {
                ["n"] = 1,
                ["at"] = Ago(0),
                ["text"] = "поправить шапку",
                ["source"] = "panel",
                ["author"] = null,
                ["delivered_at"] = null,
            }),
        });
        Hold("a");
        Tick();
        Assert.Equal("in_review", State("a"));
        Gh.Prs[1]["state"] = "MERGED";
        var events = Tick();
        Assert.Equal("merged", State("a"));
        Assert.Contains("merged", Kinds(events));
        Assert.Contains("поправить шапку", Assert.Single(Texts(events, "amend_lost")));
    }

    [Fact]
    public void HeldTaskWithAClosedPrStaysUntilResumed()
    {
        ToReady("a", 1, files: ["a.py"]);
        Tick();
        Hold("a");
        Tick();
        Gh.Prs[1]["state"] = "CLOSED";
        Tick();
        Assert.Equal("in_review", State("a"));
        Assert.True(JsonRead.Truthy(Task("a")["hold"]));
    }

    [Fact]
    public void ResumeOfAHeldTaskWithAMergedPrMakesItMerged()
    {
        // the command half of Python's Actions chain: the panel action "unhold" becomes this command
        ToReady("a", 1, files: ["a.py"]);
        Tick();
        Patch("a", new JsonObject { ["hold"] = new JsonObject { ["at"] = Ago(0) }, ["pr_state"] = "merged" });
        Gh.Prs[1]["state"] = "MERGED";
        Store.Command(new JsonObject { ["cmd"] = "unhold", ["id"] = "a" });
        Tick();
        Assert.Equal("merged", State("a"));
        Assert.False(Task("a").ContainsKey("hold"));
    }

    [Fact]
    public void HeldNewTaskStartsNoPlannerAndKeepsNoSlot()
    {
        Add("a");
        Hold("a");
        Tick();
        Assert.Equal("new", State("a"));
        Assert.Empty(Claude.Launched);
        Store.Command(new JsonObject { ["cmd"] = "unhold", ["id"] = "a" });
        Tick();
        Assert.Equal("planning", State("a"));
    }
}

/// <summary>
/// <c>InReview</c> of <c>test_dispatcher.py</c>: the review stage. The board step (<c>stage</c> of build_state) is
/// checked by its source, the field <c>awaiting_merge</c>; the activity texts (build_state) → dotnet-view-state.
/// </summary>
public sealed class InReviewTests : ProjectCase
{
    private void Start()
    {
        ToReady("a", 1, files: ["a.py"]);
        Tick();
        Assert.Equal("in_review", State("a"));
    }

    private const string NoCi = "за 10 мин после push на PR не появилось ни одной проверки CI";

    [Fact]
    public void MergedPrFinishesTheTask()
    {
        Start();
        Gh.Prs[1]["state"] = "MERGED";
        var events = Tick();
        Assert.Equal("merged", State("a"));
        Assert.Contains("merged", Kinds(events));
        Assert.Empty(ReviewLocks);
    }

    [Fact]
    public void ApprovedButNotMergedFreesTheQueue()
    {
        Start();
        ToReady("b", 2, files: ["a.py"]);
        Approve("a", 1);
        Claude.FinishTurn(WorkerSid("a"));
        Tick();
        Assert.Equal("in_review", State("a")); // waits for the merge
        Patch("a", new JsonObject { ["approved_at"] = Ago(61) });
        Tick();
        Assert.Equal("needs_human", State("a"));
        Assert.Contains("одобрен, но не смержен", JsonRead.Str(Task("a")["human_reason"]));
        Assert.Equal("in_review", State("b")); // the review queue went on
        Gh.Prs[1]["state"] = "MERGED";
        Tick();
        Assert.Equal("merged", State("a"));
    }

    [Fact]
    public void BoardStepFollowsTheApprovalTheCiAndTheHeadCommit()
    {
        bool AwaitingMerge() => JsonRead.Truthy(Task("a")["awaiting_merge"]);

        Start();
        Tick();
        Assert.False(AwaitingMerge());
        Approve("a", 1);
        Claude.FinishTurn(WorkerSid("a"));
        Tick();
        Assert.True(AwaitingMerge()); // approved, waits for the merge
        Gh.Prs[1]["statusCheckRollup"] = new JsonArray(new JsonObject { ["name"] = "build", ["conclusion"] = "FAILURE" });
        Tick();
        Assert.False(AwaitingMerge()); // CI failed after the approval: the worker corrects again
        Gh.Prs[1]["statusCheckRollup"] = new JsonArray();
        Gh.Prs[1]["headRefOid"] = "new-commit";
        Tick();
        Assert.False(AwaitingMerge()); // the reviewer did not approve the new commit yet
        Approve("a", 1, "new-commit");
        Tick();
        Assert.True(AwaitingMerge());
    }

    [Fact]
    public void FailedCiAfterApprovalWakesTheWorkerOnce()
    {
        Start();
        Approve("a", 1);
        Claude.FinishTurn(WorkerSid("a"));
        Gh.Prs[1]["statusCheckRollup"] = new JsonArray(new JsonObject { ["name"] = "build", ["conclusion"] = "FAILURE" });
        Tick();
        Tick();
        Assert.Single(Claude.Resumed, r => JsonRead.Str(r["prompt"]).Contains("CI checks failed", StringComparison.Ordinal));
    }

    [Fact]
    public void PausedReviewReturnsToTheQueue()
    {
        Start();
        Store.Command(new JsonObject { ["cmd"] = "pause" });
        Report("a", "worker", "paused", 1, summary: "очередь на паузе");
        Claude.FinishTurn(WorkerSid("a"));
        Tick();
        Assert.Equal("ready", State("a"));
        Assert.Empty(ReviewLocks);
        Store.Command(new JsonObject { ["cmd"] = "resume" });
        Tick();
        Assert.Equal("in_review", State("a"));
    }

    [Fact]
    public void CiFailedOnTheRunnerReturnsToTheQueueWithoutWakingTheWorker()
    {
        Start();
        Report("a", "worker", "ci_rerun", 1, summary: "CI упал не из-за кода: задания перезапущены");
        Claude.FinishTurn(WorkerSid("a"));
        var before = Claude.Resumed.Count;
        var events = Tick();
        Assert.Contains("retry", Kinds(events));
        Assert.Contains(State("a"), new[] { "ready", "in_review" }); // the PR is back in the review queue
        Assert.DoesNotContain(Claude.Resumed.Skip(before), r => JsonRead.Str(r["prompt"]).Contains("CI", StringComparison.Ordinal));
    }

    [Fact]
    public void CiChecksAreStoredWithTheSummaryAndKeptAfterTheReview()
    {
        ToReady("a", 1, files: ["a.py"]);
        Gh.Prs[1]["statusCheckRollup"] = new JsonArray(
            new JsonObject
            {
                ["name"] = "unit",
                ["conclusion"] = "FAILURE",
                ["status"] = "COMPLETED",
                ["startedAt"] = "2026-12-12T10:00:00Z",
                ["detailsUrl"] = "https://example.test/o/r/actions/runs/77/job/5",
                ["workflowName"] = "ci",
            },
            new JsonObject { ["context"] = "lint", ["state"] = "SUCCESS" });
        Tick();
        var t = Task("a");
        Assert.Equal((1L, 1L), (JsonRead.Int(t["ci"]!["failed"]), JsonRead.Int(t["ci"]!["passed"])));
        Assert.Equal("sha1", JsonRead.Str(t["ci_checks"]!["sha"]));
        Assert.Equal("https://example.test/o/r/pull/1/checks", JsonRead.Str(t["ci_checks"]!["url"]));
        Assert.Equal([("unit", "failure", (long?)77), ("lint", "success", null)],
            ((JsonArray)t["ci_checks"]!["jobs"]!).Select(j => (JsonRead.Str(j!["name"]), JsonRead.Str(j["status"]), JsonRead.Int(j["run_id"]))));
        // a pass without checks (gh answered empty) does not erase the last known jobs
        Gh.Prs[1]["statusCheckRollup"] = new JsonArray();
        Tick();
        Assert.Equal(["unit", "lint"], ((JsonArray)Task("a")["ci_checks"]!["jobs"]!).Select(j => JsonRead.Str(j!["name"])));
    }

    [Fact]
    public void TaskWithoutAnyChecksHasNoCiChecks()
    {
        ToReady("a", 1, files: ["a.py"]);
        Tick();
        Assert.False(Task("a").ContainsKey("ci_checks"));
    }

    [Fact]
    public void MissingCiGetsItsOwnAdvice()
    {
        Start();
        Report("a", "worker", "no_ci", 1, summary: NoCi);
        Tick();
        Assert.Equal("needs_human", State("a"));
        Assert.Contains("Actions", JsonRead.Str(Task("a")["human_action"]));
        Assert.DoesNotContain("opencode", JsonRead.Str(Task("a")["human_action"]));
    }

    [Fact]
    public void MissingCiInAGithubOutageWaitsAndThenRetries()
    {
        Start();
        Gh.OutageState = ["Actions", "Webhooks"];
        Report("a", "worker", "no_ci", 1, summary: NoCi);
        Tick();
        Assert.Equal("ready", State("a")); // not to a human: waits for the end of the outage
        Assert.Equal(["github_outage"], ((JsonObject)Store.Queue()["pauses"]!).Select(p => p.Key));
        Tick();
        Assert.Equal("ready", State("a")); // the review stands while GitHub is down
        var q = Store.Queue();
        q["github_checked_at"] = Ago(5);
        Store.SaveQueue(q);
        Gh.OutageState = [];
        Tick();
        Assert.Empty((JsonObject)Store.Queue()["pauses"]!);
    }

    [Fact]
    public void TaskThatWentToAHumanWithoutCiIsRetriedAfterTheOutage()
    {
        Start();
        Gh.OutageState = null; // the status cannot be read: to a human, as before
        Report("a", "worker", "no_ci", 1, summary: NoCi);
        Tick();
        Assert.Equal("needs_human", State("a"));
        var q = Store.Queue();
        ((JsonObject)q["pauses"]!)["github_outage"] = new JsonObject { ["at"] = Ago(10), ["until"] = null, ["note"] = "" };
        q["github_checked_at"] = Ago(5);
        Store.SaveQueue(q);
        Gh.OutageState = [];
        Tick();
        Assert.NotEqual("needs_human", State("a"));
    }

    [Fact]
    public void GithubStatusIsNotReadWithoutAReason()
    {
        Start();
        Tick();
        Assert.DoesNotContain(Gh.Calls, c => c.SequenceEqual(["outage"]));
    }

    [Fact]
    public void ReviewTurnWithoutResultIsRemindedFirst()
    {
        Start();
        Claude.FinishTurn(WorkerSid("a"), minutesAgo: 10);
        Age("a", 10);
        Tick();
        Assert.Equal("in_review", State("a"));
        Assert.Contains("aiflow review --pr 1", LastResumed);
    }

    [Fact]
    public void BusySessionWithoutProgressIsAStall()
    {
        // the session ended its turn and waits for a background command that hung: it counts as busy, the review stands
        Start();
        Assert.Equal("working", JsonRead.Str(Claude.Sessions[WorkerSid("a")]["state"]));
        Age("a", 90);
        Tick();
        Assert.Equal("in_review", State("a")); // the wait for CI and the reviewer can last that long
        Age("a", 106);
        ToReady("b", 2, files: ["a.py"]);
        Tick();
        Assert.Equal("needs_human", State("a"));
        Assert.Contains("не двигается", JsonRead.Str(Task("a")["human_reason"]));
        Assert.Contains("зависла", JsonRead.Str(Task("a")["human_action"]));
        Assert.Equal("in_review", State("b")); // the review queue is free again
    }

    [Fact]
    public void RecentTranscriptActivityIsNotAStall()
    {
        Start();
        Age("a", 300);
        Env.Transcript("uuid-w-a.jsonl", "{}\n", "p"); // the session just wrote to its transcript
        Tick();
        Assert.Equal("in_review", State("a"));
    }

    [Fact]
    public void AmendmentDropsTheStoredApproval()
    {
        Start();
        Claude.FinishTurn(WorkerSid("a"));
        var approved = Store.ApprovedPath("a");
        AiflowJson.Write(approved, new JsonObject { ["patch_id"] = "abc" });
        Store.Command(new JsonObject { ["cmd"] = "amend", ["id"] = "a", ["text"] = "ещё кнопку" });
        Tick();
        Assert.Equal("in_progress", State("a"));
        Assert.False(File.Exists(approved));
        Assert.Empty(ReviewLocks);
    }

    [Fact]
    public void AmendmentWakesASessionThatWaitsForAnAnswer()
    {
        // the worker asked "is CI stuck?", the answer went to the hook mailbox, and a waiting session runs no hook
        Start();
        Claude.FinishTurn(WorkerSid("a"), "blocked");
        var before = Claude.Resumed.Count;
        Store.Command(new JsonObject { ["cmd"] = "amend", ["id"] = "a", ["text"] = "раннер освободился, повтори ревью" });
        Tick();
        var woke = Assert.Single(Claude.Resumed.Skip(before));
        Assert.Contains("раннер освободился", JsonRead.Str(woke["prompt"]));
        Assert.All((JsonArray)Task("a")["amendments"]!, a => Assert.True(JsonRead.Truthy(a!["delivered_at"])));
    }
}

/// <summary>
/// <c>AutoReview</c> of <c>test_dispatcher.py</c>: the review without a wake of the model, when the PR branch is not
/// behind the base. The activity text (build_state) → dotnet-view-state.
/// </summary>
public sealed class AutoReviewTests : ProjectCase
{
    private string WorkDir => Env.Dir;

    private void Ready(string tid = "a", int pr = 1)
    {
        ToReady(tid, pr, files: [$"{tid}.py"]);
        var t = Task(tid);
        LastWorker(t)["cwd"] = WorkDir; // the work folder of the task
        Store.SaveTask(t);
    }

    private void FinishReview(string status, string tid = "a") =>
        WriteReview(tid, new JsonObject { ["at"] = Ago(-0.05), ["pr"] = 1, ["status"] = status });

    private static List<string> ReviewNews(IEnumerable<JsonObject> events) => Texts(events, "review");

    [Fact]
    public void UpToDateBranchIsReviewedWithoutWakingTheSession()
    {
        Ready();
        Gh.BehindBy = 0;
        Tick();
        Assert.Equal("in_review", State("a"));
        Assert.Equal([("a", (long?)1, WorkDir)], Spawned);
        Assert.Empty(Claude.Resumed);
        Assert.Equal(["a"], ReviewLocks);
    }

    [Fact]
    public void IdleSessionDuringAutoReviewIsNotAProblem()
    {
        Ready();
        Gh.BehindBy = 0;
        Tick();
        Age("a", 30); // the session "ended its turn" long ago: so it should be, aiflow leads the review
        var info = (JsonObject)Task("a")["auto_review"]!.DeepClone();
        info["at"] = Ago(0);
        Patch("a", new JsonObject { ["auto_review"] = info });
        Tick();
        Assert.Equal("in_review", State("a"));
        Assert.Empty(Claude.Resumed);
    }

    [Fact]
    public void ApprovalArrivesAsUsual()
    {
        Ready();
        Gh.BehindBy = 0;
        Tick();
        FinishReview("approved");
        Approve("a", 1);
        Tick();
        var t = Task("a");
        Assert.Equal("sha1", JsonRead.Str(t["approved_sha"]));
        Assert.False(t.ContainsKey("auto_review"));
        Assert.Empty(Claude.Resumed);
        Gh.Prs[1]["state"] = "MERGED";
        Tick();
        Assert.Equal("merged", State("a"));
    }

    [Fact]
    public void FindingsWakeTheWorkerWithTheResult()
    {
        Ready();
        Gh.BehindBy = 0;
        Tick();
        FinishReview("changes_requested");
        Tick();
        Assert.Equal("in_review", State("a"));
        var prompt = JsonRead.Str(Assert.Single(Claude.Resumed)["prompt"]);
        Assert.Contains("changes_requested", prompt);
        Assert.Contains("review.json", prompt);
        Assert.False(Task("a").ContainsKey("auto_review"));
        Tick();
        Assert.Single(Claude.Resumed); // the worker leads the cycle from here
    }

    [Fact]
    public void EachReviewResultIsToldInTheFeedOnce()
    {
        Ready();
        Gh.BehindBy = 0;
        Tick();
        WriteReview("a", new JsonObject
        {
            ["at"] = Ago(-0.05),
            ["pr"] = 1,
            ["round"] = 1,
            ["status"] = "changes_requested",
            ["comments"] = new JsonArray(
                new JsonObject { ["severity"] = "blocking", ["text"] = "x" },
                new JsonObject { ["severity"] = "nit", ["text"] = "y" }),
        });
        Assert.Equal(["a: ревью, раунд 1: замечаний 2, из них блокирующих 1 — исполнитель правит"], ReviewNews(Tick()));
        Assert.Empty(ReviewNews(Tick()));
        // the second visit is led by the worker: its result comes in the same file
        WriteReview("a", new JsonObject { ["at"] = Ago(-0.1), ["pr"] = 1, ["round"] = 2, ["status"] = "approved" });
        Approve("a", 1);
        Assert.Equal(["a: ревьюер одобрил PR #1, раунд 2"], ReviewNews(Tick()));
        Assert.DoesNotContain("review", Settings.NotifyKinds);
    }

    [Fact]
    public void OutsideCommentsSeenByTheReviewAreToldOnce()
    {
        Ready();
        Gh.BehindBy = 0;
        Tick();
        // the dispatcher already told about IC_1 (a PR comment): the review round saw it too
        var t = Task("a");
        NewDispatcher().EmitForeign(t, new JsonObject { ["id"] = "IC_1", ["login"] = "outsider", ["url"] = "u1", ["kind"] = "comment" });
        Store.SaveTask(t);
        WriteReview("a", new JsonObject
        {
            ["at"] = Ago(-0.05),
            ["pr"] = 1,
            ["round"] = 1,
            ["status"] = "changes_requested",
            ["comments"] = new JsonArray(),
            ["foreign_comments"] = new JsonArray(
                new JsonObject { ["id"] = "IC_1", ["login"] = "outsider", ["url"] = "u1", ["kind"] = "comment" },
                new JsonObject { ["id"] = "77", ["login"] = "outsider", ["url"] = "https://example.test/r/77", ["kind"] = "review_comment" }),
        });
        Assert.Equal(["В PR #1 пишет посторонний аккаунт outsider: https://example.test/r/77"], Texts(Tick(), "foreign_comment"));
        Assert.Empty(Texts(Tick(), "foreign_comment"));
    }

    [Fact]
    public void RedBuildOfThePrIsToldInTheFeed()
    {
        Ready();
        Gh.BehindBy = 0;
        Tick();
        WriteReview("a", new JsonObject
        {
            ["at"] = Ago(-0.05),
            ["pr"] = 1,
            ["round"] = 0,
            ["status"] = "ci_failed",
            ["failed"] = new JsonArray("backend"),
        });
        Assert.Equal(["a: сборка PR #1 красная (backend) — исполнитель чинит"], ReviewNews(Tick()));
    }

    [Fact]
    public void ResultOfAnEarlierReviewVisitIsNotTold()
    {
        Ready();
        Gh.BehindBy = 0;
        WriteReview("a", new JsonObject
        {
            ["at"] = Ago(10),
            ["pr"] = 1,
            ["round"] = 1,
            ["status"] = "changes_requested",
            ["comments"] = new JsonArray(),
        });
        Assert.Empty(ReviewNews(Tick()).Concat(ReviewNews(Tick())));
    }

    [Fact]
    public void TerminalFailureGoesToHumanWithoutAWake()
    {
        Ready();
        Gh.BehindBy = 0;
        Tick();
        FinishReview("error");
        Patch("a", new JsonObject { ["review_retried"] = true }); // aiflow already retried the first failure itself
        Report("a", "worker", "error", 1, summary: "ревьюер не вернул валидный JSON");
        Tick();
        Assert.Equal("needs_human", State("a"));
        Assert.Empty(Claude.Resumed);
    }

    [Fact]
    public void BranchBehindBaseWakesTheWorkerForAMerge()
    {
        Ready();
        Gh.BehindBy = 2;
        Tick();
        Assert.Empty(Spawned);
        var prompt = JsonRead.Str(Claude.Resumed[0]["prompt"]);
        Assert.Contains("git merge origin/", prompt);
        Assert.DoesNotContain("force-with-lease", prompt);
        Assert.Equal("in_review", State("a"));
    }

    [Fact]
    public void UnknownOrDisabledFallsBackToTheWorker()
    {
        Ready();
        Gh.BehindBy = null; // GitHub did not say whether the branch is behind
        Tick();
        Assert.Empty(Spawned);
        Assert.Single(Claude.Resumed);
        Config(new JsonObject { ["auto_review"] = false });
        Ready("b", 2);
        Gh.BehindBy = 0;
        Tick();
        Assert.Empty(Spawned);
        Assert.Equal("in_review", State("b"));
    }

    [Fact]
    public void ReviewProcessThatDiedHandsOverToTheWorker()
    {
        Ready();
        Gh.BehindBy = 0;
        SpawnPid = 0x7FFFFFF0; // no such process
        Tick();
        var info = (JsonObject)Task("a")["auto_review"]!.DeepClone();
        info["at"] = Ago(3);
        Patch("a", new JsonObject { ["auto_review"] = info });
        Tick();
        Assert.Single(Claude.Resumed);
        Assert.False(Task("a").ContainsKey("auto_review"));
        Assert.Equal("in_review", State("a"));
    }

    [Fact]
    public void RetryForgetsAStaleAutoReview()
    {
        Ready();
        Gh.BehindBy = 0;
        Tick();
        FinishReview("error");
        Report("a", "worker", "error", 1, summary: "сбой");
        Tick();
        Gh.BehindBy = 3;
        Store.Command(new JsonObject { ["cmd"] = "retry", ["id"] = "a" });
        Tick();
        Assert.False(Task("a").ContainsKey("auto_review"));
        Assert.Equal("in_review", State("a"));
    }
}

/// <summary>
/// <c>ReviewStartedByTheWorker</c> of <c>test_dispatcher.py</c>: the worker repeated <c>aiflow review</c> itself after
/// a failure; the task must not count as "waits for review".
/// </summary>
public sealed class ReviewStartedByTheWorkerTests : ProjectCase
{
    private void Running(string tid, long pid) =>
        AiflowJson.Write(Path.Combine(Project.Root, ".aiflow", tid, "phase.json"), new JsonObject
        {
            ["pid"] = pid,
            ["at"] = Ago(0),
            ["since"] = Ago(0),
            ["phase"] = "reviewer",
            ["pr"] = 5,
        });

    [Fact]
    public void RunningReviewMovesTheTaskToReview()
    {
        ToReady("a", 5);
        Claude.Sessions[WorkerSid("a")]["state"] = "working"; // the session is busy: the review queue would not start it
        Tick();
        Assert.Equal("ready", State("a"));
        Running("a", Environment.ProcessId);
        Tick();
        Assert.Equal("in_review", State("a"));
        Assert.Equal(["a"], ReviewLocks);
        Assert.Empty(Spawned); // no second review over the running one
        Approve("a", 5); // the result of the round is handled now
        Tick();
        Assert.True(JsonRead.Truthy(Task("a")["approved_sha"]));
    }

    [Fact]
    public void PhaseFileOfADeadProcessChangesNothing()
    {
        ToReady("a", 5);
        Claude.Sessions[WorkerSid("a")]["state"] = "working";
        Running("a", 0);
        Tick();
        Assert.Equal("ready", State("a"));
    }
}
