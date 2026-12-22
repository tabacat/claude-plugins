using System.Text.Json.Nodes;
using Aiflow.Queue.Dispatch;
using Aiflow.Tools.Sessions;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>
/// The approval of a PR in the queue: it is for the commit of its record, and it is withdrawn (auto-merge off first)
/// before the worker gets new work about the PR.
/// </summary>
public sealed class ApprovalTests : ProjectCase
{
    private bool HasRecord => File.Exists(Store.ApprovedPath("a"));

    private bool HasApproval => Task("a").ContainsKey("approved_sha");

    private void InReview()
    {
        ToReady("a", 1, files: ["a.py"]);
        Tick();
        Assert.Equal("in_review", State("a"));
    }

    // the PR is approved and waits for the merge by GitHub; the worker ended its turn
    private void Approved()
    {
        InReview();
        Approve("a", 1);
        Claude.FinishTurn(WorkerSid("a"));
        Tick();
        Assert.Equal("sha1", JsonRead.Str(Task("a")["approved_sha"]));
        Gh.Calls.Clear();
        Claude.Resumed.Clear();
    }

    private void ApprovedAndNotMergedInTime()
    {
        Approved();
        Patch("a", new JsonObject { ["approved_at"] = Ago(61) });
        Tick();
        Assert.Equal("needs_human", State("a"));
    }

    private void Amend() => Store.Command(new JsonObject { ["cmd"] = "amend", ["id"] = "a", ["text"] = "ещё кнопку" });

    private void AddReview(string login = "someone", string association = "COLLABORATOR", string body = "please rename it",
        double minutesAgo = -1) =>
        ((JsonArray)Gh.Prs[1]["reviews"]!).Add(new JsonObject
        {
            ["author"] = new JsonObject { ["login"] = login },
            ["authorAssociation"] = association,
            ["body"] = body,
            ["state"] = "COMMENTED",
            ["submittedAt"] = Ago(minutesAgo),
        });

