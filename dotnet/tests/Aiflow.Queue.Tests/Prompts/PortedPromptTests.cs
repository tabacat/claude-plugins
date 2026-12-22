using System.Text.Json.Nodes;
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

/// <summary>
/// <c>SearchRule</c> of <c>test_dispatcher.py</c>, tests 1–4: who searches the code, the aiflow subagent or the
/// project (setting <c>explorer</c>), and where the rule stands in the first message.
/// </summary>
public sealed class SearchRuleTests : PromptTests
{
    [Fact]
    public void RuleNamesThePluginExplorerAndLspByDefault()
    {
        foreach (var text in AllPrompts())
        {
            Assert.Contains("aiflow:explorer", text, StringComparison.Ordinal);
            Assert.Contains("LSP", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RuleComesRightAfterTheTaskFileLine()
    {
        // at the end of a long message the rule was not noticed: the session started to search earlier
        foreach (var text in AllPrompts())
        {
            var lines = text.Split('\n');
            var at = Array.FindIndex(lines, ln => ln.Contains(TaskEnd, StringComparison.Ordinal)
                || ln.Contains("Task file", StringComparison.Ordinal));
            Assert.True(lines[at + 1].StartsWith("How to search the code", StringComparison.Ordinal), lines[at + 1]);
            Assert.True(text.IndexOf("How to search the code", StringComparison.Ordinal)
                < text.IndexOf("aiflow report", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void ProjectModePointsToTheProjectRules()
    {
        foreach (var text in AllPrompts(new JsonObject { ["explorer"] = "project" }))
        {
            Assert.DoesNotContain("aiflow:explorer", text, StringComparison.Ordinal);
            Assert.Contains("LSP tool", text, StringComparison.Ordinal);
            Assert.Contains("the project CLAUDE.md", text, StringComparison.Ordinal);
            Assert.Contains("do not answer it with grep", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void UnknownValueFallsBackToThePluginAgent()
    {
        Assert.Equal("aiflow", ExplorerMode(new JsonObject { ["explorer"] = "что-то" }));
        Assert.Equal("project", ExplorerMode(new JsonObject { ["explorer"] = "PROJECT" }));
        Assert.Equal("aiflow", ExplorerMode([]));
    }

    [Fact]
    public void EveryFirstMessageSaysOnceWhoTheCoordinatorIs()
    {
        // also with the search guard off and no test_command
        var cfg = new JsonObject { ["search_guard"] = false };
        var conf = Config(cfg);
        var t = Add("g");
        string[] texts = [.. AllPrompts(cfg), SessionPrompt(Store, t, conf), GoalPrompt(Store, t, conf)];
        Assert.All(texts, text => Assert.Equal(2, text.Split(CoordinatorRule).Length));
    }

    private string[] AllPrompts(JsonObject? cfg = null)
    {
        var conf = Config(cfg);
        var t = Add("a");
        var withPr = t.DeepClone().AsObject();
        withPr["pr"] = 7;
        return
        [
            PlannerPrompt(Store, t, conf), AskPrompt(Store, t, conf), DiscussPrompt(Store, t, conf),
            WorkerPrompt(Store, withPr, conf), DirectPrompt(Store, t, conf),
        ];
    }
}

/// <summary><c>MovedIsIgnored.test_launch_and_unplanned</c> of <c>test_amend_moved.py</c>: a moved amendment is not delivered.</summary>
public sealed class MovedAmendmentTests : PromptTests
{
    [Fact]
    public void LaunchAndUnplanned()
    {
        var t = new JsonObject
        {
            ["id"] = "panel-x",
            ["amendments"] = new JsonArray(Amendment(1, "moved one", new JsonObject { ["moved_to"] = "panel-y" })),
        };
        Assert.Equal(string.Empty, LaunchAmendments(t));
        Assert.Empty(Amendments.Unplanned(t));
        t["amendments"]!.AsArray().Add(Amendment(2, "active one"));
        Assert.Contains("active one", LaunchAmendments(t), StringComparison.Ordinal);
        Assert.DoesNotContain("moved one", LaunchAmendments(t), StringComparison.Ordinal);
        MarkDelivered(t, "launch");
        Assert.Null(t["amendments"]![0]!["delivered_at"]);
        Assert.True(JsonRead.Truthy(t["amendments"]![1]!["delivered_at"]));
    }

    [Fact]
    public void MarkDeliveredStampsTheTimeAndTheWay()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 13, 8, 0, 0, TimeSpan.Zero));
        var t = new JsonObject
        {
            ["id"] = "panel-x",
            ["amendments"] = new JsonArray(
                Amendment(1, "old", new JsonObject { ["delivered_at"] = "2026-12-01T00:00:00+00:00", ["via"] = "hook" }),
                Amendment(2, "new")),
        };
        MarkDelivered(t, "launch", clock);
        Assert.Equal("2026-12-01T00:00:00+00:00", JsonRead.Str(t["amendments"]![0]!["delivered_at"]));
        Assert.Equal("hook", JsonRead.Str(t["amendments"]![0]!["via"]));
        Assert.Equal(Time.Iso(clock), JsonRead.Str(t["amendments"]![1]!["delivered_at"]));
        Assert.Equal("launch", JsonRead.Str(t["amendments"]![1]!["via"]));
    }

    /// <summary><c>amendment</c> of <c>test_amend_moved.py</c>.</summary>
    private static JsonObject Amendment(int n, string text, JsonObject? extra = null)
    {
        var a = new JsonObject
        {
            ["n"] = n,
            ["at"] = "2026-12-13T08:00:00+00:00",
            ["text"] = text,
            ["source"] = "cli",
            ["author"] = null,
            ["delivered_at"] = null,
        };
        foreach (var (key, value) in extra ?? [])
        {
            a[key] = value?.DeepClone();
        }

        return a;
    }
}
