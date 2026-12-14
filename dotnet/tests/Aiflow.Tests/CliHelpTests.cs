namespace Aiflow.Tests;

/// <summary>The help of <c>aiflow</c> and its commands, the hidden commands and options, the width and the usage errors.</summary>
public sealed class CliHelpTests() : CliCase("en")
{
    private static readonly string[] Hidden =
        ["gh-env", "service", "url", "pause", "resume", "retry", "setup-worktree", "after-merge", "drop-worktree", "review-plan", "intake-rules"];

    [Fact]
    public void RootHelpIsEnglish()
    {
        // test_help_is_english of test_lang_cli.py
        var (code, stdout, stderr) = Run("--help");
        Assert.Equal(0, code);
        Assert.Equal(string.Empty, stderr);
        Assert.StartsWith("usage: aiflow [-h] [--version]\n", stdout);
        Assert.Contains("A task queue for background Claude Code sessions", stdout);
        Assert.Contains("approve the plan (label plan-approved)", stdout);
        Assert.Contains("\n    enqueue             queue tasks (JSON on stdin)\n", stdout);
        Assert.Contains("\n  -h, --help            show this help message and exit\n", stdout);
    }

    [Fact]
    public void RootHelpSpeaksRussian()
    {
        SetLang("ru");
        var (code, stdout, _) = Run("-h");
        Assert.Equal(0, code);
        Assert.Contains("одобрить план (метка plan-approved)", stdout);
        Assert.Contains("    enqueue             поставить задачи в очередь (JSON со stdin)\n", stdout);
        Assert.DoesNotContain("approve the plan", stdout);
    }

    [Fact]
    public void HiddenCommandsAreNotListed()
    {
        var stdout = Run("-h").Out;
        foreach (var name in Hidden)
        {
            Assert.DoesNotContain($"\n    {name} ", stdout);
        }

        // argparse 3.12 prints "==SUPPRESS==" lines for them: a bug that the port does not keep
        Assert.DoesNotContain("SUPPRESS", stdout);
        // they still parse: a hidden command is a command
        Assert.Equal(0, Run("pause").Code);
    }

    [Fact]
    public void HiddenOptionIsNotListed()
    {
        var stdout = Run("status", "-h").Out;
        Assert.StartsWith("usage: aiflow status [-h] [--json] [--project PROJECT]\n", stdout);
        Assert.DoesNotContain("intake", stdout);
    }

    [Fact]
    public void CommandHelpListsItsOptions()
    {
        var (code, stdout, _) = Run("report", "-h");
        Assert.Equal(0, code);
        Assert.StartsWith("usage: aiflow report [-h] --role {planner,worker} --status\n", stdout);
        Assert.Contains("\npositional arguments:\n  id\n", stdout);
        Assert.Contains("\n  --details-file DETAILS_FILE\n", stdout);
        Assert.Contains("--complexity {trivial,simple,complex}", stdout);
    }

    [Fact]
    public void HelpIsWrappedToTheTerminalWidth()
    {
        Environment.SetEnvironmentVariable("COLUMNS", "60");
        var narrow = Run("stats", "-h").Out.Split('\n');
        Assert.All(narrow, line => Assert.True(line.Length <= 58, line));
        Environment.SetEnvironmentVariable("COLUMNS", "200");
        var wide = Run("stats", "-h").Out;
        Assert.Contains("  --days DAYS  tasks created in this many days; 0 for all time\n", wide);
        Assert.True(narrow.Length > wide.Split('\n').Length);
    }

    [Fact]
    public void WidthIsColumnsThenTheTerminalThen80()
    {
        Environment.SetEnvironmentVariable("COLUMNS", "100");
        Assert.Equal(98, Cli.HelpWidth(Seams with { TerminalColumns = () => 120 }));
        Environment.SetEnvironmentVariable("COLUMNS", "zero");
        Assert.Equal(118, Cli.HelpWidth(Seams with { TerminalColumns = () => 120 }));
        Environment.SetEnvironmentVariable("COLUMNS", null);
        Assert.Equal(118, Cli.HelpWidth(Seams with { TerminalColumns = () => 120 }));
        Assert.Equal(78, Cli.HelpWidth(Seams with { TerminalColumns = () => null }));
    }

    [Fact]
    public void MissingArgumentIsAUsageError()
    {
        var (code, stdout, stderr) = Run("report", "a");
        Assert.Equal(2, code);
        Assert.Equal(string.Empty, stdout);
        Assert.StartsWith("usage: aiflow report [-h]", stderr);
        Assert.EndsWith("aiflow report: error: the following arguments are required: --role, --status\n", stderr);
        // a positional argument without nargs "?" or "*" is required too
        Assert.EndsWith("aiflow after: error: the following arguments are required: dep\n", Run("after", "a").Err);
    }

    [Fact]
    public void WrongValuesAreUsageErrors()
    {
        var choice = Run("report", "a", "--role", "boss", "--status", "done");
        Assert.Equal(2, choice.Code);
        Assert.Contains("aiflow report: error: argument --role: invalid choice: 'boss'", choice.Err);
        var number = Run("stats", "--days", "many");
        Assert.Equal(2, number.Code);
        Assert.EndsWith("aiflow stats: error: argument --days: invalid int value: 'many'\n", number.Err);
        var command = Run("nope");
        Assert.Equal(2, command.Code);
        Assert.Contains("aiflow: error: argument cmd: invalid choice: 'nope'", command.Err);
        var extra = Run("tick", "--fast");
        Assert.Equal(2, extra.Code);
        Assert.EndsWith("aiflow: error: unrecognized arguments: --fast\n", extra.Err);
    }
}
