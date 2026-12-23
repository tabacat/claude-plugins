using System.Text.Json.Nodes;
using Aiflow.Queue.Dispatch;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>A session that waits for the user's answer to a question of the card in its chat.</summary>
public sealed class QuestionTests : ProjectCase
{
    private const string Question = "Синий или зелёный?";

    [Fact]
    public void AWaitingPlannerHoldsNoSlotAndTheUserIsTold()
    {
        SetConfig(new JsonObject { ["concurrency"] = 1 });
        Add("a");
        Tick();
        Add("b");
        Asks("a");

        var events = Tick();

        Assert.Contains(Question, Assert.Single(Texts(events, "needs_input")));
        Assert.True(JsonRead.Truthy(Task("a")["waits"]!["ask"]));
        Assert.Equal(Question, JsonRead.Str(Task("a")["waits"]!["text"]));
        Assert.Contains("planner: b", Claude.Launched.Select(x => JsonRead.Str(x["name"])));
        Assert.Contains(Question, JsonRead.Str(LiveRow()["needs"]));

        Claude.Sessions[Sid("a", "planner")]["state"] = "working";
        Tick();
        Assert.Null(Task("a")["waits"]);
    }

    [Fact]
    public void ThePlanCheckWaitsForTheAnswer()
    {
        SetConfig(new JsonObject { ["plan_check"] = "advisory" });
        Add("a");
        Tick();
        Gh.AddPr(7, "a");
        Report("a", "planner", "plan_ready", 7, complexity: "complex");
        Claude.FinishTurn(Sid("a", "planner"));
        Tick();
        Tick();
        AiflowJson.Write(Store.PlanReviewPath("a"), new JsonObject
        {
            ["status"] = "findings",
            ["findings"] = new JsonArray(new JsonObject { ["severity"] = "question", ["text"] = "а так?" }),
        });
        Tick();
        var t = Task("a");
        t["plan_check"]!["asked_at"] = Ago(100);
        Store.SaveTask(t);
        Asks("a");

        var events = Tick();

        Assert.Equal("plan_check", State("a"));
        Assert.Contains(Question, Assert.Single(Texts(events, "needs_input")));
        Assert.Contains(Question, JsonRead.Str(LiveRow()["needs"]));

        Report("a", "planner", "plan_ready", 7);
        Claude.FinishTurn(Sid("a", "planner"));
        Tick();
        Assert.Equal("plan_review", State("a"));
    }

    [Fact]
    public void AQuestionInPlanReviewIsToldAndAnAmendmentReachesThePlanner()
    {
        ToPlanReview("a", 7);
        Asks("a");

        var events = Tick();

        Assert.Contains(Question, Assert.Single(Texts(events, "needs_input")));
        var t = Task("a");
        NewDispatcher().AddAmendment(t, "и ещё README", "cli");
        Store.SaveTask(t);
        Tick();
        Assert.Contains("и ещё README", LastResumed);
    }

    [Fact]
    public void InAGoalTheQueueAnswersThatNobodyWill()
    {
        Add("a", new JsonObject { ["goal"] = "g" });
        Tick();
        Asks("a");

        var events = Tick();

        Assert.Contains("Nobody will answer the question", LastResumed);
        Assert.Empty(Texts(events, "needs_input"));
        Assert.Null(Task("a")["waits"]);
    }

    private void Asks(string tid)
    {
        var session = Claude.Sessions[Sid(tid, "planner")];
        session["state"] = "blocked";
        session["question"] = Question;
        session["waitingFor"] = Question + " [синий / зелёный]";
    }
}
