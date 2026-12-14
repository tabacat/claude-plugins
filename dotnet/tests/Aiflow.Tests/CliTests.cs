using Aiflow.Core;

namespace Aiflow.Tests;

/// <summary>Argument dispatch of <c>aiflow</c>. The tests set <c>AIFLOW_LANG</c>: they do not run beside other such tests.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class CliTests : IDisposable
{
    private readonly string? _savedLang = Environment.GetEnvironmentVariable("AIFLOW_LANG");
    private readonly StringWriter _stdout = new();
    private readonly StringWriter _stderr = new();
    private string[]? _hubArgs;

    public CliTests() => Environment.SetEnvironmentVariable("AIFLOW_LANG", "en");

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("AIFLOW_LANG", _savedLang);
        _stdout.Dispose();
        _stderr.Dispose();
    }

    [Fact]
    public void VersionPrintsTheBuild()
    {
        Assert.Equal(0, Run("--version"));
        Assert.Equal($"aiflow {BuildInfo.Current}{Environment.NewLine}", _stdout.ToString());
        Assert.Equal(string.Empty, _stderr.ToString());
        Assert.Null(_hubArgs);
    }

    [Fact]
    public void UpWithoutHubIsNotPorted()
    {
        Assert.Equal(1, Run("up", "--foreground"));
        Assert.Equal("\"aiflow up\" is not ported to .NET yet: run the Python version of aiflow", _stderr.ToString().Trim());
        Assert.Equal(string.Empty, _stdout.ToString());
        Assert.Null(_hubArgs);
    }

    [Fact]
    public void NotPortedSpeaksRussian()
    {
        Environment.SetEnvironmentVariable("AIFLOW_LANG", "ru");
        Assert.Equal(1, Run("up"));
        Assert.Equal("«aiflow up» ещё не перенесена в .NET: запускайте Python-версию aiflow", _stderr.ToString().Trim());
    }

    [Fact]
    public void OtherCommandsAreNotPorted()
    {
        Assert.Equal(1, Run("status"));
        Assert.Contains("\"aiflow status\" is not ported", _stderr.ToString());
    }

    [Fact]
    public void UpHubRunsTheHubWithTheRestOfTheArguments()
    {
        Assert.Equal(0, Run("up", "--foreground", "--hub", "--urls=http://127.0.0.1:5000"));
        Assert.Equal(["--urls=http://127.0.0.1:5000"], _hubArgs!);

        _hubArgs = null;
        Assert.Equal(0, Run("up", "--hub"));
        Assert.Equal([], _hubArgs!);
    }

    [Fact]
    public void NoArgumentsIsAUsageError()
    {
        Assert.Equal(2, Run());
        Assert.StartsWith("usage: aiflow", _stderr.ToString());
        Assert.Contains("the following arguments are required: cmd", _stderr.ToString());
    }

    [Fact]
    public void ReviewWithoutPrIsAUsageError()
    {
        Assert.Equal(2, Run("review"));
        Assert.StartsWith("usage: aiflow review [-h] --pr PR", _stderr.ToString());
        Assert.Contains("aiflow review: error: the following arguments are required: --pr", _stderr.ToString());
        Assert.Equal(string.Empty, _stdout.ToString());
    }

    [Fact]
    public void WorktreeCommandsCheckTheirArguments()
    {
        Assert.Equal(2, Run("drop-worktree", "--id", "a"));
        Assert.StartsWith("usage: aiflow drop-worktree [-h] --id ID --dir DIR", _stderr.ToString(), StringComparison.Ordinal);
        Assert.Contains("aiflow drop-worktree: error: the following arguments are required: --dir", _stderr.ToString(), StringComparison.Ordinal);
        _stderr.GetStringBuilder().Clear();
        Assert.Equal(2, Run("after-merge", "--id", "a", "--from", "x"));
        Assert.Contains("aiflow after-merge: error: argument --from: invalid int value: 'x'", _stderr.ToString(), StringComparison.Ordinal);
        _stderr.GetStringBuilder().Clear();
        Assert.Equal(2, Run("setup-worktree"));
        Assert.Contains("the following arguments are required: --id, --dir", _stderr.ToString(), StringComparison.Ordinal);
        _stderr.GetStringBuilder().Clear();
        Assert.Equal(2, Run("drop-worktree", "--id", "a", "--dir", "b", "--force", "x"));
        Assert.Equal("usage: aiflow drop-worktree [-h] --id ID --dir DIR" + Environment.NewLine
            + "aiflow drop-worktree: error: unrecognized arguments: --force x" + Environment.NewLine, _stderr.ToString());
        Assert.Equal(string.Empty, _stdout.ToString());
    }

    [Fact]
    public void WorktreeCommandHelpListsTheOptions()
    {
        Assert.Equal(0, Run("after-merge", "--help"));
        Assert.Equal(string.Join(Environment.NewLine,
            "usage: aiflow after-merge [-h] --id ID [--from FROM_INDEX]",
            "",
            "options:",
            "  -h, --help         show this help message and exit",
            "  --id ID",
            "  --from FROM_INDEX",
            ""), _stdout.ToString());
        Assert.Equal(string.Empty, _stderr.ToString());
    }

    private int Run(params string[] args) => Cli.Run(args, _stdout, _stderr, hostArgs =>
    {
        _hubArgs = hostArgs;
        return 0;
    });
}
