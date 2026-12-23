using System.Text.Json.Nodes;

namespace Aiflow.Core.Tests;

/// <summary>Who has the stage "interface design", and when a planner may ask for it.</summary>
public sealed class DesignStageTests
{
    private static JsonObject Config(string command = "npm run storybook") =>
        new() { ["ui_preview"] = new JsonObject { ["command"] = command, ["dir"] = " web ", ["notes"] = "" } };

    [Fact]
    public void A_project_has_the_stage_when_its_preview_command_is_set()
    {
        Assert.True(DesignStage.Available(Config()));
        Assert.Equal("web", DesignStage.Dir(Config()));
        Assert.False(DesignStage.Available(Config("  ")));
        Assert.False(DesignStage.Available(Settings.DefaultConfig()));
        Assert.False(DesignStage.Available(new JsonObject { ["ui_preview"] = "npm run storybook" }));
    }

    [Theory]
    [InlineData("task", true)]
    [InlineData("ask", false)]
    [InlineData("discuss", false)]
    [InlineData("session", false)]
    [InlineData("goal", false)]
    public void Only_an_ordinary_task_takes_the_request(string kind, bool taken)
    {
        var t = TaskIntake.NormalizeTask(new JsonObject { ["id"] = "a", ["text"] = "x", ["kind"] = kind, ["design"] = true });

        Assert.Equal(taken, t.ContainsKey("design"));
        Assert.Equal(taken, DesignStage.Pending(t));
    }

    [Fact]
    public void The_stage_is_ahead_until_the_designer_finished_and_never_in_a_goal()
    {
        Assert.True(DesignStage.Pending(new JsonObject { ["design"] = true }));
        Assert.False(DesignStage.Pending(new JsonObject { ["design"] = true, ["design_done_at"] = "2026-12-23T10:00:00+00:00" }));
        Assert.False(DesignStage.Pending(new JsonObject { ["design"] = true, ["goal"] = "g" }));
        Assert.False(DesignStage.Pending([]));
    }

    [Theory]
    [InlineData("planning")]
    [InlineData("discussing")]
    [InlineData("answered")]
    [InlineData("plan_review")]
    public void The_planner_may_ask_before_the_plan_is_approved(string state) =>
        Assert.Null(DesignStage.Refusal(Config(), new JsonObject { ["state"] = state }));

    [Theory]
    [InlineData("""{"state": "planning", "route": "self"}""", "itself")]
    [InlineData("""{"state": "planning", "goal": "g"}""", "goal")]
    [InlineData("""{"state": "goal_working", "kind": "goal"}""", "goal")]
    [InlineData("""{"state": "plan_check"}""", "another model checks the plan")]
    [InlineData("""{"state": "plan_review", "plan_approved": true}""", "already approved")]
    [InlineData("""{"state": "approved"}""", "already approved")]
    [InlineData("""{"state": "in_progress"}""", "only the planner")]
    public void A_refusal_says_why(string task, string reason)
    {
        var old = Environment.GetEnvironmentVariable("AIFLOW_LANG");
        try
        {
            Environment.SetEnvironmentVariable("AIFLOW_LANG", "en");
            Lang.Forget();
            Assert.Contains(reason, DesignStage.Refusal(Config(), (JsonObject)JsonNode.Parse(task)!), StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("AIFLOW_LANG", old);
            Lang.Forget();
        }
    }

    [Fact]
    public void Without_the_setting_the_refusal_names_it() =>
        Assert.Contains("ui_preview", DesignStage.Refusal(Config(string.Empty), new JsonObject { ["state"] = "planning" }), StringComparison.Ordinal);

    [Fact]
    public void A_task_in_the_stage_holds_no_slot_and_its_step_is_planning()
    {
        var t = new JsonObject { ["state"] = "designing", ["design"] = true };
        Assert.True(TaskStates.HoldsNoSlot(t));
        Assert.Equal(TaskStates.Station["planning"], TaskStates.Station["designing"]);
        Assert.False(Deps.PlansEarly(new JsonObject { ["state"] = "new", ["design"] = true })); // the designer writes code
        Assert.True(Deps.PlansEarly(new JsonObject { ["state"] = "new" }));
    }
}
