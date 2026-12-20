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
            Assert.Equal("""{"env": {"CLAUDE_CODE_FORK_SUBAGENT": "0"}, "statusLine": {"type": "command", "command": "aiflow hook statusline"}}""",
                PyJson.Line(settings));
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
    public void LaunchWithoutAnAgentStartsAPlainSession()
    {
        var runner = new RecordingRunner(call => RecordingRunner.Result(call, stdout: "backgrounded · abc12345"));
        var (sid, _) = new Claude(".", "claude", runner, NoEnv).Launch(null, "aiflow-home", null, system: "rules");
        Assert.Equal("abc12345", sid);
        var cmd = runner.Calls[0].Cmd.ToList();
        Assert.DoesNotContain("--agent", cmd);
        Assert.Equal(["claude", "--bg", "--name", "aiflow-home"], cmd.Take(4));
    }

    [Fact]
    public void ResumeWithoutAPromptAddsNoMessage()
    {
        var runner = new RecordingRunner(call => RecordingRunner.Result(call, stdout: "backgrounded · abc12345"));
        var claude = new Claude(".", "claude", runner, NoEnv);
        claude.Resume("uuid-1", "hello");
        claude.Resume("uuid-1", null);
        var (with, without) = (runner.Calls[0].Cmd.ToList(), runner.Calls[1].Cmd.ToList());
        Assert.Equal("hello", with[^1]);
        Assert.Equal(with[..^1], without);
    }

    [Fact]
    public void AttachedFoldersAreAddedOneFlagEachAndAnOptionFollowsThem()
    {
        var runner = new RecordingRunner(call => RecordingRunner.Result(call, stdout: "backgrounded · abc12345"));
        var claude = new Claude(".", "claude", runner, NoEnv);
        string[] dirs = ["/data/design", "/data/specs"];
        claude.Launch("aiflow:worker", "worker: a", "go", dirs: dirs);
        claude.Resume("uuid-1", "continue", dirs: dirs);
        claude.Launch("aiflow:worker", "worker: b", "go");
        foreach (var (call, prompt) in new[] { (runner.Calls[0], "go"), (runner.Calls[1], "continue") })
        {
            var cmd = call.Cmd.ToList();
            var at = cmd.IndexOf("--add-dir");
            Assert.Equal(["--add-dir", "/data/design", "--add-dir", "/data/specs"], cmd.Skip(at).Take(4));

            // --add-dir is variadic: the token after its last value must be an option, or the prompt becomes a folder
            Assert.StartsWith("--", cmd[at + 4]);
            Assert.Equal(prompt, cmd[^1]);
        }

        Assert.DoesNotContain("--add-dir", runner.Calls[2].Cmd);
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
            var runner = new RecordingRunner(call => RecordingRunner.Result(call, stdout: "1 0 other\n12 1 " + line + "\n"));
            Assert.Equal(expected ? Attachment.External : Attachment.None, AttachProbe.Find("abc12345", run: runner.Run, windows: windows));
            Assert.Equal(windows ? "powershell" : "ps", runner.Calls[0].Cmd[0]);
        }
    }

    [Fact]
    public void AttachOfABadIdOrAFailedListIsNone()
    {
        var runner = new RecordingRunner(call => throw new AiflowError("not found: ps"));
        Assert.Equal(Attachment.None, AttachProbe.Find("a b", run: runner.Run, windows: false));
        Assert.Equal(Attachment.None, AttachProbe.Find(null, run: runner.Run, windows: false));
        Assert.Empty(runner.Calls);
        Assert.Equal(Attachment.None, AttachProbe.Find("abc", run: runner.Run, windows: false));
    }

    [Fact]
    public void AttachUnderAPanelConsoleIsThePanel()
    {
        // the panel console runs cmd.exe, and claude attach is its child (a node process under it on Windows)
        const string List = "1 0 explorer.exe\n40 1 cmd.exe /c claude attach abc12345\n41 40 node claude.js attach abc12345\n";
        var runner = new RecordingRunner(call => RecordingRunner.Result(call, stdout: List));
        Assert.Equal(Attachment.Panel, AttachProbe.Find("abc12345", new HashSet<long> { 40 }, runner.Run, false));
        // only the child is registered: the cmd.exe line above it is an attach outside the panel
        Assert.Equal(Attachment.External, AttachProbe.Find("abc12345", new HashSet<long> { 41 }, runner.Run, false));
        Assert.Equal(Attachment.External, AttachProbe.Find("abc12345", new HashSet<long>(), runner.Run, false));
    }

    [Fact]
    public void AnotherAttachBesidesThePanelIsExternal()
    {
        const string List = "40 1 claude attach abc12345\n70 2 claude attach abc12345\n";
        var runner = new RecordingRunner(call => RecordingRunner.Result(call, stdout: List));
        Assert.Equal(Attachment.External, AttachProbe.Find("abc12345", new HashSet<long> { 40 }, runner.Run, false));
    }

    [Fact]
    public void PanelRegistryGivesTheLivePidsOfASession()
    {
        var dir = Directory.CreateTempSubdirectory("aiflow-terminals-");
        try
        {
            var path = Path.Combine(dir.FullName, PanelAttaches.FileName);
            Assert.Empty(PanelAttaches.Pids(path, "abc12345")); // no file: no panel console
            PanelAttaches.Write(path, [("abc12345", 40), ("abc12345", 41), ("other", 50)]);
            Assert.Equal([40L], PanelAttaches.Pids(path, "abc12345", pid => pid == 40));
            File.WriteAllText(path, "{broken");
            Assert.Empty(PanelAttaches.Pids(path, "abc12345", _ => true));
        }
        finally
        {
            dir.Delete(true);
        }
    }
}
