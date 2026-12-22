using System.Text.Json.Nodes;
using static Aiflow.Queue.Prompts.Prompts;

namespace Aiflow.Queue.Tests.Prompts;

/// <summary><c>ProtectedNote</c> of <c>test_dispatcher.py</c>: the worker learns the protected paths from the project setting.</summary>
public sealed class ProtectedNoteTests : PromptTests
{
    [Fact]
    public void EmptySettingAllowsEveryFile()
    {
        foreach (var text in WorkerTexts(Add("a"), new JsonObject { ["protected_paths"] = new JsonArray() }))
        {
            Assert.Contains("The project has no protected paths", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void NamesTheProjectPathsAndTheAllowedOnes()
    {
        var t = Add("a");
        t["allowed_protected_paths"] = new JsonArray("infra/**");
        foreach (var text in WorkerTexts(t, new JsonObject { ["protected_paths"] = new JsonArray("infra/**", "db/**") }))
        {
            Assert.Contains("Protected paths of the project (protected_paths): infra/**, db/**.", text, StringComparison.Ordinal);
            Assert.Contains("This task may change: infra/**.", text, StringComparison.Ordinal);
            // a change the task needs in a path it may not change is asked for, not dropped
            Assert.Contains("do not leave it out and do not revert it", text, StringComparison.Ordinal);
            Assert.Contains("Report blocked", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void PlannerLearnsThePathsAndHowToAskForOne()
    {
        var t = Add("a");
        t["allowed_protected_paths"] = new JsonArray("infra/**");
        var text = PlannerPrompt(Store, t, Config(new JsonObject { ["protected_paths"] = new JsonArray("infra/**", "db/**") }));
        Assert.Contains("Protected paths of the project (protected_paths): infra/**, db/**. This task may change: infra/**.",
            text, StringComparison.Ordinal);
        Assert.Contains("aiflow allow-path a '<glob>'", text, StringComparison.Ordinal);
        // a project without protected paths: the planner has nothing to ask for
        var none = PlannerPrompt(Store, Add("b"), Config(new JsonObject { ["protected_paths"] = new JsonArray() }));
        Assert.DoesNotContain("allow-path", none, StringComparison.Ordinal);
    }

    private string[] WorkerTexts(JsonObject t, JsonObject cfg)
    {
        var conf = Config(cfg);
        var withPr = t.DeepClone().AsObject();
        withPr["pr"] = 7;
        return [WorkerPrompt(Store, withPr, conf), DirectPrompt(Store, t, conf), SessionPrompt(Store, t, conf)];
    }
}
