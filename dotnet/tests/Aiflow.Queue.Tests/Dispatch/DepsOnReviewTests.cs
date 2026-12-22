using System.Text.Json.Nodes;
using static Aiflow.Queue.Prompts.Prompts;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>
/// The planner of a dependent task starts when its dependency goes to review (the planning gate); everything that
/// changes code waits for the merge (the work gate).
/// </summary>
public sealed class DepsOnReviewTests : ProjectCase
{
    /// <summary>The dependency "a" in the given state (with PR #5) and the dependent task "b".</summary>
    private void Pair(string depState, JsonObject? fields = null)
    {
        Add("a", new JsonObject { ["state"] = depState, ["pr"] = 5, ["title"] = "Tag colors" });
        var b = new JsonObject { ["depends_on"] = new JsonArray("a") };
        foreach (var (key, value) in fields ?? [])
        {
            b[key] = value?.DeepClone();
        }

        Add("b", b);
    }

    private void Merge(string tid) => Patch(tid, new JsonObject { ["state"] = "merged", ["cleaned"] = true });

    [Theory]
    [InlineData("ready", "planning")]
    [InlineData("in_review", "planning")]
    [InlineData("in_progress", "new")]
    [InlineData("plan_review", "new")]
    public void PlannerStartsWhenTheDependencyGoesToReview(string depState, string expected)
    {
        Pair(depState);
        Patch("a", new JsonObject { ["hold"] = true });
        Tick();
        Assert.Equal(expected, State("b"));
    }

