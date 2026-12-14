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
