using System.Text.Json.Nodes;

namespace Aiflow.Core.Tests;

/// <summary>External events → the session of a task (<c>test_events.py</c>, class <c>Events</c>).</summary>
public sealed class EventsTests : IDisposable
{
    private readonly TempProject _p = new();

    private string Home => Path.Combine(_p.Tmp, "home");

    public void Dispose() => _p.Dispose();

    [Fact]
    public void TaskBranchPathAndPortFindTheirTask()
    {
        foreach (var tid in new[] { "a", "b", "c", "d" })
        {
            Add(tid, "session");
        }

        AiflowJson.Write(ServeFile.ServePath(_p.Store, "d"), new JsonObject { ["web"] = new JsonObject { ["port"] = 5190 } });
        Assert.Equal("a", Task(Submit(new JsonObject { ["task"] = "a" })));
        Assert.Equal("b", Task(Submit(new JsonObject { ["branch"] = "ai/b" })));
        Assert.Equal("c", Task(Submit(new JsonObject { ["path"] = Path.Combine(_p.Root, ".claude", "worktrees", "c", "src") })));
        Assert.Equal("d", Task(Submit(new JsonObject { ["port"] = 5190 })));
        Assert.Equal("d", Task(Submit(new JsonObject { ["port"] = "5190" })));
        Assert.False(Ok(Submit(new JsonObject { ["port"] = 5191 }))); // four interactive tasks: nothing to guess from
    }

    [Fact]
    public void SingleInteractiveTaskIsTheFallback()
    {
        Add("live", "session");
        Add("plain", "task");
        Assert.Equal("live", Task(Submit(new JsonObject { ["port"] = 1234 })));
        Assert.False(Ok(Submit(new JsonObject { ["port"] = 1234, ["fallback"] = false })));
        Assert.False(Ok(Submit(new JsonObject { ["task"] = "nope" }))); // a named task is not replaced by another
    }

    [Fact]
    public void EventOlderThanTheTaskOrAFinishedTaskGetsNothing()
    {
        Add("live", "session");
        var hourAgo = (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0 - 3600) * 1000;
        Assert.False(Ok(Submit(new JsonObject { ["task"] = "live", ["created"] = hourAgo })));
        Assert.False(Ok(Submit(new JsonObject { ["task"] = "live", ["created"] = "2020-01-01T00:00:00+00:00" })));
        var t = _p.Store.Task("live")!;
        t["state"] = "done";
        _p.Store.SaveTask(t);
        Assert.False(Ok(Submit(new JsonObject { ["task"] = "live" })));
    }

    [Fact]
    public void RepeatOfAKeyIsNotDelivered()
    {
        Add("live", "session");
        Assert.True(Ok(Submit(new JsonObject { ["task"] = "live", ["source"] = "ci", ["key"] = "run-1" })));
        Assert.True(Submit(new JsonObject { ["task"] = "live", ["source"] = "ci", ["key"] = "run-1" })["duplicate"]!.GetValue<bool>());
        Assert.False(Submit(new JsonObject { ["task"] = "live", ["source"] = "lint", ["key"] = "run-1" }).ContainsKey("duplicate"));
        var amends = _p.Store.PendingCommands().Select(c => c!).Where(c => (string?)c["cmd"] == "amend").ToList();
        Assert.Equal(["ci", "lint"], amends.Select(c => (string)c["source"]!));
        Assert.All(amends, c => Assert.Equal("сделай кнопку синей", (string)c["text"]!));
        Assert.All(amends, c => Assert.Equal("live", (string)c["id"]!));
    }

    [Fact]
    public void AliasesAreSeenToo()
    {
        Add("live", "session");
        var ev = new JsonObject { ["task"] = "live", ["source"] = "ci", ["key"] = "run-1", ["aliases"] = new JsonArray("job-7") };
        Assert.True(Ok(Submit(ev)));
        Assert.True(Events.WasSeen(Home, "ci:job-7"));
        Assert.True(Submit(new JsonObject { ["task"] = "live", ["source"] = "ci", ["key"] = "job-7" })["duplicate"]!.GetValue<bool>());
    }

    [Fact]
    public void EmptyTextIsRefused()
    {
        Add("live", "session");
        var result = Events.Submit([_p.Root], new JsonObject { ["text"] = "  ", ["task"] = "live" }, Home);
        Assert.Equal("empty text", (string)result["error"]!);
    }

