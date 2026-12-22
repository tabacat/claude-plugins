using System.Text.Json.Nodes;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary><c>Retry</c> of <c>test_dispatcher.py</c>: the human pressed "Retry" on a task that waits for them.</summary>
public sealed class RetryTests : ProjectCase
{
    private string Retry() => Store.Command(new JsonObject { ["cmd"] = "retry", ["id"] = "a" });

    [Fact]
    public void RetryOfADirectTaskWithAPrGoesOnInItsBranch()
    {
        Add("a");
        Tick();
        Report("a", "planner", "delegate", summary: "мелочь", details: "указания");
        Tick();
        Gh.AddPr(5, "a", body: "Что сделано");
        Patch("a", new JsonObject { ["pr"] = 5 });
        Report("a", "worker", "blocked", summary: "не могу");
        Tick();
        Assert.Equal("needs_human", State("a"));
        Claude.FailResume = true;
        Retry();
        var events = Tick();
        Assert.Contains("retry", Kinds(events));
        Assert.Equal("in_progress", State("a"));
        var prompt = JsonRead.Str(LastLaunched["prompt"]);
        Assert.Contains("already has PR #5", prompt);
        Assert.Contains("There is no plan", prompt);
        Assert.DoesNotContain("The plan is in the PR description", prompt);
    }

    [Fact]
    public void RetryWithoutAPrStartsOver()
    {
        Add("a");
        Tick();
        Report("a", "planner", "blocked", summary: "нет доступа");
        Tick();
        Assert.Equal("needs_human", State("a"));
        Claude.FailResume = true;
        Retry();
        Tick();
        Assert.Equal("planning", State("a"));
        Assert.Equal(2, Claude.Launched.Count);
    }

    [Fact]
    public void QueuedRetryCanBeTakenBack()
    {
        Add("a");
        Tick();
        Report("a", "planner", "blocked", summary: "нет доступа");
        Tick();
        var cid = Retry();
        var other = Store.Command(new JsonObject { ["cmd"] = "pause" });
        Assert.Equal("retry", JsonRead.Str(Store.DropCommand(cid)!["cmd"]));
        Assert.Null(Store.DropCommand(cid));
        Assert.Equal([other], Store.PendingCommands().Select(c => JsonRead.Str(c!["cid"])));
        Tick();
        Assert.Equal("needs_human", State("a"));
        var late = Retry();
        Tick();
        Assert.Null(Store.DropCommand(late)); // already taken by the pass
        Assert.Equal("planning", State("a"));
    }

    [Fact]
    public void RetryResumesTheSameSession()
    {
        Add("a");
        Tick();
        Report("a", "planner", "blocked", summary: "нет доступа");
        Tick();
        Retry();
        Tick();
        Assert.Equal("planning", State("a"));
        Assert.Single(Claude.Launched);
        Assert.Single(Claude.Resumed);
    }
}

/// <summary>
/// <c>RetryAfterTheReviewLimit</c> of <c>test_dispatcher.py</c>: a retry after the review round limit gives more
/// rounds. The task reaches needs_human through the review: <c>to_ready</c>, a pass, the review result in
/// <c>review.json</c> and a <c>limit_reached</c> report.
/// </summary>
public sealed class RetryAfterTheReviewLimitTests : ProjectCase
{
    private string ReviewState => Path.Combine(Store.Runs, "a", "review_state.json");

    private void ToLimit(JsonObject review)
    {
        ToReady("a", 1, files: ["a.py"]);
        Tick();
        review["at"] = Ago(0);
        review["pr"] = 1;
        WriteReview("a", review);
        Report("a", "worker", "limit_reached", 1, summary: JsonRead.Str(review["message"]));
        Tick();
        Assert.Equal("needs_human", State("a"));
    }

    private List<JsonObject> Retry()
    {
        Store.Command(new JsonObject { ["cmd"] = "retry", ["id"] = "a" });
        return Tick();
    }

    private static JsonObject Limit(int rounds) => new()
    {
        ["status"] = "limit_reached",
        ["rounds_done"] = rounds,
        ["max_rounds"] = rounds,
        ["message"] = "лимит раундов исчерпан",
    };

    [Fact]
    public void RetryGivesMoreReviewRounds()
    {
        ToLimit(Limit(5));
        var events = Retry();
        Assert.Equal(2, JsonRead.Int(Task("a")["extra_rounds"])); // retry_rounds: two more rounds, the sixth and the seventh
        Assert.Contains("повтор даёт ещё 2", string.Join(" ", events.Select(e => JsonRead.Str(e["text"]))));
        Assert.Equal(7, JsonRead.Int(LiveRow()["max_rounds"]));
    }

