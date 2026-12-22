using System.Text.Json.Nodes;
using Aiflow.Tools.Sessions;

namespace Aiflow.Tools.Tests;

/// <summary>The session router and the sessions aiflow hosts for Codex, with a fake codex.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class HostedSessionsTests : IDisposable
{
    private readonly TempEnv _env = new();
    private readonly string _root;
    private readonly FakeClaude _claude = new();
    private readonly FakeCodex _codex;

    public HostedSessionsTests()
    {
        _root = Path.Combine(_env.Dir, "repo");
        Directory.CreateDirectory(_root);
        _codex = new FakeCodex(_root);
    }

    public void Dispose() => _env.Dispose();

    private SessionClis Clis => new(_claude, [_codex.Cli]);

    private static List<string> Argv(JsonObject turn) => [.. ((JsonArray)turn["argv"]!).Select(a => Py.Str(a))];

    private static string Setting(List<string> argv, string key) =>
        argv.Where((a, i) => i > 0 && argv[i - 1] == "-c" && a.StartsWith(key + "=", StringComparison.Ordinal))
            .Select(a => a[(key.Length + 1)..]).Single();

    [Fact]
    public void The_router_picks_the_cli_by_tool_and_the_owner_by_the_id()
    {
        var clis = Clis;
        Assert.Equal("claude", clis.For(null).Tool);
        Assert.Equal("claude", clis.For("claude").Tool);
        Assert.Equal("codex", clis.For("codex").Tool);
        Assert.Throws<AiflowError>(() => clis.For("gemini")); // left the catalogue: an unknown CLI
        Assert.Throws<AiflowError>(() => clis.For("cursor"));

        Assert.Equal("codex", clis.Of("codex-1a2b3c4d").Tool);
        Assert.Equal("claude", clis.Of("a1b2c3d4").Tool);
        Assert.Equal("claude", clis.Of("cursor-1a2b3c4d").Tool); // no such hosted CLI: Claude Code, as before
        Assert.Equal(["codex", "qwen", "antigravity", "opencode", "cursor"],
            SessionClis.HostedOf(_root, new HostedSeams { Customs = () => [] }).Select(c => c.Tool));
        Assert.Equal("claude", SessionClis.EntryTool(new JsonObject { ["id"] = "s1" }));
        Assert.Equal("codex", SessionClis.EntryTool(new JsonObject { ["tool"] = "codex" }));
    }

    [Fact]
    public void One_map_holds_the_claude_sessions_and_the_hosted_ones_of_this_project()
    {
        _claude.Launch("aiflow:planner", "planner: a", "go");
        var (sid, _) = Clis.For("codex").Launch(new LaunchSpec { Agent = "aiflow:worker", Name = "worker: a", Prompt = "go" });
        new FakeCodex(Path.Combine(_env.Dir, "other")).Cli.Launch(new LaunchSpec { Name = "elsewhere", Prompt = "go" });

        var map = Clis.Sessions();

        Assert.Equal(new[] { "s1", sid! }.Order(StringComparer.Ordinal), map.Keys.Order(StringComparer.Ordinal));
        var entry = map[sid!];
        Assert.Equal(("worker: a", "codex", $"thread-{sid}", "done"),
            (Py.AsString(entry["name"]), Py.AsString(entry["tool"]), Py.AsString(entry["sessionId"]), Py.AsString(entry["state"])));
    }

    [Fact]
    public void A_turn_runs_codex_exec_with_the_settings_and_the_next_one_resumes_the_thread()
    {
        var cli = _codex.Cli;
        var (sid, output) = cli.Launch(new LaunchSpec
        {
            Agent = "aiflow:worker",
            Name = "worker: a",
            Prompt = "do it",
            Model = "gpt-5.2",
            Effort = "high",
            Mode = "acceptEdits",
            Window = 200_000,
            Dirs = [Path.Combine(_env.Dir, "shared")],
        });

        Assert.Equal(string.Empty, output);
        var first = Assert.Single(_codex.Turns);
        var argv = Argv(first);
        Assert.Equal(["/fake/bin/codex", "exec", "--json", "--skip-git-repo-check", "-C", _root], argv[..6]);
        Assert.Equal("-", argv[^1]);
        Assert.Equal("do it", Py.Str(first["prompt"]));
        Assert.Equal("\"workspace-write\"", Setting(argv, "sandbox_mode"));
        Assert.Equal("\"never\"", Setting(argv, "approval_policy"));
        Assert.Equal("true", Setting(argv, "sandbox_workspace_write.network_access"));
        Assert.Contains("shared", Setting(argv, "sandbox_workspace_write.writable_roots"));
        Assert.Contains(".job", Setting(argv, "sandbox_workspace_write.writable_roots"));
        Assert.Equal("\"gpt-5.2\"", Setting(argv, "model"));
        Assert.Equal("\"high\"", Setting(argv, "model_reasoning_effort"));
        Assert.Equal("200000", Setting(argv, "model_auto_compact_token_limit"));
        Assert.Contains("hook search-guard --cli codex", Setting(argv, "hooks"));
        Assert.Contains("--add-dir", argv);
        Assert.DoesNotContain("resume", argv);
        var instructions = Setting(argv, "developer_instructions");
        Assert.Contains("Codex", instructions);
        Assert.Contains(Directory.EnumerateFiles(Path.Combine(_env.AiflowHome, "app"), "worker.md", SearchOption.AllDirectories),
            p => p.Replace('\\', '/').Contains("/cli/codex/", StringComparison.Ordinal));

        var record = HostedSessions.Read(sid!)!;
        Assert.Equal((HostedSessions.Idle, $"thread-{sid}"), (Py.AsString(record["status"]), Py.AsString(record["thread_id"])));
        Assert.Equal("done", HostedSessions.LastWords(sid!));

        var (again, _) = cli.Resume(sid!, "next", new LaunchSpec { Effort = "minimal-not-in-catalogue" });
        Assert.Equal(sid, again);
        var second = Argv(_codex.Turns[^1]);
        Assert.Equal(["resume", $"thread-{sid}", "-"], second[^3..]);
        // an effort outside the catalogue is not passed: Codex keeps its own
        Assert.DoesNotContain(second, a => a.StartsWith("model_reasoning_effort=", StringComparison.Ordinal));
    }

    [Fact]
    public void A_resume_follows_the_window_of_the_project_until_the_session_has_its_own()
    {
        static (long?, string?, long?, string?) Window(string sid)
        {
            var r = HostedSessions.Read(sid)!;
            return (Py.Int(r["window"]), Py.AsString(r["window_source"]), Py.Int(r["window_default"]), Py.AsString(r["window_setting"]));
        }

        static LaunchSpec Role(long window) => new() { Name = "x", Prompt = "go", Window = window, WindowDefault = window, WindowSetting = "worker_context" };
        var (sid, _) = _codex.Cli.Launch(Role(220_000));
        Assert.Equal((220_000L, "project", 220_000L, "worker_context"), Window(sid!));

        _codex.Cli.Resume(sid!, "next", Role(300_000));
        Assert.Equal((300_000L, "project", 300_000L, "worker_context"), Window(sid!));

        HostedSessions.Update(sid!, r =>
        {
            r["window"] = 150_000;
            r["window_source"] = "session";
        });
        _codex.Cli.Resume(sid!, "next", Role(400_000));
        Assert.Equal((150_000L, "session", 400_000L, "worker_context"), Window(sid!));

        // a session of no project role: the default of aiflow, no setting to name
        var (other, _) = _codex.Cli.Launch(new LaunchSpec { Name = "y", Prompt = "go" });
        Assert.Equal((null, null, HostedCli.DefaultWindow, string.Empty), Window(other!));
    }

    [Fact]
    public void Full_access_only_for_bypass_permissions()
    {
        var (sid, _) = _codex.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go", Mode = "bypassPermissions" });

        var argv = Argv(_codex.Turns[^1]);
        Assert.Equal("\"danger-full-access\"", Setting(argv, "sandbox_mode"));
        Assert.DoesNotContain(argv, a => a.StartsWith("sandbox_workspace_write", StringComparison.Ordinal));
        Assert.NotNull(sid);
    }

    [Fact]
    public void A_task_session_gets_the_task_worktree_created_by_aiflow()
    {
        var (sid, _) = _codex.Cli.Launch(new LaunchSpec { Name = "worker: t1", Prompt = "go", Worktree = "t1" });

        var path = Path.Combine(_root, ".claude", "worktrees", "t1");
        var add = Assert.Single(_codex.Commands);
        Assert.Equal(["git", "-C", _root, "worktree", "add", "--detach", path], add);
        Assert.Equal(path, Py.Str(HostedSessions.Read(sid!)!["cwd"]));

        _codex.Cli.Launch(new LaunchSpec { Name = "worker: t1", Prompt = "go", Worktree = "t1" });
        Assert.Single(_codex.Commands); // it exists: no second git worktree add
    }

    [Fact]
    public void A_failed_turn_keeps_the_error_and_a_dead_host_becomes_a_failed_turn()
    {
        _codex.FailTurn = true;
        var (sid, _) = _codex.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });
        var record = HostedSessions.Read(sid!)!;
        Assert.Equal((HostedSessions.Failed, "model refused"), (Py.AsString(record["status"]), Py.AsString(record["error"])));
        Assert.Equal("blocked", Py.AsString(_codex.Cli.Sessions()[sid!]["state"]));

        _codex.FailTurn = false;
        _codex.RunTurns = false;
        var (live, _) = _codex.Cli.Launch(new LaunchSpec { Name = "y", Prompt = "go" });
        Assert.Equal("working", Py.AsString(_codex.Cli.Sessions()[live!]["state"]));
        _codex.Live.Clear(); // the host died without writing the end of its turn

        var entry = _codex.Cli.Sessions()[live!];
        Assert.Equal("blocked", Py.AsString(entry["state"]));
        Assert.Contains(Lang.L("без результата", "without a result"), Py.Str(entry["error"]));
        Assert.Equal(HostedSessions.Failed, Py.AsString(HostedSessions.Read(live!)!["status"]));
    }

    [Fact]
    public void The_queue_does_not_resume_a_running_or_an_attached_session()
    {
        _codex.RunTurns = false;
        var (sid, _) = _codex.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });
        Assert.Null(_codex.Cli.Resume(sid!, "more", new LaunchSpec()).Sid); // its turn still runs

        _codex.Finish(sid!);
        PyJson.Write(HostedSessions.ViewMarker(sid!), new JsonObject { ["pid"] = 4242 });
        _codex.Live.Add(4242);
        Assert.Equal(Attachment.External, _codex.Cli.Attached(sid!));
        Assert.Null(_codex.Cli.Resume(sid!, "more", new LaunchSpec()).Sid);

        _codex.Live.Remove(4242);
        Assert.Equal(Attachment.None, _codex.Cli.Attached(sid!));
        Assert.Equal(sid, _codex.Cli.Resume(sid!, "more", new LaunchSpec()).Sid);
    }

    [Fact]
    public void Stop_and_rm_end_the_host_and_remove_the_files()
    {
        _codex.RunTurns = false;
        var (sid, _) = _codex.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });
        var pid = Py.Int(HostedSessions.Read(sid!)!["pid"])!.Value;

        Assert.True(_codex.Cli.Stop(sid!));
        Assert.Equal([pid], _codex.Killed);
        Assert.Equal("stopped", Py.AsString(_codex.Cli.Sessions()[sid!]["state"]));

        Assert.True(_codex.Cli.Rm(sid!));
        Assert.Null(HostedSessions.Read(sid!));
        Assert.False(File.Exists(HostedSessions.EventLog(sid!)));
        Assert.Empty(_codex.Cli.Sessions());
    }

    [Fact]
    public void Without_codex_the_launch_fails_with_a_message()
    {
        _codex.Installed = false;
        var (sid, output) = _codex.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });
        Assert.Null(sid);
        Assert.Contains("codex", output);
        Assert.Empty(_codex.Turns);
    }

    [Fact]
    public void The_interactive_command_resumes_the_thread_in_the_session_folder()
    {
        var (sid, _) = _codex.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });

        var command = _codex.Cli.Interactive(sid!)!;
        Assert.Equal(["/fake/bin/codex", "resume", $"thread-{sid}", "-C", _root], command.Take(5));
        Assert.DoesNotContain("exec", command);
        Assert.Equal(["aiflow", "session-view", sid!], _codex.Cli.AttachCommand(sid!, running: true));
    }

    [Fact]
    public void Tokens_come_from_the_event_log_and_the_cost_only_with_a_price()
    {
        var (sid, _) = _codex.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go", Model = "gpt-5.2" });
        _codex.Cli.Resume(sid!, "again", new LaunchSpec());

        var totals = HostedSessions.Totals(sid!)!;
        var row = (JsonObject)totals.Models["gpt-5.2"]!;
        Assert.Equal((2000L, 400L, 600L), (Py.Int(row["input"]), Py.Int(row["cache_read"]), Py.Int(row["output"])));

        var meta = SessionMeter.Measure(sid!, "gpt-5.2", 0, Prices.Table(), Prices.Windows());
        Assert.Equal(2600, meta.Tokens);
        Assert.Null(meta.Cost);
    }

    [Fact]
    public void The_cost_comes_from_an_own_price_and_the_context_from_the_launch_window_or_an_own_window()
    {
        var (sid, _) = _codex.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go", Model = "gpt-5.2" });
        _codex.Cli.Resume(sid!, "again", new LaunchSpec());

        // no window of the launch and none known for the model: no share
        Assert.Null(SessionMeter.Measure(sid!, "gpt-5.2", 0, Prices.Table(), Prices.Windows()).Context);
        // the window of the launch (`*_context`): the input of the last turn, 1200, over 4000
        Assert.Equal(30, SessionMeter.Measure(sid!, "gpt-5.2", 4000, Prices.Table(), Prices.Windows()).Context);

        PyJson.Write(Path.Combine(_env.AiflowHome, "config.json"), new JsonObject
        {
            ["prices"] = new JsonObject { ["gpt-5"] = new JsonObject { ["input"] = 1.0, ["output"] = 10.0, ["cache_read"] = 0.1 } },
            ["context_windows"] = new JsonObject { ["gpt-5"] = 10_000 },
        });
        var meta = SessionMeter.Measure(sid!, "gpt-5.2", 0, Prices.Table(), Prices.Windows());

        // 2000 input, 600 output, 400 cached, per million tokens
        Assert.Equal((2000 * 1.0 + 600 * 10.0 + 400 * 0.1) / 1_000_000, meta.Cost!.Value, 9);
        Assert.Equal(12, meta.Context);
    }

    [Fact]
    public void The_task_usage_counts_each_turn_once_with_its_step()
    {
        var (sid, _) = _codex.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go", Model = "gpt-5.2" });
        _codex.Cli.Resume(sid!, "again", new LaunchSpec());

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var usage = Transcripts.Usage(sid!, seen, at => at is null ? null : "work")!;

        Assert.Equal((2000L, 600L, 400L, 2L, 0L), (Py.Int(usage["input"]), Py.Int(usage["output"]), Py.Int(usage["cache_read"]),
            Py.Int(usage["cycles"]), Py.Int(usage["sub_cycles"])));
        Assert.Equal("gpt-5.2", Py.AsString(usage["model"]));
        Assert.Equal(2L, Py.Int(usage["models"]!["gpt-5.2"]!["cycles"]));
        Assert.Equal(2L, Py.Int(usage["steps"]!["work"]!["cycles"]));

        var again = Transcripts.Usage(sid!, seen)!; // counted in another session of the task already
        Assert.Equal((0L, 0L), (Py.Int(again["input"]), Py.Int(again["cycles"])));
        Assert.Null(Transcripts.Usage("codex-00000000"));
    }

    [Fact]
    public void The_conversation_has_the_prompts_the_answers_and_the_tools_in_one_line()
    {
        var (sid, _) = _codex.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "do it" });
        foreach (var item in new[]
        {
            new JsonObject { ["type"] = "command_execution", ["command"] = "git   status", ["exit_code"] = 0 },
            new JsonObject { ["type"] = "file_change", ["changes"] = new JsonArray(new JsonObject { ["path"] = "src/A.cs" }) },
            new JsonObject { ["type"] = "mcp_tool_call", ["server"] = "aiflow", ["tool"] = "aiflow_tasks" },
            new JsonObject { ["type"] = "reasoning", ["text"] = "hidden" },
        })
        {
            HostedSessions.Append(sid!, PyJson.Line(new JsonObject { ["type"] = "item.completed", ["item"] = item }));
        }

        var (messages, total) = Transcripts.Messages(sid!);

        Assert.Equal(5, total);
        Assert.Equal(
            [("user", "do it"), ("assistant", "done"), ("tool", "Bash: git status"), ("tool", "Edit: A.cs"), ("tool", "aiflow.aiflow_tasks")],
            messages.Select(m => (Py.Str(m["who"]), Py.Str(m["text"]))));
        Assert.All(messages, m => Assert.NotNull(Py.AsString(m["at"])));
        Assert.Equal(2, Transcripts.Messages(sid!, limit: 2).Messages.Count);
    }

    [Theory]
    [InlineData("opus")]
    [InlineData("sonnet[1m]")]
    [InlineData("claude-opus-5-5")]
    public void A_model_of_claude_code_left_in_the_row_is_not_passed_to_codex(string model)
    {
        var (sid, _) = _codex.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go", Model = model });

        Assert.DoesNotContain(Argv(_codex.Turns[^1]), a => a.StartsWith("model=", StringComparison.Ordinal));
        Assert.Null(HostedSessions.Read(sid!)!["model"]);
    }

    [Fact]
    public void Toml_strings_escape_quotes_backslashes_and_new_lines()
    {
        Assert.Equal("\"a\\\"b\\\\c\\nd\"", CodexCli.Toml("a\"b\\c\nd"));
        var hooks = CodexCli.Hooks(["C:/Program Files/aiflow.exe"]);
        Assert.Contains("\\\"C:/Program Files/aiflow.exe\\\" hook inbox --cli codex", hooks);
        Assert.Contains("Stop = [", hooks);
    }
}