    [Fact]
    public void WakeIsCalledAfterADelivery()
    {
        Add("live", "session");
        var woken = 0;
        var result = Events.Submit([_p.Root], new JsonObject { ["text"] = "x", ["task"] = "live" }, Home, () => woken++);
        Assert.Equal(1, woken);
        Assert.Equal(RealPath.Pure(_p.Root), (string)result["project"]!);
        Events.Submit([_p.Root], new JsonObject { ["text"] = "x", ["task"] = "nope" }, Home, () => woken++);
        Assert.Equal(1, woken);
    }

    [Fact]
    public void ProjectIsTheFolderOrItsName()
    {
        Add("live", "session");
        Assert.True(Ok(Submit(new JsonObject { ["task"] = "live", ["project"] = _p.Root + Path.DirectorySeparatorChar })));
        Assert.True(Ok(Submit(new JsonObject { ["task"] = "live", ["project"] = "repo" })));
        Assert.False(Ok(Submit(new JsonObject { ["task"] = "live", ["project"] = "other" })));
    }

    [Fact]
    public void RelativePathNamesNoTask()
    {
        Add("a", "session");
        Add("b", "session");
        Assert.False(Ok(Submit(new JsonObject { ["path"] = Path.Combine(".claude", "worktrees", "a") })));
    }

    [SkippableFact]
    public void PathThroughALinkedFolderFindsTheTask()
    {
        Add("a", "session");
        Add("b", "session");
        var worktree = Path.Combine(_p.Root, ".claude", "worktrees", "a");
        Directory.CreateDirectory(Path.Combine(worktree, "src"));
        var link = Path.Combine(_p.Tmp, "link");
        Skip.IfNot(MakeLink(link, worktree), "neither a symbolic link nor a junction can be created here");
        try
        {
            Assert.Equal("a", Task(Submit(new JsonObject { ["path"] = Path.Combine(link, "src", "App.tsx") })));
        }
        finally
        {
            Directory.Delete(link); // the link only: a recursive delete of the folder refuses a junction
        }
    }

    // a symbolic link; on Windows without the privilege for it, a junction (mklink /J needs no rights)
    private static bool MakeLink(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            if (!OperatingSystem.IsWindows())
            {
                return false;
            }
        }

        var r = ProcessRunner.RunTree(["cmd", "/c", "mklink", "/J", link, target], timeoutSeconds: 30);
        return r.ExitCode == 0 && new DirectoryInfo(link).LinkTarget is not null;
    }

    [Fact]
    public void CreatedTsReadsMillisecondsSecondsAndIso()
    {
        Assert.Equal(1_700_000_000.5, Events.CreatedTs(JsonValue.Create(1_700_000_000_500L)));
        Assert.Equal(1_700_000_000.0, Events.CreatedTs(JsonValue.Create(1_700_000_000)));
        Assert.Equal(0.0, Events.CreatedTs(JsonValue.Create("1970-01-01T00:00:00Z")));
        Assert.Null(Events.CreatedTs(JsonValue.Create(true)));
        Assert.Null(Events.CreatedTs(JsonValue.Create(0)));
        Assert.Null(Events.CreatedTs(JsonValue.Create("вчера")));
        Assert.Null(Events.CreatedTs(null));
    }

    [Fact]
    public void SeenKeyNeedsAKey()
    {
        Assert.Equal("notify:7", Events.SeenKey(new JsonObject { ["key"] = 7 }));
        Assert.Equal("ci:run", Events.SeenKey(new JsonObject { ["key"] = "run", ["source"] = "ci" }));
        Assert.Null(Events.SeenKey(new JsonObject { ["key"] = "" }));
        Assert.Null(Events.SeenKey(new JsonObject { ["source"] = "ci" }));
    }

    private static bool Ok(JsonObject result) => result["ok"]!.GetValue<bool>();

    private static string? Task(JsonObject result) => (string?)result["task"];

    private void Add(string tid, string kind) =>
        _p.Store.SaveTask(TaskIntake.NormalizeTask(new JsonObject { ["id"] = tid, ["text"] = "x", ["kind"] = kind }));

    private JsonObject Submit(JsonObject ev)
    {
        ev["text"] = "сделай кнопку синей";
        return Events.Submit([_p.Root], ev, Home);
    }
}