    // new work about the approved PR
    private void Happens(string what)
    {
        switch (what)
        {
            case "ci":
                Gh.Prs[1]["statusCheckRollup"] = new JsonArray(new JsonObject { ["name"] = "build", ["conclusion"] = "FAILURE" });
                break;
            case "amendment":
                Amend();
                break;
            case "paths":
                Store.Command(new JsonObject { ["cmd"] = "paths_allowed", ["id"] = "a", ["paths"] = new JsonArray("ci.yml") });
                break;
            case "commit":
                Gh.Prs[1]["headRefOid"] = "sha-new";
                break;
            case "review":
                AddReview();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(what), what, null);
        }
    }

    private static List<string> AutoMergeErrors(IEnumerable<JsonObject> events) =>
        [.. Texts(events, "error").Where(x => x.Contains("автомерж", StringComparison.Ordinal))];

    [Fact]
    public void ApprovalIsForTheCommitAndTheTimeOfItsRecord()
    {
        InReview();
        Approve("a", 1);
        var record = (JsonObject)AiflowJson.Read(Store.ApprovedPath("a"))!;
        record["at"] = Ago(7);
        AiflowJson.Write(Store.ApprovedPath("a"), record);
        Tick();
        Assert.Equal(("sha1", JsonRead.Str(record["at"])), (JsonRead.Str(Task("a")["approved_sha"]), JsonRead.Str(Task("a")["approved_at"])));
        Assert.True(JsonRead.Truthy(Task("a")["awaiting_merge"]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("sha-old")]
    public void ApprovalOfAnotherCommitGoesBackToReview(string? recorded)
    {
        InReview();
        if (recorded is not null)
        {
            WriteApproval("a", recorded);
        }

        Report("a", "worker", "approved", 1); // the session still works: the queue does not start the next round yet
        Tick();
        Assert.Equal("ready", State("a"));
        Assert.False(HasApproval);
        Assert.False(HasRecord);
        Assert.Empty(ReviewLocks);
        Assert.Equal(recorded is null ? 0 : 1, Gh.DisableAutoCalls); // no record: nothing to turn off
    }

    [Fact]
    public void ReportOfAnotherCommitIsReadAgainUntilAutoMergeIsOff()
    {
        InReview();
        WriteApproval("a", "sha-old");
        Report("a", "worker", "approved", 1);
        Gh.DisableAutoFails = true;
        Tick();
        Assert.Equal("in_review", State("a"));
        Assert.False(HasApproval);
        Gh.DisableAutoFails = null;
        Tick();
        Assert.Equal("ready", State("a"));
    }

    [Theory]
    [InlineData("ci", false)]
    [InlineData("amendment", false)]
    [InlineData("paths", false)]
    [InlineData("commit", false)]
    [InlineData("review", true)]
    public void AutoMergeIsTurnedOffBeforeTheWorkerIsWoken(string what, bool keepsRecord)
    {
        Approved();
        var wokenBefore = new List<int>();
        Gh.OnCall = args =>
        {
            if (args.Contains("--disable-auto"))
            {
                wokenBefore.Add(Claude.Resumed.Count);
            }
        };
        Happens(what);
        Tick();
        Assert.Single(Claude.Resumed);
        Assert.NotEmpty(wokenBefore);
        Assert.All(wokenBefore, n => Assert.Equal(0, n));
        Assert.False(HasApproval);
        Assert.False(JsonRead.Truthy(Task("a")["awaiting_merge"]));
        Assert.Equal(keepsRecord, HasRecord);
    }

    [Theory]
    [InlineData("ci")]
    [InlineData("amendment")]
    [InlineData("paths")]
    [InlineData("commit")]
    [InlineData("review")]
    public void WorkWaitsWhileAutoMergeStaysOn(string what)
    {
        Approved();
        Gh.DisableAutoFails = true;
        Happens(what);
        Assert.Single(AutoMergeErrors(Tick()));
        Assert.Empty(AutoMergeErrors(Tick())); // told once for the commit, tried in each pass
        Assert.Equal(2, Gh.DisableAutoCalls);
        Assert.Empty(Claude.Resumed);
        Assert.True(HasRecord);
        Assert.True(HasApproval);
        Assert.Equal("in_review", State("a"));
        Assert.All(Task("a")["amendments"] as JsonArray ?? [], a => Assert.False(JsonRead.Truthy(a!["delivered_at"])));

        Gh.DisableAutoFails = null;
        Tick();
        Assert.Single(Claude.Resumed);
        Assert.False(HasApproval);
        Assert.False(Task("a").ContainsKey("paths_to_tell"));
    }

    [Fact]
    public void AutoMergeThatWasNotEnabledIsOff()
    {
        Approved();
        Gh.DisableAutoFails = false;
        Amend();
        Assert.Empty(AutoMergeErrors(Tick()));
        Assert.Single(Claude.Resumed);
        Assert.False(HasRecord);
    }

    [Fact]
    public void WithoutAnAnswerAutoMergeCountsAsOn()
    {
        Approved();
        Gh.CallRc = 1;
        Amend();
        Assert.Single(AutoMergeErrors(Tick()));
        Assert.Empty(Claude.Resumed);
        Assert.True(HasRecord);
    }

    [Fact]
    public void PrWithoutAnApprovalCostsNoCall()
    {
        InReview();
        Claude.FinishTurn(WorkerSid("a"));
        Claude.Resumed.Clear();
        Amend();
        Tick();
        Assert.Single(Claude.Resumed);
        Assert.Equal(0, Gh.DisableAutoCalls);
    }

    [Fact]
    public void AmendmentOfAWorkingSessionWithdrawsTheApprovalToo()
    {
        Approved();
        Claude.Sessions[WorkerSid("a")]["state"] = "working";
        var mail = Path.Combine(AiflowPaths.InboxDirs().Inbox, $"{Conversation("a", "worker")}.json");
        Gh.DisableAutoFails = true;
        Amend();
        Tick();
        Assert.False(File.Exists(mail));
        Assert.True(HasRecord);
        var mailBefore = true;
        Gh.OnCall = args => mailBefore = args.Contains("--disable-auto") ? File.Exists(mail) : mailBefore;
        Gh.DisableAutoFails = null;
        Tick();
        Assert.False(mailBefore);
        Assert.True(File.Exists(mail));
        Assert.False(HasRecord);
    }

    [Fact]
    public void AmendmentInThePassOfTheApprovalReportWithdrawsTheRecord()
    {
        InReview();
        Approve("a", 1);
        Claude.FinishTurn(WorkerSid("a"));
        Gh.Calls.Clear();
        Amend();
        Tick();
        Assert.Equal(1, Gh.DisableAutoCalls);
        Assert.False(HasRecord);
        Assert.Contains("ещё кнопку", LastResumed);
        Tick();
        Assert.False(HasApproval); // the old report approves nothing
        Assert.False(JsonRead.Truthy(Task("a")["awaiting_merge"]));
    }

    [Fact]
    public void RecordOfANewerRoundWaitsForItsReport()
    {
        Approved();
        Gh.Prs[1]["headRefOid"] = "sha-new";
        WriteApproval("a", "sha-new");
        Tick();
        Assert.Equal("in_review", State("a"));
        Assert.True(HasRecord);
        Assert.Equal(0, Gh.DisableAutoCalls);
        Report("a", "worker", "approved", 1);
        Tick();
        Assert.Equal("sha-new", JsonRead.Str(Task("a")["approved_sha"]));
    }

    [Fact]
    public void PausedRoundForgetsTheApprovalWithoutACallToGithub()
    {
        // the round has turned auto-merge off itself, and its record saves the second review after the pause
        Approved();
        Claude.Sessions[WorkerSid("a")]["state"] = "working"; // the queue does not start the next round yet
        Report("a", "worker", "paused", 1);
        Tick();
        Assert.Equal("ready", State("a"));
        Assert.DoesNotContain(Task("a"), f => f.Key is "approved_sha" or "approved_at" or "awaiting_merge");
        Assert.True(HasRecord);
        Assert.Equal(0, Gh.DisableAutoCalls);
    }

    [Theory]
    [InlineData("outsider", "NONE", "please rename it", -1)]
    [InlineData("dependabot[bot]", "COLLABORATOR", "please rename it", -1)]
    [InlineData("someone", "COLLABORATOR", "<!-- ai-review v1 -->\nok", -1)]
    [InlineData("someone", "COLLABORATOR", "please rename it", 5)]
    public void OtherReviewsKeepTheApproval(string login, string association, string body, double minutesAgo)
    {
        Approved();
        AddReview(login, association, body, minutesAgo);
        Tick();
        Assert.True(HasApproval);
        Assert.Equal(0, Gh.DisableAutoCalls);
        Assert.Empty(Claude.Resumed);
    }

    [Theory]
    [InlineData("review")]
    [InlineData("amendment")]
    public void InputOnAnApprovedPrThatWaitsForAHumanGoesToWork(string what)
    {
        ApprovedAndNotMergedInTime();
        Happens(what);
        Tick();
        Tick();
        Assert.NotEqual("needs_human", State("a"));
        Assert.False(HasApproval);
        Assert.NotEqual(0, Gh.DisableAutoCalls);
        Assert.NotEmpty(Claude.Resumed);
    }

    [Fact]
    public void CommentOnAnApprovedPrOfATaskWithoutAPlanGoesToWork()
    {
        Approved();
        Patch("a", new JsonObject { ["approved_at"] = Ago(61), ["direct"] = true, ["plan_approved"] = null });
        Tick();
        Assert.Equal("needs_human", State("a"));
        ((JsonArray)Gh.Prs[1]["comments"]!).Add(new JsonObject
        {
            ["author"] = new JsonObject { ["login"] = "someone" },
            ["authorAssociation"] = "COLLABORATOR",
            ["body"] = "please rename it",
            ["createdAt"] = Ago(-1),
        });
        Tick();
        Tick();
        Assert.Equal("please rename it", JsonRead.Str(Assert.Single((JsonArray)Task("a")["amendments"]!)!["text"]));
        Assert.NotEqual("needs_human", State("a"));
        Assert.False(HasApproval);
        Assert.NotEqual(0, Gh.DisableAutoCalls);
        Assert.NotEmpty(Claude.Resumed);
    }

    [Fact]
    public void AllowedPathsAreToldAgainAfterAFailedWake()
    {
        Approved();
        Claude.FailResume = true;
        Happens("paths");
        Tick();
        Assert.True(Task("a").ContainsKey("paths_to_tell"));
        Claude.FailResume = false;
        Tick();
        Assert.Contains(Claude.Resumed, r => JsonRead.Str(r["prompt"]).Contains("ci.yml", StringComparison.Ordinal));
        Assert.False(Task("a").ContainsKey("paths_to_tell"));
    }

    [Fact]
    public void SessionContinuedByTheUserWithdrawsTheApproval()
    {
        ApprovedAndNotMergedInTime();
        Gh.DisableAutoFails = true;
        Claude.Sessions[WorkerSid("a")]["state"] = "working"; // the user answered in the session
        Tick();
        Assert.Equal("needs_human", State("a"));
        Assert.True(JsonRead.Truthy(Task("a")["human_watch"]!["woke"]));
        Assert.True(HasRecord);
        Claude.FinishTurn(WorkerSid("a")); // the wake-up is remembered after the end of the turn
        Gh.DisableAutoFails = null;
        Tick();
        Assert.Equal("in_review", State("a"));
        Assert.False(HasRecord);
        Assert.False(HasApproval);
    }

    [Fact]
    public void RetryKeepsTheRecordAndWaitsForAutoMergeToBeOff()
    {
        ApprovedAndNotMergedInTime();
        Gh.DisableAutoFails = true;
        Store.Command(new JsonObject { ["cmd"] = "retry", ["id"] = "a" });
        Tick();
        Assert.Equal("needs_human", State("a"));
        Assert.True(JsonRead.Truthy(Task("a")["retry_requested"]));
        Assert.Empty(Claude.Resumed);
        Gh.DisableAutoFails = null;
        Tick();
        Assert.Contains(State("a"), new[] { "ready", "in_review" });
        Assert.False(JsonRead.Truthy(Task("a")["retry_requested"]));
        Assert.False(HasApproval);
        Assert.True(HasRecord); // the same changes need no second review
    }

    [Fact]
    public void RetryOfAMergedPrFinishesTheTask()
    {
        ApprovedAndNotMergedInTime();
        Gh.Prs[1]["state"] = "MERGED";
        Store.Command(new JsonObject { ["cmd"] = "retry", ["id"] = "a" });
        Tick();
        Assert.Equal("merged", State("a"));
    }

    [Fact]
    public void HoldKeepsTheRecordAndTurnsAutoMergeOffUntilItWorks()
    {
        Approved();
        Gh.DisableAutoFails = true;
        Store.Command(new JsonObject { ["cmd"] = "hold", ["id"] = "a" });
        Tick();
        Assert.True(JsonRead.Truthy(Task("a")["hold"])); // the hold does not wait for GitHub
        Assert.True(JsonRead.Truthy(Task("a")["hold"]!["auto_merge_on"]));
        Gh.DisableAutoFails = null;
        Gh.Calls.Clear();
        Tick();
        Assert.Equal(1, Gh.DisableAutoCalls);
        Assert.False(((JsonObject)Task("a")["hold"]!).ContainsKey("auto_merge_on"));
        Tick();
        Assert.Equal(1, Gh.DisableAutoCalls);
        Assert.True(HasRecord);
    }

    [Fact]
    public void ReminderOfAnApprovedRoundTurnsAutoMergeOffFirst()
    {
        // the round wrote its record, and no report came from it
        InReview();
        WriteApproval("a", "sha1");
        Claude.FinishTurn(WorkerSid("a"), minutesAgo: 10);
        Age("a", 10);
        Claude.Resumed.Clear();
        Gh.DisableAutoFails = true;
        Tick();
        Assert.Empty(Claude.Resumed);
        Gh.DisableAutoFails = null;
        Tick();
        Assert.Contains("aiflow review --pr 1", LastResumed);
        Assert.True(HasRecord);
    }

    [Fact]
    public void ApprovedRoundThatWaitsForAPersonAsksThatPerson()
    {
        const string message = "мерж ждёт человека: someone запросил изменения";
        InReview();
        WriteReview("a", new JsonObject { ["at"] = Ago(0), ["pr"] = 1, ["status"] = "blocked", ["message"] = message });
        Report("a", "worker", "blocked", 1, summary: message);
        Tick();
        Assert.Equal("needs_human", State("a"));
        Assert.Equal(message, JsonRead.Str(Task("a")["human_reason"]));
        Assert.Contains("Dismiss review", JsonRead.Str(Task("a")["human_action"]));
    }
}

/// <summary>An amendment that goes into the running turn of a session (Codex) withdraws the approval first.</summary>
public sealed class ApprovalMidTurnTests : ProjectCase
{
    public ApprovalMidTurnTests() => Codex = new FakeCodex(Store.Root) { RunTurns = false };

    private FakeCodex Codex { get; }

    protected override SessionClis Clis => new([Claude, Codex.Cli]);

    [Fact]
    public void MessageIntoTheTurnGoesAfterAutoMergeIsOff()
    {
        ToReady("a", 1);
        var (sid, _) = Codex.Cli.Launch(new LaunchSpec { Name = "worker: a", Prompt = "go" });
        Patch("a", new JsonObject
        {
            ["state"] = "in_review",
            ["approved_sha"] = "sha1",
            ["approved_at"] = Ago(1),
            ["sessions"] = new JsonObject
            {
                ["worker"] = new JsonArray(new JsonObject { ["id"] = sid, ["session_id"] = sid, ["tool"] = "codex" }),
            },
        });
        WriteApproval("a", "sha1");
        Store.Command(new JsonObject { ["cmd"] = "amend", ["id"] = "a", ["text"] = "ещё кнопку" });
        Gh.DisableAutoFails = true;
        Tick();
        Assert.Empty(Codex.Channel);
        Assert.True(File.Exists(Store.ApprovedPath("a")));

        int? sentBefore = null;
        Gh.OnCall = args => sentBefore ??= args.Contains("--disable-auto") ? Codex.Channel.Count : null;
        Gh.DisableAutoFails = null;
        Tick();
        Assert.Equal(0, sentBefore);
        Assert.Contains("ещё кнопку", JsonRead.Str(Assert.Single(Codex.Channel)["text"]));
        Assert.Equal("send", JsonRead.Str(((JsonArray)Task("a")["amendments"]!)[0]!["via"]));
        Assert.False(File.Exists(Store.ApprovedPath("a")));
    }
}
