using Aiflow.Core;

namespace Aiflow.Tests;

/// <summary>The basics of <c>aiflow</c>: the version, the hub, a command without a handler, the usage errors.</summary>
public sealed class CliTests() : CliCase("en")
{
    [Fact]
    public void VersionPrintsTheBuild()
    {
        var (code, stdout, stderr) = Run("--version");
        Assert.Equal(0, code);
        Assert.Equal($"aiflow {BuildInfo.Current}\n", stdout);
        Assert.Equal(string.Empty, stderr);
        Assert.Empty(HubRuns);
    }

    [Fact]
    public void NoHandlerNamesTheCommandAndFails()
    {
        var stderr = new StringWriter();
        Assert.Equal(1, Cli.NoHandler("aiflow example", stderr));
        Assert.Equal("\"aiflow example\": this command has no handler\n", stderr.ToString());
    }

    [Fact]
    public void NoHandlerSpeaksRussian()
    {
        SetLang("ru");
        var stderr = new StringWriter();
        Assert.Equal(1, Cli.NoHandler("aiflow example", stderr));
        Assert.Equal("«aiflow example»: у этой команды нет обработчика\n", stderr.ToString());
    }

    [Fact]
    public void UpHubRunsTheHubWithTheRestOfTheArguments()
    {
        Assert.Equal(0, Run("up", "--foreground", "--hub", "--urls=http://127.0.0.1:5000").Code);
        Assert.Equal(["--urls=http://127.0.0.1:5000"], HubRuns[^1]);
        Assert.Equal(0, Run("up", "--hub").Code);
        Assert.Equal([], HubRuns[^1]);
    }

    [Fact]
    public void NoArgumentsIsAUsageError()
    {
        var (code, _, stderr) = Run();
        Assert.Equal(2, code);
        Assert.StartsWith("usage: aiflow", stderr);
        Assert.Contains("aiflow: error: the following arguments are required: cmd", stderr);
    }

    [Fact]
    public void ReviewWithoutPrIsAUsageError()
    {
        var (code, stdout, stderr) = Run("review");
        Assert.Equal(2, code);
        Assert.StartsWith("usage: aiflow review [-h] --pr PR", stderr);
        Assert.Contains("aiflow review: error: the following arguments are required: --pr", stderr);
        Assert.Equal(string.Empty, stdout);
    }

    [Fact]
    public void WorktreeCommandsCheckTheirArguments()
    {
        var drop = Run("drop-worktree", "--id", "a");
        Assert.Equal(2, drop.Code);
        Assert.StartsWith("usage: aiflow drop-worktree [-h] --id ID --dir DIR", drop.Err);
        Assert.Contains("aiflow drop-worktree: error: the following arguments are required: --dir", drop.Err);
        var merge = Run("after-merge", "--id", "a", "--from", "x");
        Assert.Equal(2, merge.Code);
        Assert.Contains("aiflow after-merge: error: argument --from: invalid int value: 'x'", merge.Err);
        var setup = Run("setup-worktree");
        Assert.Equal(2, setup.Code);
        Assert.Contains("the following arguments are required: --id, --dir", setup.Err);
        var extra = Run("drop-worktree", "--id", "a", "--dir", "b", "--force", "x");
        Assert.Equal(2, extra.Code);
        // argparse: the sub-parser hands the unknown arguments back, the root parser reports them with its own usage
        Assert.StartsWith("usage: aiflow [-h]", extra.Err);
        Assert.EndsWith("\naiflow: error: unrecognized arguments: --force x\n", extra.Err);
        Assert.Equal(string.Empty, extra.Out);
    }

    [Fact]
    public void WorktreeCommandHelpListsTheOptions()
    {
        var (code, stdout, stderr) = Run("after-merge", "--help");
        Assert.Equal(0, code);
        Assert.Equal(string.Join("\n",
            "usage: aiflow after-merge [-h] --id ID [--from FROM_INDEX]",
            "",
            "options:",
            "  -h, --help         show this help message and exit",
            "  --id ID",
            "  --from FROM_INDEX",
            ""), stdout);
        Assert.Equal(string.Empty, stderr);
    }
}