    [Fact]
    public void SecondRetryBeforeARoundGivesNothingMore()
    {
        ToLimit(Limit(5));
        Retry();
        Patch("a", new JsonObject { ["state"] = "needs_human" });
        var events = Retry();
        Assert.Equal(2, JsonRead.Int(Task("a")["extra_rounds"]));
        Assert.DoesNotContain(events, e => JsonRead.Str(e["text"]).Contains("повтор даёт", StringComparison.Ordinal));
    }

    [Fact]
    public void RetryAfterTheAddedRoundsGivesTwoMore()
    {
        ToLimit(Limit(7));
        Patch("a", new JsonObject { ["extra_rounds"] = 2 });
        Retry();
        Assert.Equal(4, JsonRead.Int(Task("a")["extra_rounds"]));
    }

    [Fact]
    public void RetryAfterRedCiStartsTheCountAgain()
    {
        ToLimit(new JsonObject
        {
            ["status"] = "limit_reached",
            ["failed"] = new JsonArray("frontend"),
            ["message"] = "CI красный 5 раз подряд",
        });
        AiflowJson.Write(ReviewState, new JsonObject { ["status"] = "ci_failed", ["key"] = "", ["n"] = 6 });
        Retry();
        Assert.False(File.Exists(ReviewState));
        Assert.False(Task("a").ContainsKey("extra_rounds"));
    }

    [Fact]
    public void RetryForAnotherReasonGivesNoRounds()
    {
        ToReady("a", 1, files: ["a.py"]);
        Tick();
        WriteReview("a", new JsonObject { ["at"] = Ago(0), ["pr"] = 1, ["status"] = "error", ["message"] = "x" });
        Patch("a", new JsonObject { ["review_retried"] = true });
        Report("a", "worker", "error", 1, summary: "сбой ревьюера");
        Tick();
        Assert.Equal("needs_human", State("a"));
        AiflowJson.Write(ReviewState, new JsonObject { ["status"] = "error", ["key"] = "", ["n"] = 1 });
        Retry();
        Assert.False(Task("a").ContainsKey("extra_rounds"));
        Assert.True(File.Exists(ReviewState)); // only the limit is lifted
    }
}

/// <summary>
/// <c>NeedsHuman</c> of <c>test_dispatcher.py</c>: the task that waits for a human, its reason and advice. The panel
/// halves (build_state: <c>activity</c>, <c>action</c>) → dotnet-view-state.
/// </summary>
public sealed class NeedsHumanTests : ProjectCase
{
    private void Retry() => Store.Command(new JsonObject { ["cmd"] = "retry", ["id"] = "a" });

    [Fact]
    public void ReportWrittenWhileWaitingDoesNotFireAfterRetry()
    {
        ToReady("a", 1, files: ["a.py"]);
        Tick();
        Patch("a", new JsonObject { ["review_retried"] = true });
        Report("a", "worker", "error", 1, summary: "ревьюер не вернул валидный JSON");
        Claude.FinishTurn(WorkerSid("a"));
        Tick();
        Assert.Equal("needs_human", State("a"));
        Report("a", "worker", "error", 1, summary: "та же ошибка ещё раз"); // the task already waits for a human
        Patch("a", new JsonObject { ["human_watch"] = null }); // the human did not answer the session
        Retry();
        Tick();
        Assert.Equal("in_review", State("a"));
        Tick();
        Assert.Equal("in_review", State("a")); // the old report did not bring the task back to the human
        Patch("a", new JsonObject { ["review_retried"] = true }); // otherwise aiflow retries a new failure first
        Report("a", "worker", "error", 1, summary: "новая ошибка");
        Tick();
        Assert.Equal("needs_human", State("a"));
        Assert.Equal("новая ошибка", JsonRead.Str(Task("a")["human_reason"]));
    }

    // the task in review went to a human, and its session goes on working
    private void ToHumanWithWorkingSession()
    {
        ToReady("a", 1, files: ["a.py"]);
        Tick();
        Patch("a", new JsonObject { ["review_retried"] = true });
        Report("a", "worker", "error", 1, summary: "сбой ревьюера");
        Tick();
        Assert.Equal("needs_human", State("a"));
        Assert.Equal("working", JsonRead.Str(Claude.Sessions[WorkerSid("a")]["state"]));
        Patch("a", new JsonObject { ["human_watch"] = null });
    }

