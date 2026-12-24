using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Tests;

/// <summary>The help of <c>aiflow</c> and its commands, the hidden commands and options, the width and the usage errors.</summary>
public sealed class CliHelpTests() : CliCase("en")
{
    private static readonly string[] Hidden =
        ["gh-env", "service", "url", "pause", "resume", "retry", "setup-worktree", "after-merge", "drop-worktree", "review-plan", "intake-rules"];

    [Fact]
    public void RootHelpIsGroupedByTopic()
    {
        var (code, stdout, stderr) = Run("--help");
        Assert.Equal(0, code);
        Assert.Equal(string.Empty, stderr);
        Assert.StartsWith($"aiflow {BuildInfo.Current}: a task queue for background Claude Code sessions\n\nUsage: aiflow <command> [options]\n", stdout);
        Assert.Contains("\n       aiflow <command> -h      help of one command\n", stdout);
        Assert.DoesNotContain("{", stdout);
        Assert.DoesNotContain("positional arguments", stdout);
        Assert.Contains("\nQueue:\n  enqueue ", stdout);
        Assert.Matches(@"\n  enqueue +queue tasks \(JSON on stdin\)\n", stdout);
        Assert.Contains("\n  -h, --help ", stdout);
        var queue = stdout.IndexOf("\nQueue:\n", StringComparison.Ordinal);
        var tasks = stdout.IndexOf("\nTasks:\n", StringComparison.Ordinal);
        var service = stdout.IndexOf("\nService:\n", StringComparison.Ordinal);
        var setup = stdout.IndexOf("\nSetup:\n", StringComparison.Ordinal);
        var options = stdout.IndexOf("\nOptions:\n", StringComparison.Ordinal);
        Assert.True(0 < queue && queue < tasks && tasks < service && service < setup && setup < options, stdout);
    }

    [Fact]
    public void RootHelpListsEveryVisibleCommandOnce()
    {
        var stdout = Run("-h").Out;
        var expected = new Dictionary<string, string[]>
        {
            ["Queue"] = ["enqueue", "status", "stats", "search", "tick", "fix-base"],
            ["Tasks"] = ["after", "report", "start-pr", "hold", "unhold", "cancel", "approve", "allow-path", "amend", "notify", "model", "attach", "reply", "review", "serve"],
            ["Service"] = ["up", "ui", "app", "down", "stop", "run", "projects", "forget", "chat", "statusline"],
            ["Setup"] = ["init", "doctor", "update", "plugin", "mcp", "node"],
        };
        var actual = new Dictionary<string, List<string>>();
        string? section = null;
        foreach (var line in stdout.Split('\n'))
        {
            if (line.EndsWith(':') && !line.StartsWith(' '))
            {
                section = line[..^1];
                actual[section] = [];
            }
            else if (section is not null && Regex.Match(line, @"^  ([a-z][a-z-]*) {2,}\S") is { Success: true } m)
            {
                actual[section].Add(m.Groups[1].Value);
            }
        }

        foreach (var (group, names) in expected)
        {
            Assert.Equal(names.Order(), actual[group].Order());
        }

        Assert.Empty(actual["Options"]);
    }

    [Fact]
    public void HelpStaysEnglishWhateverTheLanguage()
    {
        SetLang("ru");
        foreach (var args in new[] { new[] { "-h" }, ["report", "-h"], ["node", "-h"], ["status", "-h"], ["search", "-h"] })
        {
            var stdout = Run(args).Out;
            Assert.DoesNotMatch("[А-Яа-яЁё]", stdout);
        }

        var (code, stdout2, _) = Run("-h");
        Assert.Equal(0, code);
        Assert.Contains("approve the plan (label plan-approved)", stdout2);
    }

    [Fact]
    public void HiddenCommandsAreNotListed()
    {
        var stdout = Run("-h").Out;
        foreach (var name in Hidden)
        {
            Assert.DoesNotContain($"\n  {name} ", stdout);
        }

        Assert.DoesNotContain("SUPPRESS", stdout);
        // they still parse: a hidden command is a command
        Assert.Equal(0, Run("pause").Code);
    }

    [Fact]
    public void HiddenOptionIsNotListed()
    {
        var stdout = Run("status", "-h").Out;
        Assert.StartsWith("Usage: aiflow status [options]\n\nqueue state\n\nOptions:\n", stdout);
        Assert.DoesNotContain("intake", stdout);
    }

    [Fact]
    public void CommandHelpListsItsArgumentsAndOptionsAligned()
    {
        var (code, stdout, _) = Run("report", "-h");
        Assert.Equal(0, code);
        Assert.StartsWith("Usage: aiflow report <id> --role {planner,designer,worker} --status STATUS\n       [options]\n\nsession report\n\nArguments:\n", stdout);
        Assert.Matches(@"\n  id +task id\n", stdout);
        Assert.Contains("\n  --details-file DETAILS_FILE", stdout);
        Assert.Contains("--complexity {trivial,simple,complex}", stdout);
        // a long choices list: a name in the usage line, the full list in the description
        Assert.Contains("one of: plan_ready, delegate", stdout);
        foreach (var option in new[] { "--role", "--status", "--complexity", "--summary", "--details-file", "--pr" })
        {
            // the description is on the same line after two spaces, or on the next line, indented
            Assert.Matches(@"\n  " + Regex.Escape(option) + @"[^\n]*?\S( {2,}\S|\n {6,}\S)", stdout);
        }
    }

    [Fact]
    public void NestedGroupHelpListsItsCommands()
    {
        var stdout = Run("node", "-h").Out;
        Assert.StartsWith("Usage: aiflow node <command> [options]\n\naiflow-server node: join, status, leave\n\nCommands:\n", stdout);
        Assert.Matches(@"\n  join +join a server", stdout);
        Assert.Matches(@"\n  leave +leave: delete the key", stdout);
        Assert.DoesNotContain("{", stdout);
        Assert.Contains("\nCommands:\n  ", Run("plugin", "-h").Out);
        Assert.Contains("\nCommands:\n  ", Run("mcp", "-h").Out);
    }

    [Fact]
    public void HelpIsWrappedToTheTerminalWidth()
    {
        Environment.SetEnvironmentVariable("COLUMNS", "60");
        foreach (var args in new[] { new[] { "stats", "-h" }, ["-h"], ["report", "-h"], ["enqueue", "-h"] })
        {
            Assert.All(Run(args).Out.Split('\n'), line => Assert.True(line.Length <= 58, line));
        }

        var narrow = Run("stats", "-h").Out.Split('\n');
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
        Assert.StartsWith("Usage: aiflow report <id> --role", stderr);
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
        var extra = Run("tick", "--fast");
        Assert.Equal(2, extra.Code);
        Assert.EndsWith("aiflow: error: unrecognized arguments: --fast\n", extra.Err);
    }

    [Fact]
    public void UnknownCommandGivesAShortErrorWithAHint()
    {
        var (code, stdout, stderr) = Run("nope");
        Assert.Equal(2, code);
        Assert.Equal(string.Empty, stdout);
        Assert.Equal("Usage: aiflow <command> [options]\naiflow: error: unknown command 'nope'\nrun 'aiflow -h' for the list of commands\n", stderr);
        Assert.DoesNotContain("{", stderr);
        Assert.Contains("run 'aiflow node -h'", Run("node", "nope").Err);
    }
}
