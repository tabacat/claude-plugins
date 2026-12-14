using System.Text.Json.Nodes;

namespace Aiflow.Queue.Tests;

/// <summary>
/// <c>test_dispatcher.py</c> <c>MergeWorkflows</c>: the workflows of a dependency's merge commit; one that failed and
/// was fixed later by another commit does not hold the task.
/// </summary>
public sealed class MergeWorkflowsTests
{
    private readonly List<IReadOnlyList<string>> _calls = [];

    [Fact]
    public void FailedPublishWithoutALaterSuccessStaysFailed()
    {
        var (status, note) = MergeWorkflows.Check(".", Task(), Gh("[]"));
        Assert.Equal("failed", status);
        Assert.Contains("Publish", note, StringComparison.Ordinal);
        var later = _calls[^1].ToList();
        Assert.Equal("Publish", later[later.IndexOf("--workflow") + 1]);
        Assert.Equal("main", later[later.IndexOf("--branch") + 1]);
    }

    [Fact]
    public void PublishFixedByALaterCommitIsOk() =>
        Assert.Equal(("ok", string.Empty), MergeWorkflows.Check(".", Task(), Gh("""[{"createdAt": "2026-12-12T12:30:00Z"}]""")));

    [Fact]
    public void SuccessOlderThanTheFailureDoesNotCount() =>
        Assert.Equal("failed", MergeWorkflows.Check(".", Task(), Gh("""[{"createdAt": "2026-12-12T09:00:00Z"}]""")).State);

    private static JsonObject Task() => new() { ["pr"] = 7 };

    private RunProcess Gh(string later) => (cmd, cwd, timeout, env) =>
    {
        _calls.Add(cmd);
        string output;
        if (cmd.Take(3).SequenceEqual(["gh", "pr", "view"]))
        {
            output = """{"mergeCommit": {"oid": "abc"}, "mergedAt": "2026-12-12T10:00:00Z", "baseRefName": "main"}""";
        }
        else if (cmd.Contains("--commit"))
        {
            output = """
                [{"status": "completed", "conclusion": "failure", "workflowName": "Publish", "createdAt": "2026-12-12T10:00:05Z"},
                 {"status": "completed", "conclusion": "success", "workflowName": "CI", "createdAt": "2026-12-12T10:00:05Z"}]
                """;
        }
        else
        {
            output = later;
        }

        return new ProcessResult(cmd, 0, output, string.Empty);
    };
}