    [Fact]
    public void RetryWithAWorkingSessionGoesStraightBackToReview()
    {
        SetConfig(new JsonObject { ["review_shared_files"] = "in_turn" });
        ToHumanWithWorkingSession();
        var woken = Claude.Resumed.Count;
        Retry();
        Tick();
        Assert.Equal("in_review", State("a"));
        Assert.Equal(["a"], ReviewLocks);
        Assert.Equal(woken, Claude.Resumed.Count); // a working session is not woken
        ToReady("b", 2, files: ["a.py"]); // a PR with the same files waits: the place is taken
        Tick();
        Assert.Equal("ready", State("b"));
    }

    [Fact]
    public void RetryWithAWorkingSessionWaitsWhenReviewIsTaken()
    {
        SetConfig(new JsonObject { ["review_shared_files"] = "in_turn" });
        ToHumanWithWorkingSession();
        ToReady("b", 2, files: ["a.py"]);
        Tick();
        Assert.Equal("in_review", State("b"));
        Retry();
        Tick();
        Assert.Equal("ready", State("a")); // the same files under review: to the queue
        Assert.Equal(["b"], ReviewLocks);
    }

    [Fact]
    public void PrWithSharedFilesWaitsForTheReviewItShares()
    {
        SetConfig(new JsonObject { ["review_shared_files"] = "in_turn" });
        ToReady("a", 1, files: ["a.py", "x.py"]);
        Tick();
        ToReady("b", 2, files: ["a.py"]);
        Tick();
        Assert.Equal("ready", State("b"));
        Assert.Equal("a", JsonRead.Str(Task("b")["review_wait"])); // the panel text from it → dotnet-view-state
    }

    [Fact]
    public void ReviewToolFailureIsRetriedOnceBeforeAHuman()
    {
        ToReady("a", 1, files: ["a.py"]);
        Tick();
        Report("a", "worker", "error", 1, summary: "ревьюер не вернул валидный JSON");
        var events = Tick();
        Assert.Equal("ready", State("a"));
        Assert.Contains("retry", Kinds(events));
        Claude.FinishTurn(WorkerSid("a"));
        Tick();
        Assert.Equal("in_review", State("a"));
        Report("a", "worker", "error", 1, summary: "ревьюер не вернул валидный JSON");
        Tick();
        Assert.Equal("needs_human", State("a"));
    }

    [Fact]
    public void ReasonIsOneLineAndSaysWhatToDo()
    {
        ToReady("a", 1, files: ["a.py"]);
        Tick();
        Patch("a", new JsonObject { ["review_retried"] = true });
        Report("a", "worker", "error", 1, summary: "ревьюер не вернул валидный JSON. Конец вывода:\n(пусто)\n"
            + "stderr opencode: ! permission requested " + new string('x', 400));
        var events = Tick();
        var t = Task("a");
        Assert.Equal("ревьюер не вернул валидный JSON. Конец вывода:", JsonRead.Str(t["human_reason"]));
        Assert.Contains("сбой инструмента", JsonRead.Str(t["human_action"]));
        var text = Texts(events, "needs_human")[0];
        Assert.Contains("Что сделать:", text);
        Assert.DoesNotContain("permission requested", text);
    }

    [Fact]
    public void EachCauseHasItsOwnAdvice()
    {
        var advice = new Dictionary<string, string>();
        foreach (var (status, summary) in new[]
        {
            ("limit_reached", "лимит раундов исчерпан"), ("limit_reached", "CI красный 5 раз подряд"),
            ("blocked", "нужен доступ к базе"),
        })
        {
            var tid = $"t{advice.Count}";
            var pr = 10 + advice.Count;
            ToReady(tid, pr, files: [$"{tid}.py"]);
            Tick();
            Report(tid, "worker", status, pr, summary: summary);
            Tick();
            advice[summary] = JsonRead.Str(Task(tid)["human_action"]);
        }

        Assert.Equal(3, advice.Values.Distinct().Count());
        Assert.Contains("не договорились", advice["лимит раундов исчерпан"]);
        Assert.Contains("CI", advice["CI красный 5 раз подряд"]);
        Assert.Contains("ответьте ей", advice["нужен доступ к базе"]);
    }

