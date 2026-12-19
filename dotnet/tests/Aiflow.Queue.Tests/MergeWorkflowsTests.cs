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

    [Fact]
    public void InspectCountsTheRunsOfTheMergeCommit()
    {
        var c = MergeWorkflows.Inspect(".", Task(), Gh("""[{"createdAt": "2026-12-12T12:30:00Z"}]"""));
        Assert.Equal(("ok", 2, false), (c.State, c.Runs, c.Unread));
    }

    [Fact]
    public void InspectOfAFailureReadsEverything()
    {
        var c = MergeWorkflows.Inspect(".", Task(), Gh("[]"));
        Assert.Equal(("failed", 2, false), (c.State, c.Runs, c.Unread));
    }

    [Fact]
    public void InspectIsUnreadWhenTheMergeCommitCannotBeRead()
    {
        var c = MergeWorkflows.Inspect(".", Task(), Failing("gh pr view"));
        Assert.Equal(("wait", 0, true), (c.State, c.Runs, c.Unread));
    }

    [Fact]
    public void InspectIsUnreadWhenTheRunListCannotBeRead()
    {
        var c = MergeWorkflows.Inspect(".", Task(), Failing("--commit"));
        Assert.Equal(("wait", 0, true), (c.State, c.Runs, c.Unread));
    }

    [Fact]
    public void InspectIsUnreadWhenTheLaterRunsCannotBeRead()
    {
        var c = MergeWorkflows.Inspect(".", Task(), Failing("--workflow"));
        Assert.Equal(("failed", 2, true), (c.State, c.Runs, c.Unread));
        Assert.Equal("failed", MergeWorkflows.Check(".", Task(), Failing("--workflow")).State); // Check keeps its result
    }

    private static JsonObject Task() => new() { ["pr"] = 7 };

    // the usual answers, but the command that has the marker fails
    private RunProcess Failing(string marker)
    {
        var ok = Gh("[]");
        return (cmd, cwd, timeout, env) => string.Join(' ', cmd).Contains(marker, StringComparison.Ordinal)
            ? new ProcessResult(cmd, 1, string.Empty, "boom")
            : ok(cmd, cwd, timeout, env);
    }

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
