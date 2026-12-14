using Aiflow.Core;

namespace Aiflow.Tests;

/// <summary>What <c>main()</c> does around the commands: the repository, the errors, the carve-outs.</summary>
public sealed class CliDispatchTests() : CliCase("en")
{
    [Fact]
    public void CommandOutsideARepositoryIsRefused()
    {
        RepoRoot = () => throw new AiflowError("not a git repository");
        var (code, stdout, stderr) = Run("status");
        Assert.Equal(1, code);
        Assert.Equal(string.Empty, stdout);
        Assert.Equal("aiflow: run aiflow inside a git repository\n", stderr);
        SetLang("ru");
        Assert.Equal("aiflow: запустите aiflow внутри git-репозитория\n", Run("tick").Err);
    }

    [Fact]
    public void RootlessCommandDoesNotNeedARepository()
    {
        RepoRoot = () => throw new AiflowError("not a git repository");
        var (code, _, stderr) = Run("doctor");
        Assert.Equal(1, code);
        Assert.Equal("\"aiflow doctor\" is not ported to .NET yet: run the Python version of aiflow\n", stderr);
    }

    [Fact]
    public void AiflowErrorIsOneLineAndExitOne()
    {
        var (code, stdout, stderr) = Run("amend", "nope", "text");
        Assert.Equal(1, code);
        Assert.Equal(string.Empty, stdout);
        Assert.Equal("aiflow: task nope is not found\n", stderr);
    }

    [Fact]
    public void FileThatCannotBeReadIsOneLineToo()
    {
        Add("a");
        var (code, _, stderr) = Run("report", "a", "--role", "planner", "--status", "started", "--details-file", "missing.md");
        Assert.Equal(1, code);
        Assert.StartsWith("aiflow: ", stderr);
        Assert.Contains("missing.md", stderr);
        Assert.False(File.Exists(Path.Combine(Store.Runs, "a", "report.json")));
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("cancel", "a")]
    [InlineData("setup-worktree", "--id", "a", "--dir", "x")]
    [InlineData("hold", "a")]
    [InlineData("ui")]
    public void CommandsOfOtherTasksAreNotPorted(params string[] args)
    {
        var (code, stdout, stderr) = Run(args);
        Assert.Equal(1, code);
        Assert.Equal(string.Empty, stdout);
        Assert.Equal($"\"aiflow {args[0]}\" is not ported to .NET yet: run the Python version of aiflow\n", stderr);
    }

    [Fact]
    public void StatusIntakeRulesIsNotPorted()
    {
        var (code, stdout, stderr) = Run("status", "--intake-rules");
        Assert.Equal(1, code);
        Assert.Equal(string.Empty, stdout);
        Assert.Equal("\"aiflow status --intake-rules\" is not ported to .NET yet: run the Python version of aiflow\n", stderr);
    }

    [Fact]
    public void HubCarveOutGoesBeforeTheParser()
    {
        // `up --hub` takes host arguments the parser does not know, also -h, and needs no repository
        RepoRoot = () => throw new AiflowError("not a git repository");
        Assert.Equal(0, Run("up", "--hub", "-h", "--environment", "Production").Code);
        Assert.Equal(["-h", "--environment", "Production"], HubRuns[^1]);
        // without --hub the parser answers
        var help = Run("up", "-h");
        Assert.Equal(0, help.Code);
        Assert.StartsWith("usage: aiflow up [-h]", help.Out);
        Assert.Single(HubRuns);
        // --hub somewhere else than after `up` is not the hub
        Assert.Equal(2, Run("status", "--hub").Code);
        Assert.Single(HubRuns);
    }

    [Fact]
    public void ServeSplitsTheCommandAtTheDoubleDash()
    {
        // the options after "--" belong to the process: the parser does not see them
        var (code, _, stderr) = Run("serve", "a", "--name", "web", "--", "npm", "run", "dev", "--port", "{port}", "--host");
        Assert.Equal(1, code);
        Assert.Equal("\"aiflow serve\" is not ported to .NET yet: run the Python version of aiflow\n", stderr);
        // before "--" the parser checks the options as usual
        var mistake = Run("serve", "a", "--name", "web", "--host");
        Assert.Equal(2, mistake.Code);
        Assert.EndsWith("aiflow: error: unrecognized arguments: --host\n", mistake.Err);
    }

    [Fact]
    public void ReviewHelpComesFromTheParser()
    {
        var (code, stdout, stderr) = Run("review", "-h");
        Assert.Equal(0, code);
        Assert.Equal(string.Empty, stderr);
        // the help of the parser, not of ReviewRound.Main: a subcommand has no description, only its options
        Assert.Equal("usage: aiflow review [-h] --pr PR\n\noptions:\n  -h, --help  show this help message and exit\n  --pr PR\n", stdout);
    }
}