    // review_concurrency 2: the task "a" went from review to a human, its session ended the turn; "b" and "c" took
    // both review places
    private void ToHumanWithReviewTaken()
    {
        SetConfig(new JsonObject { ["review_concurrency"] = 2 });
        ToReady("a", 1, files: ["a.py"]);
        Tick();
        Assert.Equal("in_review", State("a"));
        Report("a", "worker", "blocked", 1, summary: "нужен доступ к базе");
        Tick();
        Assert.Equal("needs_human", State("a"));
        Claude.FinishTurn(WorkerSid("a"));
        Tick();
        ToReady("b", 2, files: ["b.py"]);
        ToReady("c", 3, files: ["c.py"]);
        Tick();
        Assert.Equal(["b", "c"], ReviewLocks.Order());
        Assert.Equal("needs_human", State("a"));
    }

    private void ReviewOfARuns() =>
        AiflowJson.Write(Path.Combine(Project.Root, ".aiflow", "a", "phase.json"), new JsonObject
        {
            ["pid"] = Environment.ProcessId,
            ["at"] = Ago(0),
            ["since"] = Ago(0),
            ["phase"] = "reviewer",
            ["pr"] = 1,
        });

    private void FreeAReviewPlace() => Gh.Prs[2]["state"] = "CLOSED";

    [Fact]
    public void WakeUpWaitsForAReviewPlaceAndIsNotLost()
    {
        ToHumanWithReviewTaken();
        Claude.Sessions[WorkerSid("a")]["state"] = "working"; // the human answered the session, it goes on
        Tick();
        Assert.Equal("needs_human", State("a")); // no place: it waits
        Tick();
        Assert.Equal("needs_human", State("a"));
        FreeAReviewPlace();
        var events = Tick().Concat(Tick()).ToList();
        Assert.Equal("in_review", State("a"));
        Assert.Contains("continued", Kinds(events));
        Assert.Contains("a", ReviewLocks);
    }

    [Fact]
    public void WakeUpCountsAfterTheSessionEndedItsTurn()
    {
        ToHumanWithReviewTaken();
        Claude.Sessions[WorkerSid("a")]["state"] = "working";
        Tick();
        Claude.FinishTurn(WorkerSid("a")); // the session ended its turn before the place was free
        Tick();
        Assert.Equal("needs_human", State("a"));
        FreeAReviewPlace();
        var events = Tick().Concat(Tick()).ToList();
        Assert.Equal("in_review", State("a"));
        Assert.Contains("continued", Kinds(events));
    }

    [Fact]
    public void RunningReviewBringsTheTaskBackOverTheLimit()
    {
        ToHumanWithReviewTaken();
        Claude.Sessions[WorkerSid("a")]["state"] = "working";
        ReviewOfARuns(); // the session started aiflow review itself after the reply
        var events = Tick();
        Assert.Equal("in_review", State("a"));
        Assert.Contains("continued", Kinds(events));
        Assert.Equal(["a", "b", "c"], ReviewLocks.Order());
    }

    [Fact]
    public void WithoutAWakeUpOrAReportTheTaskStaysWithTheHuman()
    {
        ToHumanWithReviewTaken();
        FreeAReviewPlace();
        Tick();
        Tick();
        Assert.Equal("needs_human", State("a"));
    }

    [Fact]
    public void RetryWithARunningReviewDoesNotWakeTheWorkerAgain()
    {
        ToHumanWithReviewTaken();
        Claude.Sessions[WorkerSid("a")]["state"] = "working";
        Patch("a", new JsonObject { ["human_watch"] = null }); // the human pressed "Retry" instead
        ReviewOfARuns();
        var woken = Claude.Resumed.Count;
        var launched = Claude.Launched.Count;
        Retry();
        Tick();
        Tick();
        Assert.Equal("in_review", State("a"));
        Assert.Contains("a", ReviewLocks);
        Assert.Equal(woken, Claude.Resumed.Count);
        Assert.Equal(launched, Claude.Launched.Count);
    }

    [Fact]
    public void ProtectedPathReasonPointsToTheButton()
    {
        Add("a");
        Tick();
        Report("a", "planner", "blocked", summary: "нужно менять защищённый путь .github/workflows/ci.yml");
        Tick();
        Assert.Contains("Разрешить пути", JsonRead.Str(Task("a")["human_action"]));
    }

    [Fact]
    public void RetryClearsTheAdvice()
    {
        Add("a");
        Tick();
        Report("a", "planner", "blocked", summary: "нет доступа");
        Tick();
        Assert.NotNull(Task("a")["human_action"]);
        Store.Command(new JsonObject { ["cmd"] = "retry", ["id"] = "a" });
        Tick();
        Assert.False(Task("a").ContainsKey("human_action"));
    }
}
