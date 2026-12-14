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
        var prompt = Py.Str(LastLaunched["prompt"]);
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
        Assert.Equal("retry", Py.Str(Store.DropCommand(cid)!["cmd"]));
        Assert.Null(Store.DropCommand(cid));
        Assert.Equal([other], Store.PendingCommands().Select(c => Py.Str(c!["cid"])));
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
/// <c>RetryAfterTheReviewLimit</c> of <c>test_dispatcher.py</c>, the <c>lift_review_limit</c> half: a retry after the
/// review round limit gives more rounds. Python reaches needs_human through the review stages (<c>to_ready</c>, a
/// <c>limit_reached</c> report in review, → dotnet-dispatch-flow); here the task goes to the human from planning, and
/// the review result is written to <c>review.json</c> as the review leaves it. The <c>max_rounds</c> of the panel
/// (build_state) → dotnet-view-state.
/// </summary>
public sealed class RetryAfterTheReviewLimitTests : ProjectCase
{
    private string ReviewState => Path.Combine(Store.Runs, "a", "review_state.json");

    private void ToLimit(JsonObject review)
    {
        Add("a");
        Tick();
        Report("a", "planner", "blocked", summary: Py.Str(review["message"]));
        Tick();
        Assert.Equal("needs_human", State("a"));
        review["at"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:sszzz");
        review["pr"] = 1;
        PyJson.Write(Path.Combine(Store.Runs, "a", "review.json"), review);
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
        Assert.Equal(2, Py.Int(Task("a")["extra_rounds"])); // retry_rounds: two more rounds, the sixth and the seventh
        Assert.Contains("повтор даёт ещё 2", string.Join(" ", events.Select(e => Py.Str(e["text"]))));
    }

    [Fact]
    public void SecondRetryBeforeARoundGivesNothingMore()
    {
        ToLimit(Limit(5));
        Retry();
        Patch("a", new JsonObject { ["state"] = "needs_human" });
        var events = Retry();
        Assert.Equal(2, Py.Int(Task("a")["extra_rounds"]));
        Assert.DoesNotContain(events, e => Py.Str(e["text"]).Contains("повтор даёт", StringComparison.Ordinal));
    }

    [Fact]
    public void RetryAfterTheAddedRoundsGivesTwoMore()
    {
        ToLimit(Limit(7));
        Patch("a", new JsonObject { ["extra_rounds"] = 2 });
        Retry();
        Assert.Equal(4, Py.Int(Task("a")["extra_rounds"]));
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
        PyJson.Write(ReviewState, new JsonObject { ["status"] = "ci_failed", ["key"] = "", ["n"] = 6 });
        Retry();
        Assert.False(File.Exists(ReviewState));
        Assert.False(Task("a").ContainsKey("extra_rounds"));
    }

    [Fact]
    public void RetryForAnotherReasonGivesNoRounds()
    {
        ToLimit(new JsonObject { ["status"] = "error", ["rounds_done"] = 5, ["message"] = "сбой ревьюера" });
        PyJson.Write(ReviewState, new JsonObject { ["status"] = "error", ["key"] = "", ["n"] = 1 });
        Retry();
        Assert.False(Task("a").ContainsKey("extra_rounds"));
        Assert.True(File.Exists(ReviewState)); // only the limit is lifted
    }
}

/// <summary><c>NeedsHuman</c> of <c>test_dispatcher.py</c>: the advice of the task that waits for a human.</summary>
public sealed class NeedsHumanTests : ProjectCase
{
    [Fact]
    public void ProtectedPathReasonPointsToTheButton()
    {
        Add("a");
        Tick();
        Report("a", "planner", "blocked", summary: "нужно менять защищённый путь .github/workflows/ci.yml");
        Tick();
        Assert.Contains("Разрешить пути", Py.Str(Task("a")["human_action"]));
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
