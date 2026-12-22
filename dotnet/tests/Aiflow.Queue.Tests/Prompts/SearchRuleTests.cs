using System.Text.Json.Nodes;
using static Aiflow.Queue.Prompts.Prompts;

namespace Aiflow.Queue.Tests.Prompts;

/// <summary>
/// Who searches the code, the aiflow subagent or the project (setting <c>explorer</c>), and where the rule stands in
/// the first message.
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
            Assert.Contains("Do not answer such questions with grep", text, StringComparison.Ordinal);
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

    [Theory]
    [InlineData("Fix the links. Also the `a/b` path.", "1. Fix the links.\n2. Also the `a/b` path.\nThe links are in the chat.", false)]
    [InlineData("Fix the links. Also the field.", "1. Fix the links.", true)]
    [InlineData("Keep x != y", "Keep x == y", true)]
    public void TheUsersWordsComeTwiceOnlyWhenTheTaskTextLacksSomeOfThem(string said, string text, bool both)
    {
        var t = Add("u");
        t["text"] = text;
        t["user_message"] = said;
        var prompt = PlannerPrompt(Store, t, Config(null));
        Assert.Contains(text, prompt, StringComparison.Ordinal);
        Assert.Equal(both, prompt.Contains("user_message", StringComparison.Ordinal));
        Assert.Equal(both, prompt.Contains(said, StringComparison.Ordinal));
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
