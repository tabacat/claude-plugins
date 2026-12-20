using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Tests;

/// <summary>The commands that change the queue wake the service of the project that owns the task.</summary>
public sealed class PokeCommandTests : CliCase
{
    private readonly FileLock _monitor;
    private string Key => PanelLinks.ProjectKey(Root);

    public PokeCommandTests()
    {
        _monitor = new FileLock(Path.Combine(Store.Runs, "monitor.lock"));
        Assert.True(_monitor.Acquire());
    }

    public override void Dispose()
    {
        _monitor.Release();
        base.Dispose();
    }

    [Fact]
    public void AfterModelAndCancelWake()
    {
        Add("a");
        Add("b");
        Assert.Equal(0, Run("after", "b", "a").Code);
        Assert.Equal(0, Run("model", "a", "--worker", "sonnet").Code);
        Assert.Equal(0, Run("cancel", "b").Code);
        Assert.Equal([Key, Key, Key], Pokes);
    }

    [Fact]
    public void AmendMovedWakes()
    {
        Add("a", new JsonObject
        {
            ["state"] = "in_progress",
            ["amendments"] = new JsonArray(new JsonObject { ["n"] = 1, ["text"] = "x" }),
        });
        Add("b");
        Assert.Equal(0, Run("amend", "a", "--moved", "1", "--to", "b").Code);
        Assert.Equal([Key], Pokes);
    }

    [Fact]
    public void NoMonitorMeansNoWake()
    {
        _monitor.Release();
        Add("a");
        Add("b");
        Assert.Equal(0, Run("after", "b", "a").Code);
        Assert.Equal(0, Run("cancel", "b").Code);
        Assert.Empty(Pokes);
        Assert.True(_monitor.Acquire());
    }

    [Fact]
    public void ReviewPokesAfterItsResult()
    {
        // the review fails without a PR on the fake gh, but the command still ends through the same path
        Run("review", "--pr", "1");
        Run("review-plan", "--pr", "1");
        Assert.Equal([Key, Key], Pokes);
    }
}
