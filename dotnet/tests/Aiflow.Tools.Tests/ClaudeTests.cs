using System.Text.Json.Nodes;

namespace Aiflow.Tools.Tests;

/// <summary><c>test_session_launch.Launch</c>: the command that starts queue sessions.</summary>
public sealed class LaunchTests
{
    private static readonly Dictionary<string, string> NoEnv = [];

    [Fact]
    public void NewAndResumedSessionsDoNotFork()
    {
        // a fork inherits the whole context and the model of its parent: three forks took half of a task's cycles
        var runner = new RecordingRunner(call => RecordingRunner.Result(call, stdout: "backgrounded · abc12345"));
        var claude = new Claude(".", "claude", runner, new Dictionary<string, string>());
        var (sid, _) = claude.Launch("aiflow:worker", "worker: a", "go", model: "opus");
        Assert.Equal("abc12345", sid);
        claude.Resume("uuid-1", "continue", model: "opus");
        Assert.Equal(2, runner.Calls.Count);
        foreach (var call in runner.Calls)
        {
            var cmd = call.Cmd.ToList();
            var settings = PyJson.Parse(cmd[cmd.IndexOf("--settings") + 1]);
            Assert.Equal("""{"env": {"CLAUDE_CODE_FORK_SUBAGENT": "0"}}""", PyJson.Line(settings));
        }

        Assert.Equal(["claude", "--resume", "uuid-1"], runner.Calls[1].Cmd.Take(3));
    }

    [Fact]
    public void AFailedLaunchHasNoSidAndKeepsTheOutput()
    {
        var runner = new RecordingRunner(call => RecordingRunner.Result(call, 1, "backgrounded · abc12345", " no auth "));
        var (sid, output) = new Claude(".", "claude", runner, NoEnv).Launch("a", "n", null);
        Assert.Null(sid);
        Assert.Equal("backgrounded · abc12345 no auth", output);
    }

    [Fact]
    public void ResumeInAFolderThatIsGoneRunsInTheRoot()
    {
        var runner = new RecordingRunner();
        var root = Path.GetTempPath();
        new Claude(root, "claude", runner, NoEnv).Resume("u", "p", cwd: Path.Combine(root, "gone-" + Guid.NewGuid().ToString("N")));
        Assert.Equal(root, runner.Calls[0].Cwd);
    }

    [Fact]
    public void AgentsAreReadAfterNoiseAndSettledAndRemembered()
    {
        var root = Path.Combine(Path.GetTempPath(), "aiflow-agents-" + Guid.NewGuid().ToString("N"));
        var runner = new RecordingRunner(call => RecordingRunner.Result(call, stdout:
            """warning: x [{"id": "a1", "state": "working", "status": "idle"}, {"id": "b2", "state": "done"}, {"x": 1}, 5]"""));
        var agents = new Claude(root, "claude", runner, NoEnv).Agents();
        Assert.Equal(["a1", "b2"], agents.Keys.Order());
        Assert.Equal("done", (string)agents["a1"]["state"]!);
        Assert.True((bool)agents["a1"]["said_working"]!);
        Assert.Same(agents, Claude.RecentAgents(root)!.Value.Sessions);
        Assert.Null(Claude.RecentAgents(root + "-other"));
    }

    [Fact]
    public void AgentsFailureIsAnError()
    {
        var runner = new RecordingRunner(call => RecordingRunner.Result(call, 1, string.Empty, "not logged in"));
        var e = Assert.Throws<AiflowError>(() => new Claude(".", "claude", runner, NoEnv).Agents());
        Assert.Equal("claude agents --json: not logged in", e.Message);
    }

    [Fact]
    public void LogsKeepTheEnd()
    {
        var runner = new RecordingRunner(call => RecordingRunner.Result(call, stdout: new string('a', 100) + new string('b', 6000)));
        Assert.Equal(new string('b', 6000), new Claude(".", "claude", runner, NoEnv).Logs("s"));
    }

    [Fact]
    public void SettledSessionOnlyForAWorkingSessionThatIsIdle()
    {
        var idle = new JsonObject { ["state"] = "working", ["status"] = "idle", ["id"] = "a" };
        var settled = Claude.SettledSession(idle);
        Assert.Equal("""{"state": "done", "status": "idle", "id": "a", "said_working": true}""", PyJson.Line(settled));
        Assert.Equal("working", (string)idle["state"]!);
        var busy = new JsonObject { ["state"] = "working", ["status"] = "busy" };
        Assert.Same(busy, Claude.SettledSession(busy));
    }
}

