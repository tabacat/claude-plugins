using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Tests;

/// <summary>
/// One task from the queue to the review, every step a command line through <see cref="Cli.Run"/>: the agents talk to
/// the queue only through these commands.
/// </summary>
public sealed class CliScenarioTests : CliCase
{
    [Fact]
    public void TaskGoesFromTheQueueToTheReview()
    {
        // 1. the coordinator queues the task, the pass starts its planner
        Assert.Equal(0, Run("enqueue", "--no-wait", WriteTasks(new JsonObject { ["id"] = "csv", ["text"] = "Экспорт в CSV" })).Code);
        Assert.Equal("new", State("csv"));
        Assert.Equal(0, Run("tick").Code);
        Assert.Equal("planning", State("csv"));
        Assert.Equal("aiflow:planner", JsonRead.Str(Claude.Launched[^1]["agent"]));

        // 2. the planner opens the PR with the plan and reports
        Gh.AddPr(12, "csv", draft: true);
        Assert.Equal(0, Run("report", "csv", "--role", "planner", "--status", "plan_ready", "--pr", "12", "--summary", "план").Code);
        Claude.FinishTurn(Sid("csv", "planner"));
        Assert.Equal(0, Run("tick").Code);
        Assert.Equal("plan_review", State("csv"));
        Assert.Equal(12, JsonRead.Int(Task("csv")["pr"]));

        // 3. the user approves the plan, the pass starts the worker
        Assert.Equal(0, Run("approve", "csv").Code);
        Assert.Contains("plan-approved", Gh.Labels(12));
        Assert.Equal(0, Run("tick").Code);
        Assert.Equal("in_progress", State("csv"));
        Assert.Equal("aiflow:worker", JsonRead.Str(Claude.Launched[^1]["agent"]));

        // 4. the worker reports the PR ready; the passes take it to the review
        Gh.Prs[12]["isDraft"] = false;
        Assert.Equal(0, Run("report", "csv", "--role", "worker", "--status", "ready_for_review", "--pr", "12", "--summary", "готово").Code);
        Claude.FinishTurn(Sid("csv", "worker"));
        for (var i = 0; i < 5 && State("csv") != "in_review"; i++)
        {
            Assert.Equal(0, Run("tick").Code);
        }

        Assert.Equal("in_review", State("csv"));
    }
}