    [Fact]
    public void PlannerPromptTellsTheDependencyIsInReview()
    {
        Pair("in_review");
        Patch("a", new JsonObject { ["hold"] = true });
        Tick();
        var prompt = JsonRead.Str(LastLaunched["prompt"]);
        Assert.Contains("- a: Tag colors (not merged yet, PR #5 in review)", prompt, StringComparison.Ordinal);
        Assert.Contains("gh pr diff 5", prompt, StringComparison.Ordinal);
        Assert.Contains("Do not do this task yourself", prompt, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ask", "discussing")]
    [InlineData("discuss", "discussing")]
    public void TalkStartsWhenTheDependencyGoesToReview(string kind, string expected)
    {
        Pair("plan_review", new JsonObject { ["kind"] = kind });
        Patch("a", new JsonObject { ["hold"] = true });
        Tick();
        Assert.Equal("new", State("b"));
        Patch("a", new JsonObject { ["state"] = "in_review" });
        Tick();
        Assert.Equal(expected, State("b"));
    }

    [Fact]
    public void AskPromptHasTheDependencies()
    {
        Pair("in_review", new JsonObject { ["kind"] = "ask" });
        Assert.Contains("not merged yet, PR #5 in review", AskPrompt(Store, Task("b"), Store.Config()), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("goal", null, "goal_working")]
    [InlineData("task", true, "in_progress")]
    public void WorkWaitsForTheMerge(string kind, bool? direct, string expected)
    {
        var fields = new JsonObject { ["kind"] = kind };
        if (direct is not null)
        {
            fields["direct"] = direct;
        }

        Pair("in_review", fields);
        Patch("a", new JsonObject { ["hold"] = true });
        Tick();
        Assert.Equal("new", State("b"));
        Assert.Empty(Claude.Launched); // no planner for a goal or a task without a plan
        Merge("a");
        Tick();
        Assert.Equal(expected, State("b"));
    }

    [Fact]
    public void ApprovedTaskWaitsForTheMerge()
    {
        Pair("in_review", new JsonObject { ["state"] = "approved", ["pr"] = 3, ["plan_approved"] = true });
        Patch("a", new JsonObject { ["hold"] = true });
        Tick();
        Assert.Equal("approved", State("b"));
        Merge("a");
        Tick();
        Assert.Equal("in_progress", State("b"));
    }

    /// <summary>The planner of "b" runs while "a" is in review.</summary>
    private void PlannerAtReview()
    {
        Pair("in_review");
        Patch("a", new JsonObject { ["hold"] = true });
        Tick();
        Assert.Equal("planning", State("b"));
    }

    [Fact]
    public void DelegateWaitsForTheMerge()
    {
        PlannerAtReview();
        Report("b", "planner", "delegate", summary: "мелочь", details: "поправь README.md:3");
        Tick();
        Assert.Equal("new", State("b"));
        Assert.True(JsonRead.Truthy(Task("b")["direct"]));
        var launched = Claude.Launched.Count;
        Tick();
        Assert.Equal(launched, Claude.Launched.Count);
        Merge("a");
        Tick();
        Assert.Equal("in_progress", State("b"));
        Assert.Contains("поправь README.md:3", JsonRead.Str(LastLaunched["prompt"]), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("self_execute")]
    [InlineData("ready_for_review")]
    public void PlannerCannotDoTheTaskItselfBeforeTheMerge(string status)
    {
        PlannerAtReview();
        var resumed = Claude.Resumed.Count;
        Report("b", "planner", status, pr: status == "ready_for_review" ? 9 : null);
        Tick();
        Assert.Equal("planning", State("b"));
        Assert.Equal(resumed + 1, Claude.Resumed.Count);
        Assert.Contains("was refused", LastResumed, StringComparison.Ordinal);
        Assert.Null(Task("b")["pr"]);
    }

    [Fact]
    public void BlockedPlannerWaitsForTheMergeNotForTheReview()
    {
        PlannerAtReview();
        Report("b", "planner", "blocked", summary: "жду a");
        Tick();
        Assert.Equal("new", State("b"));
        Assert.True(JsonRead.Truthy(Task("b")["deps_wait_merge"]));
        var launched = Claude.Launched.Count;
        Tick();
        Assert.Equal(launched, Claude.Launched.Count); // a is still in review: no new planner
        Merge("a");
        Tick();
        Assert.Equal("planning", State("b"));
        Assert.Equal(launched + 1, Claude.Launched.Count);
        Assert.Null(Task("b")["deps_wait_merge"]);
    }

    [Fact]
    public void RetryOfAPlanningTaskUsesThePlanningGate()
    {
        PlannerAtReview();
        Report("b", "planner", "error", summary: "сбой");
        Tick();
        Assert.Equal("needs_human", State("b"));
        Patch("b", new JsonObject { ["deps_wait_merge"] = true });
        Store.Command(new JsonObject { ["cmd"] = "retry", ["id"] = "b" });
        Tick();
        Assert.Equal("planning", State("b"));
        Assert.Null(Task("b")["deps_wait_merge"]);
    }

    [Fact]
    public void RetryWaitsWhileTheDependencyIsNotInReview()
    {
        PlannerAtReview();
        Report("b", "planner", "error", summary: "сбой");
        Tick();
        Assert.Equal("needs_human", State("b"));
        Patch("a", new JsonObject { ["state"] = "in_progress" });
        var resumed = Claude.Resumed.Count;
        Store.Command(new JsonObject { ["cmd"] = "retry", ["id"] = "b" });
        var events = Tick();
        Assert.Equal("new", State("b"));
        Assert.Equal(resumed, Claude.Resumed.Count);
        Assert.Contains("deps", Kinds(events));
    }

    [Theory]
    [InlineData("planning")]
    [InlineData("plan_check")]
    [InlineData("plan_review")]
    public void CancelledDependencyGoesToTheHumanWhilePlanning(string state)
    {
        Pair("cancelled", new JsonObject { ["state"] = state, ["pr"] = 3 });
        Patch("a", new JsonObject { ["cleaned"] = true });
        Gh.AddPr(3, "b");
        Tick();
        Assert.Equal("needs_human", State("b"));
        Assert.Contains("a", JsonRead.Str(Task("b")["human_reason"]), StringComparison.Ordinal);
    }

    [Fact]
    public void DepsNoteOfAMergedDependencyIsUnchanged()
    {
        Pair("merged");
        var note = DepsNote(Store, Task("b"));
        Assert.Contains("- a: Tag colors (merged PR #5)", note, StringComparison.Ordinal);
        Assert.Contains("they are finished", note, StringComparison.Ordinal);
        Assert.DoesNotContain("Do not do this task yourself", note, StringComparison.Ordinal);
    }

    [Fact]
    public void SetAfterForgetsTheWaitForTheMerge()
    {
        Add("c");
        Pair("in_review", new JsonObject { ["deps_wait_merge"] = true });
        SetAfter(Store, "b", "c");
        Assert.Null(Task("b")["deps_wait_merge"]);
    }
}
