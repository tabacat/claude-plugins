using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Queue.Dispatch;

namespace Aiflow.Tests;

/// <summary>The commands that change the queue wake the service of the project that owns the task.</summary>
public sealed class PokeCommandTests : CliCase
{
    private readonly FileLock _monitor;
    private readonly FileLock _libMonitor;
    private readonly string _lib;
    private readonly Store _other;

    private string Key => PanelLinks.ProjectKey(Root);

    private string LibKey => PanelLinks.ProjectKey(_lib);

    public PokeCommandTests()
    {
        _lib = Path.Combine(Tmp, "lib");
        Directory.CreateDirectory(Path.Combine(_lib, ".aiflow"));
        AiflowJson.Write(Path.Combine(_lib, ".aiflow", "config.json"), new JsonObject { ["description"] = "shared packages" });
        AiflowJson.Write(Path.Combine(Env.AiflowHome, "projects.json"), new JsonObject
        {
            ["projects"] = new JsonArray(new JsonObject { ["root"] = Root }, new JsonObject { ["root"] = _lib }),
        });
        _other = new Store(_lib);
        Dispatcher.SeeBase(_other.Root, "master", true, DateTimeOffset.UtcNow);
        Directory.CreateDirectory(_other.Runs);

        _monitor = new FileLock(Path.Combine(Store.Runs, "monitor.lock"));
        Assert.True(_monitor.Acquire());
        _libMonitor = new FileLock(Path.Combine(_other.Runs, "monitor.lock"));
        Assert.True(_libMonitor.Acquire());
    }

    public override void Dispose()
    {
        _monitor.Release();
        _libMonitor.Release();
        base.Dispose();
    }

    private void LibTask(string tid, string state, int? pr = null)
    {
        var t = TaskIntake.NormalizeTask(new JsonObject { ["id"] = tid, ["text"] = "x", ["title"] = "Static covers" });
        t["state"] = state;
        if (pr is not null)
        {
            t["pr"] = pr;
        }

        _other.SaveTask(t);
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
    public void ApproveWakes()
    {
        Add("a", new JsonObject { ["state"] = "plan_review", ["pr"] = 7 });
        Gh.AddPr(7, "a");
        Assert.Equal(0, Run("approve", "a").Code);
        Assert.Equal([Key], Pokes);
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
    public void ACommandWithATaskOfANeighbourWakesTheNeighbour()
    {
        LibTask("x", "new");
        LibTask("p", "plan_review", pr: 7);
        Gh.AddPr(7, "p");
        Add("a");

        Assert.Equal(0, Run("after", "lib/x", "a").Code);
        Assert.Equal([LibKey], Pokes);

        Assert.Equal(0, Run("approve", "lib/p").Code);
        Assert.Equal([LibKey, LibKey], Pokes);

        Assert.Equal(0, Run("model", "lib/x", "--worker", "sonnet").Code);
        Assert.Equal([LibKey, LibKey, LibKey], Pokes);
    }

    [Fact]
    public void CancelOfTwoProjectsWakesEachOwner()
    {
        LibTask("x", "new");
        Add("a");
        Assert.Equal(0, Run("cancel", "lib/x", "a").Code);
        Assert.Equivalent(new[] { Key, LibKey }, Pokes);
        Assert.Equal(2, Pokes.Count);
    }

    [Fact]
    public void EnqueueIntoANeighbourWakesTheNeighbourOnly()
    {
        var (code, _, stderr) = Run("enqueue", "--project", "lib", WriteTasks(new JsonObject { ["id"] = "y", ["text"] = "y" }));
        Assert.True(code == 0, stderr);
        Assert.Equal([LibKey], Pokes);
    }

    [Fact]
    public void NoMonitorMeansNoWake()
    {
        _monitor.Release();
        Add("a");
        Add("b");
        Add("p", new JsonObject { ["state"] = "plan_review", ["pr"] = 7 });
        Gh.AddPr(7, "p");
        Add("m", new JsonObject
        {
            ["state"] = "in_progress",
            ["amendments"] = new JsonArray(new JsonObject { ["n"] = 1, ["text"] = "x" }),
        });
        Assert.Equal(0, Run("after", "b", "a").Code);
        Assert.Equal(0, Run("model", "a", "--worker", "sonnet").Code);
        Assert.Equal(0, Run("approve", "p").Code);
        Assert.Equal(0, Run("amend", "m", "--moved", "1", "--to", "a").Code);
        Assert.Equal(0, Run("cancel", "b").Code);
        Assert.Empty(Pokes);
        Assert.True(_monitor.Acquire());
    }

    [Fact]
    public void ReviewCommandsPokeWhateverTheirResult()
    {
        // the review itself needs the real repository and gh/opencode, which a test does not have: it ends with an error,
        // and the project is woken all the same, so a result that was written before the error is picked up at once
        Run("review", "--pr", "1");
        Run("review-plan", "--pr", "1");
        Assert.Equal([Key, Key], Pokes);
    }
}
