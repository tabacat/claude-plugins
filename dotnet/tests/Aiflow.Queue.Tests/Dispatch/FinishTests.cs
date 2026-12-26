using System.Text.Json.Nodes;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>The sessions of a finished task stay for <c>session_keep_days</c>.</summary>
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
                ["planner"] = new JsonArray(new JsonObject { ["id"] = FakeClaude.Sid(7) }),
                ["worker"] = new JsonArray(new JsonObject { ["id"] = WorkerSid("a") }),
            },
        });
        foreach (var sid in new[] { FakeClaude.Sid(7), WorkerSid("a") })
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
        Assert.Equal([FakeClaude.Sid(7), WorkerSid("a")], Claude.Removed);
    }

    [Fact]
    public void KeepDaysZeroNeverRemovesSessions()
    {
        AiflowJson.Write(Path.Combine(Store.Runs, "config.json"), new JsonObject { ["session_keep_days"] = 0 });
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
        Claude.FinishTurn(sid);
        Tick();
        Tick();
        Assert.Equal("done", State("a"));
        Assert.Empty(Claude.Removed);
        Assert.Equal("обзор готов", JsonRead.Str(Row()["answer"]));
        Patch("a", new JsonObject { ["state_at"] = Ago(15 * Day) });
        Claude.FinishTurn(sid, minutesAgo: 15 * Day);
        Tick();
        Assert.Equal([sid], Claude.Removed);
        Assert.True(JsonRead.Truthy(Task("a")["cleaned"]));
    }

    private string DoneTask()
    {
        Add("a");
        Tick();
        Report("a", "planner", "done", summary: "обзор готов");
        Tick();
        Assert.Equal("done", State("a"));
        return JsonRead.Str(Task("a")["report_seen"]);
    }

    [Fact]
    public void DoneTaskWithANewPlanReportGoesBackIntoWork()
    {
        var seen = DoneTask();
        Patch("a", new JsonObject { ["state_at"] = Ago(5) });
        Gh.AddPr(7, "a", body: FakeGh.Plan);
        Report("a", "planner", "plan_ready", 7, summary: "план");
        Tick();
        Assert.Contains(State("a"), new[] { "plan_check", "plan_review" });
        Assert.NotEqual(seen, JsonRead.Str(Task("a")["report_seen"]));
        Assert.DoesNotContain("done", Task("a")["notified"]!.AsArray().Select(JsonRead.Str));
    }

    [Fact]
    public void DoneTaskWithANewWorkerReportGoesToReady()
    {
        DoneTask();
        Patch("a", new JsonObject { ["state_at"] = Ago(5) });
        Gh.AddPr(7, "a", body: FakeGh.Plan);
        Gh.Prs[7]["isDraft"] = false;
        Report("a", "worker", "ready_for_review", 7, summary: "готово");
        Tick();
        Assert.Contains(State("a"), new[] { "ready", "in_review" });
    }

    [Fact]
    public void ReopenedTaskKeepsADroppedWorktreeMarkAndForgetsAPendingDrop()
    {
        DoneTask();
        Patch("a", new JsonObject
        {
            ["state_at"] = Ago(5 * 60),
            ["worktree_dropped"] = "2026-01-01T00:00:00+00:00",
            ["worktree_drop"] = new JsonObject { ["at"] = Time.Iso() },
        });
        Gh.AddPr(7, "a", body: FakeGh.Plan);
        Report("a", "planner", "plan_ready", 7, summary: "план");
        Tick();
        Assert.NotEqual("done", State("a"));
        Assert.True(JsonRead.Truthy(Task("a")["worktree_dropped"]));
        Assert.False(Task("a").ContainsKey("worktree_drop"));
    }

    [Fact]
    public void DoneTaskStaysDoneOnARepeatedDoneOrTheSameReport()
    {
        DoneTask();
        Patch("a", new JsonObject { ["state_at"] = Ago(5) });
        Tick();
        Assert.Equal("done", State("a")); // the same rid as report_seen
        Report("a", "planner", "done", summary: "ещё раз");
        Tick();
        Assert.Equal("done", State("a"));
    }

    [Theory]
    [InlineData("merged")]
    [InlineData("cancelled")]
    public void FinishedTaskOtherThanDoneIgnoresANewReport(string state)
    {
        Add("a", new JsonObject { ["state"] = state, ["state_at"] = Ago(5) });
        Report("a", "planner", "plan_ready", 7, summary: "план");
        Tick();
        Assert.Equal(state, State("a"));
    }

    /// <summary>
    /// One <c>amend_lost</c> event with the texts of the amendments that did not reach the task; a delivered or a moved
    /// amendment is not in it.
    /// </summary>
    [Fact]
    public void CancelledTaskNamesItsUndeliveredAmendments()
    {
        Add("a", new JsonObject
        {
            ["state"] = "cancelled",
            ["pr"] = 1,
            ["amendments"] = new JsonArray(
                Amendment(1, "добавить тест", delivered: false),
                Amendment(2, "уже дошло", delivered: true),
                Amendment(3, "вынесено", delivered: false, moved: true)),
        });
        var lost = Tick().Where(e => JsonRead.Str(e["kind"]) == "amend_lost").ToList();
        var text = Assert.Single(lost)["text"]!.ToString();
        Assert.Contains("добавить тест", text);
        Assert.Contains("№1", text);
        Assert.DoesNotContain("уже дошло", text);
        Assert.DoesNotContain("вынесено", text);
        Assert.True(JsonRead.Truthy(Task("a")["amend_lost_told"]));
        Assert.True(JsonRead.Truthy(Task("a")["cleaned"]));
        Patch("a", new JsonObject { ["cleaned"] = null });
        Assert.DoesNotContain(Tick(), e => JsonRead.Str(e["kind"]) == "amend_lost"); // said once
    }

    private static JsonObject Amendment(int n, string text, bool delivered, bool moved = false)
    {
        var a = new JsonObject
        {
            ["n"] = n,
            ["at"] = "2026-01-01T00:00:00+00:00",
            ["text"] = text,
            ["source"] = "panel",
            ["author"] = null,
            ["delivered_at"] = delivered ? "2026-01-01T00:01:00+00:00" : null,
        };
        if (moved)
        {
            a["moved_to"] = "b";
        }

        return a;
    }

    [Fact]
    public void PlannerQuestionIsClosedWhenThePlanIsApproved()
    {
        ToPlanReview("a", 1);
        var sid = Sid("a", "planner");
        Claude.Sessions[sid]["state"] = "blocked"; // ended its turn with "approve the plan"
        Gh.AddLabel(1, "plan-approved");
        Tick();
        Assert.Equal("stopped", JsonRead.Str(Claude.Sessions[sid]["state"]));
        Assert.Empty(Claude.Removed); // the conversation stays
    }

    [Fact]
    public void WaitingSessionsOfAFinishedTaskAreClosed()
    {
        Merged();
        Claude.Sessions[FakeClaude.Sid(7)]!["state"] = "blocked";
        Tick();
        Assert.Equal("stopped", JsonRead.Str(Claude.Sessions[FakeClaude.Sid(7)]!["state"]));
        Assert.Empty(Claude.Removed);
    }

    [Theory]
    [InlineData(false, "blocked")]
    [InlineData(true, "stopped")] // nobody watches the tasks of a goal
    public void AQuestionInTheChatOfAFinishedTaskWaitsForTheUser(bool inGoal, string expected)
    {
        Merged();
        if (inGoal)
        {
            Patch("a", new JsonObject { ["goal"] = "g" });
        }

        var session = Claude.Sessions[FakeClaude.Sid(7)]!;
        session["state"] = "blocked";
        session["question"] = "Синий или зелёный?";
        session["waitingFor"] = "Синий или зелёный?";
        Tick();
        Tick();
        Assert.Equal(expected, JsonRead.Str(Claude.Sessions[FakeClaude.Sid(7)]!["state"]));
    }

    [Fact]
    public void ASessionWithAnOpenQuestionOutlivesTheKeepDaysAndSoDoesTheReply()
    {
        Merged();
        Patch("a", new JsonObject { ["state_at"] = Ago(15 * Day) });
        var session = Claude.Sessions[FakeClaude.Sid(7)]!;
        session["state"] = "blocked";
        session["waitingFor"] = "Синий или зелёный?";
        session["updatedAt"] = Ago(15 * Day);
        Tick();
        Assert.Equal([WorkerSid("a")], Claude.Removed); // only the one that asks nothing
        Assert.False(JsonRead.Truthy(Task("a")["cleaned"]));
        Claude.Sessions.Remove(WorkerSid("a")); // the fake keeps a removed session in its list

        session["state"] = "working"; // the user has answered
        session.Remove("waitingFor");
        Tick();
        session["state"] = "done";
        session["updatedAt"] = Ago(1);
        Tick();
        Assert.Equal([WorkerSid("a")], Claude.Removed); // the reply can be read

        session["updatedAt"] = Ago(15 * Day);
        Tick();
        Assert.Equal([WorkerSid("a"), FakeClaude.Sid(7)], Claude.Removed);
        Assert.True(JsonRead.Truthy(Task("a")["cleaned"]));
    }
}
