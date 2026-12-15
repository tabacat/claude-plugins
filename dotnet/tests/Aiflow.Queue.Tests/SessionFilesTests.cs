using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;
using QueuePrompts = Aiflow.Queue.Prompts.Prompts;

namespace Aiflow.Queue.Tests;

/// <summary>
/// The instruction files that the session texts name: the app writes them under <c>~/.aiflow/app/&lt;version&gt;/</c>
/// from its built-in copies; the plugin folder is never read.
/// </summary>
public sealed partial class SessionFilesTests : PromptTests
{
    [Fact]
    public void Planner_text_names_files_that_exist_with_the_built_in_text()
    {
        var cfg = Config();
        var t = Add("a");

        var named = Named(QueuePrompts.PlannerPrompt(Store, t, cfg));

        Assert.Contains(AiflowPaths.PlannerPlanMd(), named);
        Assert.Contains(AiflowPaths.WorkerMd(), named);
        AssertWritten(named);
    }

    [Fact]
    public void Review_text_of_a_self_executed_task_names_the_worker_file()
    {
        var cfg = Config();
        var t = Add("a");
        t["self_executed"] = true;
        t["pr"] = 7;

        var named = Named(QueuePrompts.ReviewPrompt(t, cfg));

        Assert.Equal([AiflowPaths.WorkerMd()], named);
        AssertWritten(named);
    }

    [Fact]
    public void Changed_file_is_written_again()
    {
        var path = AiflowPaths.PlannerTalkMd();
        File.WriteAllText(path, "old");

        Assert.Equal(path, AiflowPaths.PlannerTalkMd());
        Assert.Equal(AppFiles.Text(AppFiles.PlannerTalk), File.ReadAllText(path));
    }

    private void AssertWritten(IEnumerable<string> paths)
    {
        var folder = AppFiles.Folder(Env.AiflowHome) + Path.DirectorySeparatorChar;
        foreach (var path in paths)
        {
            Assert.StartsWith(folder, path, StringComparison.Ordinal);
            var name = Path.GetRelativePath(AppFiles.Folder(Env.AiflowHome), path).Replace('\\', '/');
            Assert.Equal(AppFiles.Text(name), File.ReadAllText(path));
        }
    }

    // the absolute .md paths in a session text
    private static List<string> Named(string text) =>
        [.. MdPath().Matches(text).Select(m => m.Value).Where(Path.IsPathRooted).Distinct()];

    [GeneratedRegex(@"[^\s();]+\.md", RegexOptions.CultureInvariant)]
    private static partial Regex MdPath();
}
