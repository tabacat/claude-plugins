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

    private SessionClis Clis => new([_claude, _codex.Cli]);

    // the launch a holder start got, and its thread/start params
    private static JsonObject Launch(JsonObject turn) => (JsonObject)turn["launch"]!;

    private static JsonObject Thread(JsonObject turn) => (JsonObject)Launch(turn)["codex"]!["thread"]!;

    private static JsonObject Config(JsonObject turn) => (JsonObject)Thread(turn)["config"]!;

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
        Assert.Same(_claude, clis.Of("claude-1a2b3c4d"));
        Assert.Same(_claude, clis.Of("a1b2c3d4")); // a background session of an older aiflow
        Assert.IsType<ClaudeHolderCli>(SessionClis.HostedFor("claude", _root));
        Assert.IsType<ClaudeHolderCli>(SessionClis.OwnerOf("claude-1a2b3c4d", _root));
        Assert.IsType<CodexCli>(SessionClis.OwnerOf("codex-1a2b3c4d", _root));
        Assert.Null(SessionClis.OwnerOf("a1b2c3d4", _root));
        Assert.Equal("claude", clis.Of("cursor-1a2b3c4d").Tool); // no such CLI here
        Assert.Equal(["claude", "codex", "qwen", "antigravity", "opencode", "cursor"],
            SessionClis.HostedOf(_root, new HostedSeams { Customs = () => [] }).Select(c => c.Tool));
        Assert.Equal("claude", SessionClis.EntryTool(new JsonObject { ["id"] = "s1" }));
        Assert.Equal("codex", SessionClis.EntryTool(new JsonObject { ["tool"] = "codex" }));
    }

    [Fact]
    public void One_map_holds_the_claude_sessions_and_the_hosted_ones_of_this_project()
    {
        _claude.Launch(new LaunchSpec { Agent = "aiflow:planner", Name = "planner: a", Prompt = "go" });
        var (sid, _) = Clis.For("codex").Launch(new LaunchSpec { Agent = "aiflow:worker", Name = "worker: a", Prompt = "go" });
        new FakeCodex(Path.Combine(_env.Dir, "other")).Cli.Launch(new LaunchSpec { Name = "elsewhere", Prompt = "go" });

        var map = Clis.Sessions();

        Assert.Equal(new[] { FakeClaude.Sid(1), sid! }.Order(StringComparer.Ordinal), map.Keys.Order(StringComparer.Ordinal));
        var entry = map[sid!];
        Assert.Equal(("worker: a", "codex", $"thread-{sid}", "done"),
            (JsonRead.AsString(entry["name"]), JsonRead.AsString(entry["tool"]), JsonRead.AsString(entry["sessionId"]), JsonRead.AsString(entry["state"])));
    }

    [Fact]
    public void A_session_starts_a_holder_on_codex_app_server_with_the_settings_and_the_next_one_continues_the_thread()
    {
        var cli = _codex.Cli;
        var shared = Path.Combine(_env.Dir, "shared");
        var (sid, output) = cli.Launch(new LaunchSpec
        {
            Agent = "aiflow:worker",
            Name = "worker: a",
            Prompt = "do it",
            Model = "gpt-5.2",
            Effort = "high",
            Mode = "acceptEdits",
            Window = 200_000,
            Dirs = [shared],
        });

        Assert.Equal(string.Empty, output);
        Assert.StartsWith("codex-", sid, StringComparison.Ordinal);
        var first = Assert.Single(_codex.Turns);
        var argv = ((JsonArray)first["argv"]!).Select(a => JsonRead.Str(a)).ToList();
        Assert.Equal([FakeCodex.HolderExe, "--home", _env.AiflowHome, "--start", argv[4], "--sid", sid!], argv);
        Assert.Equal("do it", JsonRead.Str(first["prompt"]));
        var launch = Launch(first);
        Assert.Equal(("codex", "codex-cli 0.179.0", 0L), (JsonRead.AsString(launch["harness"]), JsonRead.AsString(launch["version"]), JsonRead.Int(launch["major"])));
        Assert.Equal(["/fake/bin/codex", "app-server"], ((JsonArray)launch["serve_argv"]!).Select(a => JsonRead.Str(a)));
        Assert.Equal((_root, "gpt-5.2", "high"), (JsonRead.Str(launch["cwd"]), JsonRead.AsString(launch["model"]), JsonRead.AsString(launch["effort"])));
        Assert.Equal(sid, JsonRead.AsString(launch["env"]!["AIFLOW_SESSION"]));
        Assert.Equal("high", JsonRead.AsString(launch["codex"]!["turn"]!["effort"]));

        var thread = Thread(first);
        Assert.Equal((_root, "gpt-5.2", "workspace-write", "on-request"),
            (JsonRead.Str(thread["cwd"]), JsonRead.AsString(thread["model"]), JsonRead.AsString(thread["sandbox"]), JsonRead.AsString(thread["approvalPolicy"])));
        Assert.Contains("Codex", JsonRead.Str(thread["developerInstructions"]));
        Assert.Contains(Directory.EnumerateFiles(Path.Combine(_env.AiflowHome, "app"), "worker.md", SearchOption.AllDirectories),
            p => p.Replace('\\', '/').Contains("/cli/codex/", StringComparison.Ordinal));

        // the config of codex: typed values under dotted keys
        var config = Config(first);
        Assert.Equal(System.Text.Json.JsonValueKind.True, config["sandbox_workspace_write.network_access"]!.GetValueKind());
        var roots = ((JsonArray)config["sandbox_workspace_write.writable_roots"]!).Select(r => JsonRead.Str(r)).ToList();
        Assert.Equal([HostedSessions.JobDir(sid!), shared], roots);
        Assert.Equal(System.Text.Json.JsonValueKind.Number, config["model_auto_compact_token_limit"]!.GetValueKind());
        Assert.Equal(200_000L, JsonRead.Int(config["model_auto_compact_token_limit"]));
        Assert.Equal("aiflow", JsonRead.AsString(config["mcp_servers.aiflow.command"]));
        Assert.Equal(["mcp"], ((JsonArray)config["mcp_servers.aiflow.args"]!).Select(a => JsonRead.Str(a)));
        Assert.Equal("aiflow hook search-guard --cli codex", JsonRead.AsString(config["hooks"]!["PreToolUse"]![0]!["hooks"]![0]!["command"]));

        var record = HostedSessions.Read(sid!)!;
        Assert.Equal((HostedSessions.Idle, $"thread-{sid}"), (JsonRead.AsString(record["status"]), JsonRead.AsString(record["thread_id"])));
        Assert.Equal((HolderCli.Runner, HolderEvents.Format), (JsonRead.AsString(record["runner"]), JsonRead.AsString(record["format"])));
        Assert.Equal("done", HostedSessions.LastWords(sid!));

        // the holder closed after its turn: the next message starts a holder on the same thread
        var (again, _) = cli.Resume(sid!, "next", new LaunchSpec { Effort = "minimal-not-in-catalogue" });
        Assert.Equal(sid, again);
        var second = _codex.Turns[^1];
        Assert.Equal("next", JsonRead.Str(second["prompt"]));
        Assert.Equal($"thread-{sid}", JsonRead.AsString(HostedSessions.Read(sid!)!["thread_id"]));
        // an effort outside the catalogue is not passed: Codex keeps its own
        Assert.Null(Launch(second)["effort"]);
        Assert.Empty((JsonObject)Launch(second)["codex"]!["turn"]!);
    }

    [Fact]
    public void A_message_to_a_live_holder_goes_over_its_channel()
    {
        _codex.KeepHolder = true;
        var (sid, _) = _codex.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });

        Assert.Equal(sid, _codex.Cli.Resume(sid!, "more", new LaunchSpec()).Sid);

        Assert.Single(_codex.Turns, t => t["launch"] is not null); // one holder start
        var send = Assert.Single(_codex.Channel);
        Assert.Equal(("send", "more"), (JsonRead.AsString(send["cmd"]), JsonRead.AsString(send["text"])));
        Assert.Equal(2, File.ReadAllLines(HostedSessions.EventLog(sid!)).Count(l => l.Contains("\"turn_start\"", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_resume_follows_the_window_of_the_project_until_the_session_has_its_own()
    {
        static (long?, string?, long?, string?) Window(string sid)
        {
            var r = HostedSessions.Read(sid)!;
            return (JsonRead.Int(r["window"]), JsonRead.AsString(r["window_source"]), JsonRead.Int(r["window_default"]), JsonRead.AsString(r["window_setting"]));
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

        var thread = Thread(_codex.Turns[^1]);
        Assert.Equal(("danger-full-access", "never"), (JsonRead.AsString(thread["sandbox"]), JsonRead.AsString(thread["approvalPolicy"])));
        Assert.DoesNotContain(Config(_codex.Turns[^1]), kv => kv.Key.StartsWith("sandbox_workspace_write", StringComparison.Ordinal));
        Assert.NotNull(sid);
    }

    [Fact]
    public void A_task_session_gets_the_task_worktree_created_by_aiflow()
    {
        var (sid, _) = _codex.Cli.Launch(new LaunchSpec { Name = "worker: t1", Prompt = "go", Worktree = "t1" });

        var path = Path.Combine(_root, ".claude", "worktrees", "t1");
        var add = Assert.Single(_codex.Commands, c => c.Contains("worktree"));
        Assert.Equal(["git", "-C", _root, "worktree", "add", "--detach", path, "refs/remotes/origin/master"], add);
        Assert.Equal(path, JsonRead.Str(HostedSessions.Read(sid!)!["cwd"]));

        _codex.Cli.Launch(new LaunchSpec { Name = "worker: t1", Prompt = "go", Worktree = "t1" });
        Assert.Single(_codex.Commands, c => c.Contains("worktree")); // it exists: no second git worktree add
    }

    [Fact]
    public void A_failed_turn_keeps_the_error_and_a_dead_host_becomes_a_failed_turn()
    {
        _codex.FailTurn = true;
        var (sid, _) = _codex.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });
        var record = HostedSessions.Read(sid!)!;
        Assert.Equal((HostedSessions.Failed, "model refused"), (JsonRead.AsString(record["status"]), JsonRead.AsString(record["error"])));
        Assert.Equal("blocked", JsonRead.AsString(_codex.Cli.Sessions()[sid!]["state"]));

        _codex.FailTurn = false;
        _codex.RunTurns = false;
        var (live, _) = _codex.Cli.Launch(new LaunchSpec { Name = "y", Prompt = "go" });
        Assert.Equal("working", JsonRead.AsString(_codex.Cli.Sessions()[live!]["state"]));
        _codex.Live.Clear(); // the host died without writing the end of its turn

        var entry = _codex.Cli.Sessions()[live!];
        Assert.Equal("blocked", JsonRead.AsString(entry["state"]));
        Assert.Contains(Lang.L("без результата", "without a result"), JsonRead.Str(entry["error"]));
        Assert.Equal(HostedSessions.Failed, JsonRead.AsString(HostedSessions.Read(live!)!["status"]));
    }

    [Fact]
    public void A_message_to_a_running_session_goes_into_its_turn()
    {
        _codex.RunTurns = false;
        var (sid, _) = _codex.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });
        Assert.Equal("working", JsonRead.AsString(_codex.Cli.Sessions()[sid!]["state"]));

        // the holder of the running turn takes it (it steers the message into the turn)
        Assert.Equal(sid, _codex.Cli.Resume(sid!, "more", new LaunchSpec()).Sid);
        Assert.Equal("more", JsonRead.AsString(Assert.Single(_codex.Channel)["text"]));
        Assert.Single(_codex.Turns, t => t["launch"] is not null);

        Assert.Equal(HostedSessions.Idle, JsonRead.AsString(_codex.Finish(sid!)!["status"]));
    }

    [Fact]
    public void Stop_and_rm_end_the_host_and_remove_the_files()
    {
        _codex.RunTurns = false;
        var (sid, _) = _codex.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });
        var pid = JsonRead.Int(HostedSessions.Read(sid!)!["pid"])!.Value;

        Assert.True(_codex.Cli.Stop(sid!));
        Assert.Equal([pid], _codex.Killed);
        Assert.Equal("stopped", JsonRead.AsString(_codex.Cli.Sessions()[sid!]["state"]));

        Assert.True(_codex.Cli.Rm(sid!));
        Assert.Null(HostedSessions.Read(sid!));
        Assert.False(File.Exists(HostedSessions.EventLog(sid!)));
        Assert.Empty(_codex.Cli.Sessions());
    }

    private static JsonObject Record(string sid, string name) => new() { ["sid"] = sid, ["name"] = name };

    private static IEnumerable<string> Names(string? home = null) =>
        HostedSessions.All(home).Select(r => JsonRead.Str(r["name"])).Order(StringComparer.Ordinal);

    [Fact]
    public void All_sees_a_changed_a_new_and_a_removed_record_and_keeps_the_unchanged_one()
    {
        HostedSessions.Write(Record("codex-00000001", "one"));
        HostedSessions.Write(Record("codex-00000002", "two"));
        var before = HostedSessions.All().ToDictionary(r => JsonRead.Str(r["name"]));

        HostedSessions.Write(Record("codex-00000002", "two, changed"));
        HostedSessions.Write(Record("codex-00000003", "three"));
        Assert.Equal(["one", "three", "two, changed"], Names());
        Assert.Same(before["one"], HostedSessions.All().Single(r => JsonRead.Str(r["name"]) == "one")); // not parsed again

        HostedSessions.Remove("codex-00000001");
        Assert.Equal(["three", "two, changed"], Names());
    }

    [Fact]
    public void All_keeps_the_homes_apart()
    {
        var other = Path.Combine(_env.Dir, "other-home");
        HostedSessions.Write(Record("codex-00000001", "here"));
        HostedSessions.Write(Record("codex-00000001", "there"), other);

        Assert.Equal(["here"], Names());
        Assert.Equal(["there"], Names(other));
        Assert.Equal(["here"], Names());
    }

    [Fact]
    public void All_leaves_out_a_broken_record_until_it_is_repaired()
    {
        HostedSessions.Write(Record("codex-00000001", "one"));
        Assert.Equal(["one"], Names());

        File.WriteAllText(HostedSessions.RecordPath("codex-00000001"), "{\"sid\": ");
        Assert.Empty(Names());

        HostedSessions.Write(Record("codex-00000001", "repaired"));
        Assert.Equal(["repaired"], Names());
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
    public void The_console_follows_the_events_and_there_is_no_native_codex_console()
    {
        var (sid, _) = _codex.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });

        Assert.Null(_codex.Cli.Interactive(sid!));
        Assert.Equal(["aiflow", "session-events", sid!, "--chat"], _codex.Cli.AttachCommand(sid!, running: true));
    }

    [Fact]
    public void Without_a_holder_program_the_launch_fails_with_its_error()
    {
        var codex = new FakeCodex(_root);
        var cli = new CodexCli(_root, codex.Seams with { Holder = _ => (null, "no aiflow-holder here") });

        var (sid, output) = cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });

        Assert.Null(sid);
        Assert.Equal("no aiflow-holder here", output);
    }

    [Fact]
    public void The_launch_names_the_full_codex_version_or_none_when_codex_does_not_answer()
    {
        _codex.Version = "codex-cli 1.2.3-alpha";
        _codex.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });
        Assert.Equal(("codex-cli 1.2.3-alpha", 1L), (JsonRead.AsString(Launch(_codex.Turns[^1])["version"]), JsonRead.Int(Launch(_codex.Turns[^1])["major"])));

        var silent = new CodexCli(_root, _codex.Seams with { Run = (argv, _, _, _) => new ProcessResult([.. argv], 1, string.Empty, "unknown") });
        Assert.NotNull(silent.Launch(new LaunchSpec { Name = "y", Prompt = "go" }).Sid);
        Assert.Null(Launch(_codex.Turns[^1])["version"]);
        Assert.Equal(0, CodexCli.Major(null));
    }

    [Fact]
    public void Tokens_come_from_the_event_log_and_the_cost_only_with_a_price()
    {
        var (sid, _) = _codex.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go", Model = "gpt-5.2" });
        _codex.Cli.Resume(sid!, "again", new LaunchSpec());

        var totals = HostedSessions.Totals(sid!)!;
        var row = (JsonObject)totals.Models["gpt-5.2"]!;
        Assert.Equal((2000L, 400L, 600L), (JsonRead.Int(row["input"]), JsonRead.Int(row["cache_read"]), JsonRead.Int(row["output"])));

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

        AiflowJson.Write(Path.Combine(_env.AiflowHome, "config.json"), new JsonObject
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

        Assert.Equal((2000L, 600L, 400L, 2L, 0L), (JsonRead.Int(usage["input"]), JsonRead.Int(usage["output"]), JsonRead.Int(usage["cache_read"]),
            JsonRead.Int(usage["cycles"]), JsonRead.Int(usage["sub_cycles"])));
        Assert.Equal("gpt-5.2", JsonRead.AsString(usage["model"]));
        Assert.Equal(2L, JsonRead.Int(usage["models"]!["gpt-5.2"]!["cycles"]));
        Assert.Equal(2L, JsonRead.Int(usage["steps"]!["work"]!["cycles"]));

        var again = Transcripts.Usage(sid!, seen)!; // counted in another session of the task already
        Assert.Equal((0L, 0L), (JsonRead.Int(again["input"]), JsonRead.Int(again["cycles"])));
        Assert.Null(Transcripts.Usage("codex-00000000"));
    }

    [Fact]
    public void The_conversation_has_the_prompts_the_answers_and_the_tools_in_one_line()
    {
        var (sid, _) = _codex.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "do it" });
        var seq = 10;
        foreach (var line in new[]
        {
            new JsonObject { ["kind"] = "tool", ["id"] = "fc_1", ["name"] = "apply_patch", ["input"] = new JsonObject { ["path"] = "src/A.cs" }, ["status"] = "done" },
            new JsonObject { ["kind"] = "tool", ["id"] = "mcp_1", ["name"] = "aiflow.aiflow_tasks", ["input"] = new JsonObject(), ["status"] = "done" },
            new JsonObject { ["kind"] = "reasoning", ["id"] = "rs_1", ["text"] = "hidden" },
        })
        {
            line["v"] = 1;
            line["seq"] = ++seq;
            line["at"] = Time.Iso();
            line["turn"] = 1;
            HostedSessions.Append(sid!, AiflowJson.Line(line));
        }

        var (messages, total) = Transcripts.Messages(sid!);

        Assert.Equal(5, total);
        Assert.Equal(
            [("user", "do it"), ("tool", "Bash: git status"), ("assistant", "done"), ("tool", "Write: A.cs"), ("tool", "aiflow.aiflow_tasks")],
            messages.Select(m => (JsonRead.Str(m["who"]), JsonRead.Str(m["text"]))));
        Assert.All(messages, m => Assert.NotNull(JsonRead.AsString(m["at"])));
        Assert.Equal(2, Transcripts.Messages(sid!, limit: 2).Messages.Count);
    }

    [Fact]
    public void The_log_of_an_old_codex_exec_session_is_still_read()
    {
        var sid = HostedSessions.NewSid("codex");
        HostedSessions.Write(new JsonObject
        {
            ["sid"] = sid,
            ["tool"] = "codex",
            ["thread_id"] = "thread-old",
            ["name"] = "old",
            ["root"] = ClaudeEnv.NormCase(Path.GetFullPath(_root)),
            ["cwd"] = _root,
            ["model"] = "gpt-5.2",
            ["status"] = HostedSessions.Idle,
            ["started_at"] = Time.Iso(),
            ["turn"] = new JsonObject { ["prompt"] = "do it" },
        });
        foreach (var line in new JsonObject[]
        {
            new() { ["type"] = "thread.started", ["thread_id"] = "thread-old" },
            new() { ["type"] = "turn.started" },
            new() { ["type"] = "item.completed", ["item"] = new JsonObject { ["type"] = "command_execution", ["command"] = "git   status", ["exit_code"] = 0 } },
            new() { ["type"] = "item.completed", ["item"] = new JsonObject { ["id"] = "item_0", ["type"] = "agent_message", ["text"] = "old reply" } },
            new()
            {
                ["type"] = "turn.completed",
                ["usage"] = new JsonObject { ["input_tokens"] = 1200, ["cached_input_tokens"] = 200, ["output_tokens"] = 300 },
            },
        })
        {
            HostedSessions.Append(sid, AiflowJson.Line(line));
        }

        Assert.Equal("old reply", HostedSessions.LastWords(sid));
        Assert.Contains(Transcripts.Messages(sid).Messages, m => JsonRead.Str(m["text"]) == "Bash: git status");
        var row = (JsonObject)HostedSessions.Totals(sid)!.Models["gpt-5.2"]!;
        Assert.Equal((1000L, 200L, 300L), (JsonRead.Int(row["input"]), JsonRead.Int(row["cache_read"]), JsonRead.Int(row["output"])));
    }

    [Theory]
    [InlineData("opus")]
    [InlineData("sonnet[1m]")]
    [InlineData("claude-opus-5-5")]
    public void A_model_of_claude_code_left_in_the_row_is_not_passed_to_codex(string model)
    {
        var (sid, _) = _codex.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go", Model = model });

        Assert.False(Thread(_codex.Turns[^1]).ContainsKey("model"));
        Assert.Null(Launch(_codex.Turns[^1])["model"]);
        Assert.Null(HostedSessions.Read(sid!)!["model"]);
    }

    [Fact]
    public void The_hooks_are_a_json_table_with_the_aiflow_commands_quoted_for_a_shell()
    {
        var hooks = CodexCli.Hooks(["C:/Program Files/aiflow.exe"]);

        Assert.Equal(["PreToolUse", "PostToolUse", "UserPromptSubmit", "Stop"], hooks.Select(kv => kv.Key));
        Assert.Equal("Bash|shell|apply_patch|Edit|Write", JsonRead.AsString(hooks["PreToolUse"]![0]!["matcher"]));
        var inbox = (JsonObject)hooks["PostToolUse"]![0]!;
        Assert.False(inbox.ContainsKey("matcher"));
        Assert.Equal(("command", "\"C:/Program Files/aiflow.exe\" hook inbox --cli codex"),
            (JsonRead.AsString(inbox["hooks"]![0]!["type"]), JsonRead.AsString(inbox["hooks"]![0]!["command"])));
        Assert.Equal("search-guard", JsonRead.Str(hooks["PostToolUse"]![1]!["hooks"]![0]!["command"]).Split(' ')[^3]);
        Assert.Equal("\"C:/Program Files/aiflow.exe\" hook inbox --cli codex", JsonRead.AsString(hooks["Stop"]![0]!["hooks"]![0]!["command"]));
    }

    [Fact]
    public void The_review_launch_is_read_only_with_no_approvals_in_a_thread_that_is_not_kept()
    {
        var launch = CodexCli.ReviewLaunch(["node", "/npm/codex.js"], "gpt-5.5", "xhigh", "/work/repo");

        Assert.Equal(("codex", "/work/repo", "gpt-5.5"), (JsonRead.AsString(launch["harness"]), JsonRead.AsString(launch["cwd"]), JsonRead.AsString(launch["model"])));
        Assert.Equal(["node", "/npm/codex.js", "app-server"], ((JsonArray)launch["serve_argv"]!).Select(a => JsonRead.Str(a)));
        var thread = (JsonObject)launch["codex"]!["thread"]!;
        Assert.Equal(("read-only", "never", true, "gpt-5.5"),
            (JsonRead.AsString(thread["sandbox"]), JsonRead.AsString(thread["approvalPolicy"]), JsonRead.Truthy(thread["ephemeral"]), JsonRead.AsString(thread["model"])));
        Assert.Equal("xhigh", JsonRead.AsString(launch["codex"]!["turn"]!["effort"]));

        var plain = CodexCli.ReviewLaunch(["codex"], string.Empty, "max", "/work/repo");
        Assert.False(((JsonObject)plain["codex"]!["thread"]!).ContainsKey("model"));
        Assert.Empty((JsonObject)plain["codex"]!["turn"]!); // max is not a level of codex
    }
}
