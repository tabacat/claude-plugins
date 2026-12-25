using System.Text.Json.Nodes;
using Aiflow.Core.CliTools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Tools.Tests;

/// <summary>The sessions of tasks and coordinators on Claude Code: the real client, a fake claude and a fake holder.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class ClaudeSessionTests : IDisposable
{
    private const string OldThread = "11111111-2222-4333-8444-555555555555";

    private readonly TempEnv _env = new();
    private readonly string _root;
    private readonly FakeAgentCli _fake;

    public ClaudeSessionTests()
    {
        _root = Directory.CreateDirectory(Path.Combine(_env.Dir, "repo")).FullName;
        _env.Trust(_root);
        _fake = new FakeAgentCli(CliCatalog.Claude, _root);
    }

    public void Dispose() => _env.Dispose();

    private static LaunchSpec Worker => new() { Agent = "aiflow:worker", Name = "worker: a", Prompt = "go", Model = "opus" };

    private static List<string> Texts(JsonNode? list) => [.. ((JsonArray)list!).Select(x => JsonRead.Str(x))];

    private static JsonObject Options(JsonObject turn) => (JsonObject)turn["launch"]!["claude"]!;

    private static JsonObject Record(string sid) => HostedSessions.Read(sid)!;

    private string Start(LaunchSpec spec)
    {
        var (sid, output) = _fake.Cli.Launch(spec);
        Assert.Equal(string.Empty, output);
        return sid!;
    }

    [Fact]
    public void A_session_of_a_task_gets_the_agent_and_the_settings_of_its_role()
    {
        var sid = Start(Worker with { Effort = "high", Mode = "acceptEdits", WindowDefault = 300_000, Dirs = ["/data/design"] });

        var turn = Assert.Single(_fake.Turns);
        var options = Options(turn);
        Assert.Equal(("aiflow:worker", "opus", "high", "acceptEdits", 300_000L),
            (JsonRead.Str(options["agent"]), JsonRead.Str(options["model"]), JsonRead.Str(options["effort"]), JsonRead.Str(options["permissionMode"]),
                JsonRead.Int(options["autocompact"])));
        Assert.Contains("/data/design", Texts(options["additionalDirectories"]));
        Assert.False(options.ContainsKey("systemPrompt")); // the agent has its rules
        Assert.False(options.ContainsKey("allowedTools"));
        // a fork inherits the whole context and the model of its parent
        Assert.Equal("0", JsonRead.Str(options["settings"]!["env"]!["CLAUDE_CODE_FORK_SUBAGENT"]));
        Assert.False(((JsonObject)options["settings"]!).ContainsKey("statusLine"));
        Assert.Equal("go", JsonRead.Str(turn["prompt"]));

        // the hooks of the plugin take the session from Claude Code itself, not from the environment
        Assert.Equal(string.Empty, JsonRead.AsString(turn["env"]!["AIFLOW_SESSION"]));
        Assert.Equal(HostedSessions.JobDir(sid), JsonRead.Str(turn["env"]!["CLAUDE_JOB_DIR"]));
    }

    [Theory]
    [InlineData(CliCatalog.Claude)]
    [InlineData(CliCatalog.Qwen)]
    [InlineData(CliCatalog.Opencode)]
    public void The_browser_of_a_session_has_no_window(string tool)
    {
        var fake = new FakeAgentCli(tool, _root);

        var (sid, output) = fake.Cli.Launch(new LaunchSpec { Agent = "aiflow:worker", Name = "worker: a", Prompt = "go" });

        Assert.True(sid is not null, output);
        Assert.Equal("true", JsonRead.AsString(Assert.Single(fake.Turns)["env"]!["PLAYWRIGHT_MCP_HEADLESS"]));
    }

    [Fact]
    public void The_window_of_the_session_wins_over_the_default_of_its_role()
    {
        Start(Worker with { Window = 150_000, WindowDefault = 300_000 });

        Assert.Equal(150_000L, JsonRead.Int(Options(_fake.Turns[0])["autocompact"]));
    }

    [Fact]
    public void The_conversation_id_is_known_before_the_first_turn()
    {
        _fake.RunTurns = false;

        var sid = Start(Worker);

        var uuid = JsonRead.Str(Record(sid)["thread_id"]);
        Assert.True(Guid.TryParse(uuid, out _));
        Assert.Equal(uuid, _fake.Cli.SessionId(sid));
        var entry = _fake.Cli.Sessions()[sid];
        Assert.Equal((sid, uuid, "working"), (JsonRead.Str(entry["id"]), JsonRead.Str(entry["sessionId"]), JsonRead.Str(entry["state"])));
    }

    [Fact]
    public void A_coordinator_opens_without_a_turn_of_the_model()
    {
        var sid = Start(new LaunchSpec { Name = "aiflow-home", System = "home rules" });

        var turn = Assert.Single(_fake.Turns);
        Assert.Null(turn["prompt"]);
        Assert.False(Options(turn).ContainsKey("agent"));
        Assert.Equal(("claude_code", "home rules"),
            (JsonRead.Str(Options(turn)["systemPrompt"]!["preset"]), JsonRead.Str(Options(turn)["systemPrompt"]!["append"])));
        Assert.Equal(HostedSessions.Idle, JsonRead.Str(Record(sid)["status"]));
    }

    [Fact]
    public void A_session_is_resumed_by_its_short_id_and_by_its_conversation()
    {
        var sid = Start(Worker);
        var uuid = _fake.Cli.SessionId(sid)!;

        Assert.Equal((sid, string.Empty), _fake.Cli.Resume(sid, "one", new LaunchSpec()));
        Assert.Equal((sid, string.Empty), _fake.Cli.Resume(uuid, "two", new LaunchSpec()));

        Assert.Equal(["go", "one", "two"], _fake.Turns.Select(t => JsonRead.Str(t["prompt"])));
        Assert.Equal(uuid, _fake.Cli.SessionId(sid));
        Assert.Single(_fake.Cli.Sessions());
        Assert.Equal("aiflow:worker", JsonRead.Str(Options(_fake.Turns[^1])["agent"]));
    }

    [Fact]
    public void The_newest_session_of_a_conversation_goes_on_and_a_reviewer_never_does()
    {
        foreach (var (sid, at, extra) in new[]
        {
            ("claude-00000001", "2026-01-01T10:00:00+00:00", false), ("claude-00000002", "2026-01-02T10:00:00+00:00", false),
            ("claude-00000003", "2026-01-03T10:00:00+00:00", true),
        })
        {
            HostedSessions.Write(new JsonObject
            {
                ["sid"] = sid,
                ["tool"] = "claude",
                ["thread_id"] = OldThread,
                ["root"] = ClaudeEnv.NormCase(_root),
                ["cwd"] = _root,
                ["status"] = HostedSessions.Idle,
                ["started_at"] = at,
                ["launch_fixed"] = extra,
            });
        }

        Assert.Equal("claude-00000002", _fake.Cli.Resume(OldThread, "go", new LaunchSpec()).Sid);
        Assert.DoesNotContain("claude-00000003", _fake.Cli.Sessions().Keys);
    }

    [Fact]
    public void A_conversation_of_an_older_aiflow_goes_on_in_a_new_session()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "copy")).FullName;

        var (sid, _) = _fake.Cli.Resume(OldThread, "continue",
            new LaunchSpec { Agent = "aiflow:planner", Name = "planner: a", Cwd = folder, Model = "sonnet" });

        Assert.StartsWith("claude-", sid, StringComparison.Ordinal);
        Assert.Equal(OldThread, _fake.Cli.SessionId(sid!));
        // the holder resumes the conversation instead of starting one with this id
        Assert.Equal("true", AiflowJson.Line(Record(sid!)["adapter_state"]!["started"]));
        var turn = Assert.Single(_fake.Turns);
        Assert.Equal((folder, "continue", "aiflow:planner"), (JsonRead.Str(turn["cwd"]), JsonRead.Str(turn["prompt"]), JsonRead.Str(Options(turn)["agent"])));

        // the next wake finds the session of the import
        Assert.Equal(sid, _fake.Cli.Resume(OldThread, "more", new LaunchSpec()).Sid);
    }

    [Fact]
    public void Only_the_stop_of_an_old_id_runs_a_command_of_claude()
    {
        var sid = Start(Worker);
        _fake.Commands.Clear();

        Assert.True(_fake.Cli.Stop(sid));
        Assert.DoesNotContain(_fake.Commands, c => c.Contains("stop"));

        Assert.True(_fake.Cli.Stop("a1b2c3d4"));
        Assert.True(_fake.Cli.Rm("a1b2c3d4"));
        Assert.Equal([["/fake/bin/claude", "stop", "a1b2c3d4"], ["/fake/bin/claude", "stop", "a1b2c3d4"]], _fake.Commands);
        Assert.False(_fake.Cli.Stop("--help"));
    }

    [Fact]
    public void Reading_the_session_map_starts_no_program()
    {
        Start(Worker);
        _fake.Commands.Clear();
        _fake.Installed = false;

        Assert.Single(_fake.Cli.Sessions());

        Assert.Empty(_fake.Commands);
        var (sid, output) = _fake.Cli.Launch(Worker);
        Assert.Null(sid);
        Assert.Contains(CliCatalog.Find("claude")!.Install, output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_project_that_is_not_trusted_starts_nothing()
    {
        var sid = Start(Worker);
        File.Delete(Path.Combine(_env.ClaudeDir, ".claude.json"));

        foreach (var (none, output) in new[]
        {
            _fake.Cli.Launch(Worker), _fake.Cli.Resume(sid, "go", new LaunchSpec()), _fake.Cli.Resume(OldThread, "go", new LaunchSpec()),
        })
        {
            Assert.Null(none);
            Assert.True(ClaudeTrust.NotTrusted(output), output);
            Assert.Contains(_root, output, StringComparison.Ordinal);
        }

        Assert.Single(_fake.Turns);
        Assert.Single(HostedSessions.All()); // and leaves no record
    }

    [Fact]
    public void The_trust_of_the_project_covers_its_working_copy()
    {
        Start(Worker with { Worktree = "a" });

        Assert.Equal(Path.Combine(_root, ".claude", "worktrees", "a"), JsonRead.Str(_fake.Turns[0]["cwd"]));
    }

    [Fact]
    public void A_session_whose_holder_died_in_a_turn_is_lost_until_its_next_start()
    {
        _fake.RunTurns = false;
        var sid = Start(Worker);
        _fake.Live.Clear();

        var entry = _fake.Cli.Sessions()[sid];
        Assert.Equal("failed", JsonRead.Str(entry["state"]));
        Assert.False(entry.ContainsKey("pid"));

        _fake.RunTurns = true;
        Assert.Equal(sid, _fake.Cli.Resume(sid, "go on", new LaunchSpec()).Sid);
        Assert.Equal("done", JsonRead.Str(_fake.Cli.Sessions()[sid]["state"]));
        Assert.False(Record(sid).ContainsKey(HostedSessions.CrashedMark));
    }

    [Fact]
    public void A_turn_that_ended_with_an_error_waits_for_a_human()
    {
        _fake.FailTurn = true;

        var sid = Start(Worker);

        Assert.Equal("blocked", JsonRead.Str(_fake.Cli.Sessions()[sid]["state"]));
    }

    [Fact]
    public void A_new_working_copy_gets_the_ignored_files_the_project_names()
    {
        Git("init", "-q", "-b", "main");
        Put(".gitignore", ".env\n*.key\n.claude/settings.local.json\n.claude/worktrees/\nbuild/\n");
        Put(".worktreeinclude", ".env\nconfig/*.key\nnotes.txt\n.claude/\n");
        Put("app.txt", "app");
        Git("add", "-A");
        Git("-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "start");
        Put(".env", "A=1");
        Put("config/dev.key", "k");
        Put("other.key", "k");
        Put("notes.txt", "untracked, but git does not ignore it");
        Put("build/out.bin", "b");
        Put(".claude/settings.local.json", "{}");
        Put(".claude/worktrees/b/secret.txt", "of another task");
        var cli = new ClaudeHolderCli(_root, _fake.Seams with { Run = ProcessRunner.Default });

        var (path, error) = cli.EnsureWorktree("a");

        Assert.Null(error);
        Assert.Equal("A=1", File.ReadAllText(Path.Combine(path!, ".env")));
        Assert.True(File.Exists(Path.Combine(path!, "config", "dev.key")));
        Assert.True(File.Exists(Path.Combine(path!, ".claude", "settings.local.json")));
        Assert.All(["other.key", "notes.txt", "build", ".claude/worktrees"], p => Assert.False(Path.Exists(Path.Combine(path!, p)), p));

        // the files are copied once, into a new copy: the session may have changed them
        File.WriteAllText(Path.Combine(path!, ".env"), "A=2");
        cli.EnsureWorktree("a");
        Assert.Equal("A=2", File.ReadAllText(Path.Combine(path!, ".env")));
    }

    [Fact]
    public void A_new_working_copy_starts_from_the_base_branch_of_origin_not_from_the_local_one()
    {
        var origin = Path.Combine(_env.Dir, "origin.git");
        Git("init", "-q", "-b", "master");
        Git("init", "-q", "--bare", "-b", "master", origin);
        Git("remote", "add", "origin", origin);
        Commit("old");
        Git("push", "-q", "origin", "master");
        Commit("new");
        Git("push", "-q", "origin", "master");
        Git("reset", "-q", "--hard", "HEAD~1");
        Git("update-ref", "-d", "refs/remotes/origin/master"); // only a fetch can bring it
        var log = new List<string>();
        var cli = new ClaudeHolderCli(_root, _fake.Seams with { Run = ProcessRunner.Default, Log = log.Add });

        Assert.Equal("new", File.ReadAllText(Path.Combine(cli.EnsureWorktree("a").Path!, "app.txt")));
        Assert.Empty(log);

        // origin is out of reach: the last known base, and the log says so
        Git("remote", "set-url", "origin", Path.Combine(_env.Dir, "gone.git"));
        Assert.Equal("new", File.ReadAllText(Path.Combine(cli.EnsureWorktree("b").Path!, "app.txt")));
        Assert.Contains("origin/master", Assert.Single(log), StringComparison.Ordinal);

        void Commit(string text)
        {
            Put("app.txt", text);
            Git("add", "-A");
            Git("-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", text);
        }
    }

    [Theory]
    [InlineData("clean", "new", null)]
    [InlineData("changed", "edited", "uncommitted changes")]
    [InlineData("branch", "old", "another branch")]
    [InlineData("commit", "old", "fast-forward")]
    public void The_main_checkout_follows_origin_only_when_nothing_of_the_user_is_in_the_way(string state, string text, string? why)
    {
        var origin = Path.Combine(_env.Dir, "origin.git");
        Git("init", "-q", "-b", "master");
        Git("config", "user.name", "t");
        Git("config", "user.email", "t@example.com");
        Git("init", "-q", "--bare", "-b", "master", origin);
        Git("remote", "add", "origin", origin);
        Put("app.txt", "old");
        Git("add", "app.txt");
        Git("commit", "-q", "-m", "old");
        Put("app.txt", "new");
        Git("commit", "-q", "-a", "-m", "new");
        Git("push", "-q", "origin", "master");
        Git("reset", "-q", "--hard", "HEAD~1");
        switch (state)
        {
            case "changed":
                Put("app.txt", "edited");
                break;
            case "branch":
                Git("switch", "-q", "-c", "own");
                break;
            case "commit":
                Git("commit", "-q", "--allow-empty", "-m", "own");
                break;
        }

        var log = new List<string>();
        var cli = new ClaudeHolderCli(_root, _fake.Seams with { Run = ProcessRunner.Default, Log = log.Add });

        // the task starts from origin in every case
        Assert.Equal("new", File.ReadAllText(Path.Combine(cli.EnsureWorktree("a").Path!, "app.txt")));
        Assert.Equal(text, File.ReadAllText(Path.Combine(_root, "app.txt")));
        if (why is null)
        {
            Assert.Empty(log);
        }
        else
        {
            Assert.Contains(why, Assert.Single(log), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_file_that_cannot_be_copied_does_not_stop_the_launch()
    {
        Put(".worktreeinclude", ".env\n");
        var log = new List<string>();
        var seams = _fake.Seams with
        {
            Log = log.Add,
            Run = (argv, cwd, timeout, env) => argv.Contains("--ignored")
                ? new ProcessResult([.. argv], 128, string.Empty, "fatal: broken index")
                : _fake.Seams.Run(argv, cwd, timeout, env),
        };

        var (path, error) = new ClaudeHolderCli(_root, seams).EnsureWorktree("a");

        Assert.Equal((Path.Combine(_root, ".claude", "worktrees", "a"), null), (path, error));
        Assert.Contains(log, l => l.Contains("broken index", StringComparison.Ordinal));
    }

    private void Put(string file, string text)
    {
        var path = Path.Combine(_root, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private void Git(params string[] args)
    {
        var r = ProcessRunner.Run(["git", "-C", _root, .. args]);
        Assert.True(r.ExitCode == 0, r.Stderr);
    }
}
