using System.Text.Json.Nodes;

namespace Aiflow.View.Tests;

/// <summary>The state word of a goal on the board: what its session does now.</summary>
public sealed class GoalStateTests
{
    private static JsonObject Goal(string state, string? code = null)
    {
        var history = new JsonArray();
        if (code is not null)
        {
            history.Add(new JsonObject { ["to"] = "needs_human", ["code"] = code });
        }

        return new JsonObject { ["id"] = "g", ["kind"] = "goal", ["state"] = state, ["history"] = history };
    }

    [Theory]
    [InlineData("new", "deciding")]
    [InlineData("approved", "deciding")]
    [InlineData("goal_working", "deciding")]
    [InlineData("goal_waiting", "waiting")]
    [InlineData("done", "reached")]
    [InlineData("merged", "reached")]
    [InlineData("cancelled", "stopped")]
    [InlineData("needs_human", "human")]
    public void State_follows_the_goal(string state, string expected) =>
        Assert.Equal(expected, ViewState.GoalState(Goal(state), null));

    [Fact]
    public void Rounds_that_ran_out_are_not_a_question()
    {
        Assert.Equal("out", ViewState.GoalState(Goal("needs_human", "goal_rounds"), "круги кончились"));
        Assert.Equal("human", ViewState.GoalState(Goal("needs_human", "session_blocked"), "вопрос"));
    }

    [Fact]
    public void Stop_that_the_queue_retries_does_not_wait_for_the_human()
    {
        var goal = Goal("needs_human", "tool");
        goal["goal_stop"] = new JsonObject { ["by"] = "queue" };
        Assert.Equal("deciding", ViewState.GoalState(goal, null));
        goal["hold"] = true;
        Assert.Equal("human", ViewState.GoalState(goal, null));
    }

    [Fact]
    public void A_question_of_a_working_goal_session_waits_for_the_human() =>
        Assert.Equal("human", ViewState.GoalState(Goal("goal_working"), "Строить на вчерашних данных?"));
}
