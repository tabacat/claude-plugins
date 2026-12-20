using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Tests.Hooks;

/// <summary><c>aiflow hook session-end</c>: the end of a turn of a queue session wakes the service, other sessions do not.</summary>
public sealed class SessionEndHookTests : HookCase
{
    private readonly FileLock _monitor;

    public SessionEndHookTests()
    {
        _monitor = new FileLock(Path.Combine(Store.Runs, "monitor.lock")); // the service runs the passes
        Assert.True(_monitor.Acquire());
    }

    public override void Dispose()
    {
        _monitor.Release();
        base.Dispose();
    }

    private string Worktree(string tid) => Path.Combine(Root, ".claude", "worktrees", tid);

    private void Stop(string cwd, string? sid = null, string evt = "Stop")
    {
        var payload = new JsonObject { ["hook_event_name"] = evt, ["cwd"] = cwd };
        if (sid is not null)
        {
            payload["session_id"] = sid;
        }

        Assert.Null(Hook("session-end", payload)); // never prints
    }

    [Fact]
    public void SessionInTheWorktreeOfATaskWakesTheProjectBeforeItsFullIdIsKnown()
    {
        Add("a", new JsonObject
        {
            ["state"] = "in_progress",
            ["sessions"] = new JsonObject { ["worker"] = new JsonArray(new JsonObject { ["id"] = "bg-short", ["session_id"] = null }) },
        });
        Stop(Worktree("a"), SessionId);
        Stop(Path.Combine(Worktree("a"), "src"), SessionId, "SessionEnd"); // a folder inside the worktree
        Assert.Equal([PanelLinksKey, PanelLinksKey], Pokes);
    }

    [Fact]
    public void SessionWithAMatchingFullIdWakesFromAnotherFolder()
    {
        Add("a", new JsonObject
        {
            ["state"] = "in_progress",
            ["sessions"] = new JsonObject { ["worker"] = new JsonArray(new JsonObject { ["id"] = "bg-short", ["session_id"] = SessionId }) },
        });
        Stop(Root, SessionId);
        Assert.Single(Pokes);
    }

    [Fact]
    public void UnknownSessionAndTerminalTaskDoNotWake()
    {
        Add("a", new JsonObject
        {
            ["state"] = "in_progress",
            ["sessions"] = new JsonObject { ["worker"] = new JsonArray(new JsonObject { ["id"] = "bg-short", ["session_id"] = SessionId }) },
        });
        Add("done", new JsonObject { ["state"] = "merged" });
        Stop(Root, "another-session");
        Stop(Worktree("done"), "another-session");
        Stop(Root);
        Assert.Empty(Pokes);
    }

    [Fact]
    public void NoServiceOrNoRepositoryDoesNotWake()
    {
        Add("a", new JsonObject { ["state"] = "in_progress" });
        Stop(Path.Combine(Elsewhere, "not-a-project")); // outside the project
        Assert.Empty(Pokes);
        _monitor.Release();
        Stop(Worktree("a"));
        Assert.Empty(Pokes);
        Assert.True(_monitor.Acquire());
    }

    private string PanelLinksKey => Aiflow.Core.PanelLinks.ProjectKey(Root);
}
