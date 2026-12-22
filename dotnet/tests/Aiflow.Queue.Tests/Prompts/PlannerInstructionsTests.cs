using static Aiflow.Queue.Prompts.Prompts;

namespace Aiflow.Queue.Tests.Prompts;

/// <summary><c>PlannerInstructions</c> of <c>test_dispatcher.py</c>: the launch prompts point at the instruction files.</summary>
public sealed class PlannerInstructionsTests : PromptTests
{
    [Fact]
    public void PartsExistAndLaunchPromptsPointAtThem()
    {
        var plan = AiflowPaths.PlannerPlanMd()!;
        var talk = AiflowPaths.PlannerTalkMd()!;
        Assert.True(File.Exists(plan));
        Assert.True(File.Exists(talk));
        var t = Add("a");
        var cfg = Store.Config();
        var taskPrompt = PlannerPrompt(Store, t, cfg);
        Assert.Contains(plan, taskPrompt, StringComparison.Ordinal);
        Assert.Contains(AiflowPaths.WorkerMd()!, taskPrompt, StringComparison.Ordinal);
        Assert.DoesNotContain(talk, taskPrompt, StringComparison.Ordinal); // a usual task does not need the talk rules
        foreach (var text in new[] { AskPrompt(Store, t, cfg), DiscussPrompt(Store, t, cfg) })
        {
            Assert.Contains(talk, text, StringComparison.Ordinal);
            Assert.Contains(plan, text, StringComparison.Ordinal);
        }
    }
}
