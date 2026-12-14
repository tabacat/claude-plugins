using System.Text.Json.Nodes;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>
/// <c>Misc</c> of <c>test_dispatcher.py</c>: the sessions of a finished task stay for <c>session_keep_days</c>. The
/// panel half of <c>test_session_of_a_task_done_without_pr_stays_to_be_read</c> (build_state) is ported by
/// dotnet-view-state.
/// </summary>
public sealed class FinishTests : ProjectCase
{
    private const double Day = 24 * 60;

    private void Merged()
    {
        Add("a", new JsonObject
        {
            ["state"] = "merged",
            ["pr"] = 1,
            ["sessions"] = new JsonObject
            {
                ["planner"] = new JsonArray(new JsonObject { ["id"] = "p-a" }),
                ["worker"] = new JsonArray(new JsonObject { ["id"] = "w-a" }),
            },
        });
        foreach (var sid in new[] { "p-a", "w-a" })
        {
            Claude.Sessions[sid] = new JsonObject { ["id"] = sid, ["name"] = sid, ["state"] = "done", ["sessionId"] = "uuid-" + sid };
        }
    }

    [Fact]
    public void SessionsOfAMergedTaskStayToo()
    {
        Merged();
        Tick();
        Assert.Empty(Claude.Removed);
        Assert.False(Task("a").ContainsKey("cleaned"));
        Patch("a", new JsonObject { ["state_at"] = Ago(15 * Day) });
        Tick();
        Assert.Equal(["p-a", "w-a"], Claude.Removed);
    }

    [Fact]
    public void KeepDaysZeroNeverRemovesSessions()
    {
        PyJson.Write(Path.Combine(Store.Runs, "config.json"), new JsonObject { ["session_keep_days"] = 0 });
        Merged();
        Patch("a", new JsonObject { ["state_at"] = Ago(400 * Day) });
        Tick();
        Assert.Empty(Claude.Removed);
    }

    [Fact]
    public void SessionOfATaskDoneWithoutPrStaysToBeRead()
    {
        Add("a");
        Tick();
        var sid = Sid("a", "planner");
        Report("a", "planner", "done", summary: "обзор готов");
        Tick();
        Tick();
        Assert.Equal("done", State("a"));
        Assert.Empty(Claude.Removed);
        Patch("a", new JsonObject { ["state_at"] = Ago(15 * Day) });
        Tick();
        Assert.Equal([sid], Claude.Removed);
        Assert.True(Py.Truthy(Task("a")["cleaned"]));
    }

    /// <summary><c>SettleWaitingSessions.test_waiting_sessions_of_a_finished_task_are_closed</c>.</summary>
    [Fact]
    public void WaitingSessionsOfAFinishedTaskAreClosed()
    {
        Merged();
        Claude.Sessions["p-a"]!["state"] = "blocked";
        Tick();
        Assert.Equal("stopped", Py.Str(Claude.Sessions["p-a"]!["state"]));
        Assert.Empty(Claude.Removed);
    }
}