/// <summary><c>dedupe_path</c>, <c>claude_env</c>, <c>attach_running</c>.</summary>
public sealed class ClaudeEnvTests
{
    [Fact]
    public void DedupePathKeepsTheFirstOfEachAndDropsEmptyParts()
    {
        Assert.Equal("/a;/b/;/c", ClaudeEnv.DedupePath("/a;;/b/;/a/; ;/b;/c", ";"));
        Assert.Equal(string.Empty, ClaudeEnv.DedupePath(null, ";"));
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(@"C:\Bin", ClaudeEnv.DedupePath(@"C:\Bin;c:/bin/;C:\BIN\", ";"));
        }
        else
        {
            Assert.Equal("/Bin:/bin", ClaudeEnv.DedupePath("/Bin:/bin:/Bin/", ":"));
        }
    }

    [Fact]
    public void ClaudeEnvDropsThePluginBinFolders()
    {
        var sep = Path.PathSeparator;
        var old = Path.Combine("home", ".claude", "plugins", "cache", "acme-market", "aiflow", "1.2.3", "bin");
        var other = Path.Combine("home", ".claude", "plugins", "cache", "acme-market", "other", "1.0.0", "bin");
        var env = ClaudeEnv.Env(new Dictionary<string, string> { ["PATH"] = $"/usr/bin{sep}{old}{sep}{other}{sep}/usr/bin", ["X"] = "1" });
        Assert.Equal($"/usr/bin{sep}{other}", env["PATH"]);
        Assert.Equal("1", env["X"]);
    }

    [Theory]
    [InlineData("claude attach abc12345", true)]
    [InlineData("C:\\bin\\claude.exe attach \"abc12345\"", true)]
    [InlineData("claude attach abc123456", false)]
    [InlineData("claude reattach abc12345", false)]
    [InlineData("node attach abc12345", false)]
    public void AttachIsFoundByItsCommandLine(string line, bool expected)
    {
        foreach (var windows in new[] { true, false })
        {
            var runner = new RecordingRunner(call => RecordingRunner.Result(call, stdout: "other\n" + line + "\n"));
            Assert.Equal(expected, AttachProbe.Running("abc12345", runner, windows));
            Assert.Equal(windows ? "powershell" : "ps", runner.Calls[0].Cmd[0]);
        }
    }

    [Fact]
    public void AttachOfABadIdOrAFailedListIsFalse()
    {
        var runner = new RecordingRunner(call => throw new AiflowError("not found: ps"));
        Assert.False(AttachProbe.Running("a b", runner, false));
        Assert.False(AttachProbe.Running(null, runner, false));
        Assert.Empty(runner.Calls);
        Assert.False(AttachProbe.Running("abc", runner, false));
    }
}

/// <summary><c>test_version_update.ToolsTests</c>: the newest plugin version.</summary>
public sealed class ToolsTests
{
    private static readonly string Sha = new('a', 40);

    [Fact]
    public void LatestCommitParsesLsRemote()
    {
        var runner = new RecordingRunner(call => RecordingRunner.Result(call, stdout: $"{Sha}\tHEAD\n"));
        Assert.Equal(Sha, PluginUpdate.LatestCommit("acme/webshop", runner, name => name));
        Assert.Equal(["git", "ls-remote", "https://github.com/acme/webshop.git", "HEAD"], runner.Calls[0].Cmd);
        Assert.Equal("0", runner.Calls[0].Env!["GIT_TERMINAL_PROMPT"]);
    }

    [Fact]
    public void LatestCommitFailureRaises()
    {
        foreach (var (rc, output) in new[] { (1, "fatal: unable to access"), (0, string.Empty) })
        {
            var runner = new RecordingRunner(call => RecordingRunner.Result(call, rc, output));
            Assert.Throws<AiflowError>(() => PluginUpdate.LatestCommit("acme/webshop", runner, name => name));
        }
    }

    [Fact]
    public void UpdateRunsBothCommandsInOrderAndStopsOnFailure()
    {
        var results = new Queue<(int Rc, string Out)>([(0, "synced"), (1, "boom")]);
        var runner = new RecordingRunner(call =>
        {
            var (rc, output) = results.Dequeue();
            return RecordingRunner.Result(call, rc, output);
        });
        var e = Assert.Throws<AiflowError>(() => PluginUpdate.UpdatePlugin("acme-market", run: runner, need: name => name));
        Assert.Equal(
            [["plugin", "marketplace", "update", "acme-market"], ["plugin", "update", "aiflow@acme-market"]],
            runner.Args.Select(a => a.ToArray()));
        Assert.Contains("boom", e.Message, StringComparison.Ordinal);
    }
}
