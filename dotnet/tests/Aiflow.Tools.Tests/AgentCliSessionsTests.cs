using System.Text.Json.Nodes;
using Aiflow.Core.CliTools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Tools.Tests;

/// <summary>The sessions of Qwen Code and Antigravity CLI in a fake holder.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class AgentCliSessionsTests : IDisposable
{
    private readonly TempEnv _env = new();
    private readonly string _root;

    public AgentCliSessionsTests()
    {
        _root = Path.Combine(_env.Dir, "repo");
        Directory.CreateDirectory(_root);
    }

    public void Dispose() => _env.Dispose();

    private static List<string> Argv(JsonObject turn) => [.. ((JsonArray)turn["argv"]!).Select(a => Py.Str(a))];

    private static string After(List<string> argv, string flag) => argv[argv.IndexOf(flag) + 1];

    private static List<string> AllAfter(List<string> argv, string flag) =>
        [.. argv.Select((a, i) => (a, i)).Where(x => x.i > 0 && argv[x.i - 1] == flag).Select(x => x.a)];

    [Fact]
    public void A_qwen_session_runs_over_acp_with_the_session_settings_and_the_next_message_opens_it_again()
    {
        var qwen = new FakeAgentCli(CliCatalog.Qwen, _root);
        var shared = Path.Combine(_env.Dir, "shared");
        var (sid, output) = qwen.Cli.Launch(new LaunchSpec
        {
            Agent = "aiflow:worker",
            Name = "worker: a",
            Prompt = "do it",
            Model = "qwen3-coder-plus",
            Mode = "acceptEdits",
            Dirs = [shared],
        });

        Assert.Equal(string.Empty, output);
        Assert.StartsWith("qwen-", sid);
        var first = Assert.Single(qwen.Turns);
        var launch = (JsonObject)first["launch"]!;
        Assert.Equal(("acp", "qwen", _root),
            (Py.AsString(launch["harness"]), Py.AsString(launch["dialect"]), Py.AsString(launch["cwd"])));
        var argv = Serve(first);
        Assert.Equal(["/fake/bin/qwen", "--acp", "--approval-mode", "auto-edit"], argv[..4]);
        Assert.Equal("qwen3-coder-plus", After(argv, "-m"));
        Assert.Equal("do it", Py.AsString(first["prompt"])); // the rules are QWEN.md, not words before the message
        Assert.Null(launch["preface"]);
        var folders = After(argv, "--include-directories").Split(',');
        Assert.Equal([HostedSessions.JobDir(sid!), shared], folders);

        // the settings and the rules are files of the session, named by the environment
        var settingsPath = Py.Str(launch["env"]![QwenCli.SettingsVariable]);
        Assert.Equal(Path.Combine(HostedSessions.JobDir(sid!), "settings.json"), settingsPath);
        Assert.Equal(sid, Py.Str(launch["env"]!["AIFLOW_SESSION"]));
        var settings = (JsonObject)PyJson.Read(settingsPath)!;
        Assert.True((bool)settings["context"]!["loadFromIncludeDirectories"]!);
        Assert.False((bool)settings["security"]!["folderTrust"]!["enabled"]!);
        Assert.Equal("aiflow", Py.Str(settings["mcpServers"]!["aiflow"]!["command"]));
        var pre = Assert.Single(settings["hooks"]!["PreToolUse"]!.AsArray())!;
        Assert.Equal(QwenCli.GuardedTools, Py.Str(pre["matcher"]));
        Assert.Equal("aiflow hook search-guard --cli qwen", Py.Str(pre["hooks"]![0]!["command"]));
        Assert.Contains(settings["hooks"]!["Stop"]!.AsArray(), g => Py.Str(g!["hooks"]![0]!["command"]).EndsWith("hook inbox --cli qwen", StringComparison.Ordinal));
        var rules = File.ReadAllText(Path.Combine(HostedSessions.JobDir(sid!), "QWEN.md"));
        Assert.Contains("Qwen Code", rules);
        Assert.Contains("run_shell_command", rules);

        var record = HostedSessions.Read(sid!)!;
        Assert.Equal((HostedSessions.Idle, $"ses_{sid}"), (Py.AsString(record["status"]), Py.AsString(record["thread_id"])));
        Assert.Equal("done", HostedSessions.LastWords(sid!));

        qwen.Cli.Resume(sid!, "next", new LaunchSpec());
        Assert.Equal(2, qwen.Turns.Count);
        Assert.Equal("next", Py.AsString(qwen.Turns[^1]["prompt"]));
        Assert.Equal($"ses_{sid}", Py.AsString(HostedSessions.Read(sid!)!["thread_id"]));

        // no TUI: the console of the session is its event log; a message waits for the end of the turn
        Assert.Null(qwen.Cli.Interactive(sid!));
        Assert.False(((HolderCli)qwen.Cli).SteersMidTurn);
    }

    [Theory]
    [InlineData("bypassPermissions", "yolo")]
    [InlineData("acceptEdits", "auto-edit")]
    [InlineData("default", "default")]
    [InlineData("plan", "plan")]
    public void The_mode_of_the_session_is_the_approval_mode_of_qwen(string mode, string approval)
    {
        var qwen = new FakeAgentCli(CliCatalog.Qwen, _root);
        qwen.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go", Mode = mode });

        Assert.Equal(approval, After(Serve(qwen.Turns[^1]), "--approval-mode"));
    }

    [Fact]
    public void The_qwen_reviewer_only_reads_and_gets_no_aiflow_hooks_or_server()
    {
        var qwen = new FakeAgentCli(CliCatalog.Qwen, _root);
        var own = Path.Combine(_env.Dir, "own-settings.json");
        PyJson.Write(own, new JsonObject { ["model"] = new JsonObject { ["name"] = "mine" } });
        var sid = HostedSessions.NewSid(CliCatalog.Qwen);

        var launch = ((HolderCli)qwen.Cli).ReviewerLaunch(new ReviewerSpec(sid, "reviewer", "RULES", ["/design"], "qwen3", string.Empty,
            new Dictionary<string, string> { ["GH_TOKEN"] = "t" }, _root,
            new Dictionary<string, string> { [QwenCli.SettingsVariable] = own }))!;

        var argv = ((JsonArray)launch["serve_argv"]!).Select(a => Py.Str(a)).ToList();
        Assert.Equal(["/fake/bin/qwen", "--acp", "--approval-mode", "plan", "-m", "qwen3"], argv[..6]);
        var job = HostedSessions.JobDir(sid);
        Assert.Equal([job, "/design"], After(argv, "--include-directories").Split(','));
        Assert.Equal("t", Py.AsString(launch["env"]!["GH_TOKEN"]));
        Assert.Equal("RULES", File.ReadAllText(Path.Combine(job, "QWEN.md")));
        var settings = (JsonObject)PyJson.Read(Py.Str(launch["env"]![QwenCli.SettingsVariable]))!;
        Assert.Equal("mine", Py.Str(settings["model"]!["name"])); // the user's own settings stay
        Assert.DoesNotContain("aiflow", PyJson.Line(settings));
    }

    [Fact]
    public void The_qwen_settings_keep_the_system_hooks_and_servers()
    {
        var cli = new QwenCli(_root, new HostedSeams());
        var system = new JsonObject
        {
            ["hooks"] = new JsonObject { ["PreToolUse"] = new JsonArray(new JsonObject { ["matcher"] = "mine" }) },
            ["mcpServers"] = new JsonObject { ["other"] = new JsonObject { ["command"] = "x" } },
            ["model"] = new JsonObject { ["name"] = "qwen3" },
        };

        var settings = cli.Settings(system, ["C:/Program Files/aiflow.exe"]);

        Assert.Equal(["mine", QwenCli.GuardedTools], settings["hooks"]!["PreToolUse"]!.AsArray().Select(g => Py.Str(g!["matcher"])));
        Assert.Equal(["other", "aiflow"], ((JsonObject)settings["mcpServers"]!).Select(p => p.Key));
        Assert.Equal("qwen3", Py.Str(settings["model"]!["name"]));
        Assert.Contains("\"C:/Program Files/aiflow.exe\" hook prompt --cli qwen",
            settings["hooks"]!["UserPromptSubmit"]!.AsArray().Select(g => Py.Str(g!["hooks"]![0]!["command"])));
        Assert.Single(system["hooks"]!["PreToolUse"]!.AsArray()); // the input is not changed
    }

    [Fact]
    public void A_failed_qwen_turn_keeps_the_error()
    {
        var qwen = new FakeAgentCli(CliCatalog.Qwen, _root) { FailTurn = true };
        var (sid, _) = qwen.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });

        var record = HostedSessions.Read(sid!)!;
        Assert.Equal((HostedSessions.Failed, "model refused"), (Py.AsString(record["status"]), Py.AsString(record["error"])));
        Assert.Equal("blocked", Py.AsString(qwen.Cli.Sessions()[sid!]["state"]));
    }

    private static List<string> Serve(JsonObject turn) => [.. ((JsonArray)turn["launch"]!["serve_argv"]!).Select(a => Py.Str(a))];

    [Fact]
    public void An_antigravity_session_runs_in_a_holder_with_the_rules_in_its_first_message_and_resumes_the_conversation()
    {
        var agy = new FakeAgentCli(CliCatalog.Antigravity, _root);
        var shared = Path.Combine(_env.Dir, "shared");
        var (sid, output) = agy.Cli.Launch(new LaunchSpec
        {
            Agent = "aiflow:worker",
            Name = "worker: a",
            Prompt = "do it",
            Model = "gemini-3-pro",
            Effort = "xhigh",
            Dirs = [shared],
        });

        Assert.Equal(string.Empty, output);
        Assert.StartsWith("antigravity-", sid);
        var first = Assert.Single(agy.Turns);
        Assert.Equal((FakeAgentCli.HolderExe, sid), (Argv(first)[0], Argv(first)[^1]));
        var launch = (JsonObject)first["launch"]!;
        Assert.Equal((AntigravityCli.Harness, 30L), (Py.AsString(launch["harness"]), Py.Int(launch["idle_minutes"])));
        var argv = Serve(first);
        Assert.Equal(["/fake/bin/agy", "--input-format", "stream-json", "--output-format", "stream-json"], argv[..5]);
        Assert.DoesNotContain("-p", argv);
        Assert.DoesNotContain("--conversation", argv); // the holder adds it for a known thread
        Assert.Equal(("gemini-3-pro", "xhigh"), (After(argv, "--model"), After(argv, "--effort")));
        Assert.Contains("--dangerously-skip-permissions", argv);
        Assert.Equal([HostedSessions.JobDir(sid!), shared], AllAfter(argv, "--add-dir"));
        var settings = (JsonObject)PyJson.Read(After(argv, "--settings"))!;
        Assert.Equal([_root], settings["trustedWorkspaces"]!.AsArray().Select(p => Py.Str(p)));
        Assert.Equal(sid, Py.Str(launch["env"]!["AIFLOW_SESSION"]));

        // the rules open the first message of the conversation
        var prompt = Py.Str(first["prompt"]);
        Assert.StartsWith("<aiflow-instructions>", prompt);
        Assert.Contains("Antigravity CLI", prompt);
        Assert.EndsWith("</aiflow-instructions>\n\ndo it", prompt);

        var record = HostedSessions.Read(sid!)!;
        Assert.Equal((HostedSessions.Idle, $"ses_{sid}"), (Py.AsString(record["status"]), Py.AsString(record["thread_id"])));
        Assert.Equal((HolderCli.Runner, HolderEvents.Format), (Py.AsString(record["runner"]), Py.AsString(record["format"])));
        Assert.Equal("done", HostedSessions.LastWords(sid!));

        // the holder closed: the next message starts a new one on the same thread, without the rules again
        agy.Cli.Resume(sid!, "next", new LaunchSpec { Effort = "minimal" });
        Assert.Equal(2, agy.Turns.Count);
        Assert.Equal("next", Py.AsString(agy.Turns[^1]["prompt"]));
        Assert.DoesNotContain("--effort", Serve(agy.Turns[^1])); // not a level of Antigravity
        Assert.Equal($"ses_{sid}", Py.AsString(HostedSessions.Read(sid!)!["thread_id"]));

        // no TUI: the console of the session is its event log
        Assert.Null(agy.Cli.Interactive(sid!));
        Assert.False(((HolderCli)agy.Cli).SteersMidTurn);
    }

    [Fact]
    public void A_message_from_the_panel_to_a_new_antigravity_session_also_opens_with_the_rules()
    {
        var agy = new FakeAgentCli(CliCatalog.Antigravity, _root) { RunTurns = false };
        var (sid, _) = agy.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });
        Assert.StartsWith("<aiflow-instructions>", Py.Str(agy.Turns[^1]["prompt"]));

        // the holder ended before the agent named its conversation: the next holder starts a new one with the rules
        agy.Live.Clear();
        HostedSessions.Update(sid!, r => r["holder"] = null);
        Assert.Equal((sid, string.Empty), ((HolderCli)agy.Cli).Send(sid!, "from the panel", "panel"));
        var prompt = Py.Str(agy.Turns[^1]["prompt"]);
        Assert.StartsWith("<aiflow-instructions>", prompt);
        Assert.EndsWith("from the panel", prompt);
        Assert.Equal("panel", Py.AsString(HostedSessions.Read(sid!)!["pending_source"]));
    }

    [Fact]
    public void The_plan_mode_runs_as_the_plan_mode_of_antigravity()
    {
        var agy = new FakeAgentCli(CliCatalog.Antigravity, _root);
        agy.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go", Mode = "plan" });

        var argv = Serve(agy.Turns[^1]);
        Assert.Equal("plan", After(argv, "--mode"));
        Assert.DoesNotContain("--dangerously-skip-permissions", argv);
    }

    [Theory]
    [InlineData("agy 1.1.0", "too old")]
    [InlineData("agy version unknown", "could not tell the version")]
    public void An_antigravity_older_than_the_minimum_is_a_launch_error(string version, string error)
    {
        var agy = new FakeAgentCli(CliCatalog.Antigravity, _root) { AgyVersion = version };

        var (sid, output) = agy.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });

        Assert.Null(sid);
        Assert.Contains(error, output);
        Assert.Empty(agy.Turns);
    }

    [Fact]
    public void An_antigravity_without_stream_json_input_is_a_launch_error()
    {
        var agy = new FakeAgentCli(CliCatalog.Antigravity, _root) { AgyVersion = "1.1.1", AgyHelp = "  -p, --prompt string" };

        var (sid, output) = agy.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });

        Assert.Null(sid);
        Assert.Contains("no --input-format stream-json", output);
        Assert.Empty(agy.Turns);
    }

    [Fact]
    public void Long_rules_are_read_from_their_file()
    {
        var agy = new FakeAgentCli(CliCatalog.Antigravity, _root);
        var (sid, _) = agy.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go", System = new string('r', AntigravityCli.InlineRules) });

        var prompt = Py.Str(agy.Turns[^1]["prompt"]);
        var file = ((AntigravityCli)agy.Cli).RulesPath(sid!);
        Assert.DoesNotContain("<aiflow-instructions>", prompt);
        Assert.Contains(file, prompt);
        Assert.EndsWith("go", prompt);
        Assert.Contains(new string('r', AntigravityCli.InlineRules), File.ReadAllText(file));
    }

    [Fact]
    public void The_aiflow_group_is_merged_into_the_project_files_and_kept_out_of_the_commits()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, ".agents")).FullName;
        PyJson.Write(Path.Combine(folder, "hooks.json"), new JsonObject { ["mine"] = new JsonObject { ["Stop"] = new JsonArray() } });
        PyJson.Write(Path.Combine(folder, "mcp_config.json"),
            new JsonObject { ["mcpServers"] = new JsonObject { ["db"] = new JsonObject { ["command"] = "db-mcp" } } });
        Directory.CreateDirectory(Path.Combine(_root, ".git"));
        var agy = new FakeAgentCli(CliCatalog.Antigravity, _root) { Tracked = false, GitDir = ".git" };

        var (sid, _) = agy.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });
        agy.Cli.Resume(sid!, "again", new LaunchSpec());

        var hooks = (JsonObject)PyJson.Read(Path.Combine(folder, "hooks.json"))!;
        Assert.Equal(["mine", AntigravityCli.Group], hooks.Select(p => p.Key));
        var group = (JsonObject)hooks[AntigravityCli.Group]!;
        Assert.Equal(["PreToolUse", "PostToolUse", "PreInvocation", "Stop"], group.Select(p => p.Key));
        Assert.Equal(AntigravityCli.GuardedTools, Py.Str(group["PreToolUse"]![0]!["matcher"]));
        Assert.Equal("aiflow hook prompt --cli antigravity", Py.Str(group["PreInvocation"]![0]!["hooks"]![0]!["command"]));
        var servers = (JsonObject)PyJson.Read(Path.Combine(folder, "mcp_config.json"))!["mcpServers"]!;
        Assert.Equal(["db", AntigravityCli.Group], servers.Select(p => p.Key));
        Assert.Equal(["mcp"], servers[AntigravityCli.Group]!["args"]!.AsArray().Select(a => Py.Str(a)));

        var exclude = File.ReadAllLines(Path.Combine(_root, ".git", "info", "exclude"));
        Assert.Equal(["/.agents/hooks.json", "/.agents/mcp_config.json"], exclude); // once, after two turns
    }

    [Fact]
    public void A_tracked_hooks_file_is_not_excluded()
    {
        Directory.CreateDirectory(Path.Combine(_root, ".git"));
        var agy = new FakeAgentCli(CliCatalog.Antigravity, _root) { Tracked = true, GitDir = ".git" };

        agy.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });

        Assert.True(File.Exists(Path.Combine(_root, ".agents", "hooks.json")));
        Assert.False(File.Exists(Path.Combine(_root, ".git", "info", "exclude")));
    }

    [Fact]
    public void The_log_of_an_older_antigravity_session_joins_the_chunks_and_counts_the_thinking_as_output()
    {
        var sid = OlderAgySession();

        Assert.Equal("готово, всё сделано", HostedSessions.LastWords(sid));
        var (messages, _) = Transcripts.Messages(sid);

        Assert.Equal([("user", "do it"), ("tool", "Bash: git status"), ("assistant", "готово, всё сделано")],
            messages.Select(m => (Py.Str(m["who"]), Py.Str(m["text"]))));
        var row = (JsonObject)HostedSessions.Totals(sid)!.Models["gemini-3-pro"]!;
        Assert.Equal((1000L, 200L, 300L), (Py.Int(row["input"]), Py.Int(row["cache_read"]), Py.Int(row["output"])));
    }

    [Fact]
    public void An_older_antigravity_session_goes_on_in_the_holder_and_keeps_its_old_turns()
    {
        var sid = OlderAgySession();
        var agy = new FakeAgentCli(CliCatalog.Antigravity, _root) { Reply = "и это готово" };

        Assert.Equal((sid, string.Empty), agy.Cli.Resume(sid, "next", new LaunchSpec()));

        var record = HostedSessions.Read(sid)!;
        Assert.True(HolderEvents.IsFormat(record));
        Assert.Equal("next", Py.Str(agy.Turns[^1]["prompt"])); // the thread is known: no rules before the message
        Assert.Equal("и это готово", HostedSessions.LastWords(sid));
        var (messages, _) = Transcripts.Messages(sid);
        Assert.Equal(
            [("user", "do it"), ("tool", "Bash: git status"), ("assistant", "готово, всё сделано"),
                ("user", "next"), ("tool", "Bash: git status"), ("assistant", "и это готово")],
            messages.Select(m => (Py.Str(m["who"]), Py.Str(m["text"]))));

        // the old turn and the new one are both counted, each once
        var seen = new HashSet<string>();
        var usage = HostedSessions.TurnUsage(sid, seen)!;
        Assert.Equal(2L, Py.Int(usage["cycles"]));
        Assert.Equal([$"{sid}:turn1", $"{sid}:turn2"], seen.Order());
        var row = (JsonObject)HostedSessions.Totals(sid)!.Models["gemini-3-pro"]!;
        Assert.True(Py.Int(row["input"]) > 1000L);
    }

    [Fact]
    public void A_holder_opened_without_a_message_gives_the_rules_with_the_first_message_of_the_thread()
    {
        var agy = new FakeAgentCli(CliCatalog.Antigravity, _root) { RunTurns = false, KeepHolder = true };
        var (sid, _) = agy.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });
        agy.Live.Clear();
        HostedSessions.Update(sid!, r => r["holder"] = null);
        var cli = (HolderCli)agy.Cli;

        Assert.Equal((sid, string.Empty), cli.Continue(sid!));
        HostedSessions.Update(sid!, r => r["thread_id"] = "conv-new"); // agy names its conversation in init, before a message
        Assert.Equal((sid, string.Empty), cli.Send(sid!, "from the panel", "panel"));
        var first = Py.Str(agy.Channel[^1]["text"]);
        Assert.StartsWith("<aiflow-instructions>", first);
        Assert.EndsWith("from the panel", first);

        Assert.Equal((sid, string.Empty), cli.Send(sid!, "and more", "panel"));
        Assert.Equal("and more", Py.Str(agy.Channel[^1]["text"]));
    }

    [Fact]
    public void A_holder_that_closed_before_its_first_message_leaves_the_rules_to_the_next_holder()
    {
        var agy = new FakeAgentCli(CliCatalog.Antigravity, _root) { RunTurns = false, KeepHolder = true };
        var (sid, _) = agy.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });
        var cli = (HolderCli)agy.Cli;
        void Close()
        {
            agy.Live.Clear();
            HostedSessions.Update(sid!, r => r["holder"] = null);
        }

        Close();
        cli.Continue(sid!);
        HostedSessions.Update(sid!, r => r["thread_id"] = "conv-new"); // from init, before any message
        Close();
        cli.Continue(sid!); // opened and closed again without a message
        Close();

        Assert.Equal((sid, string.Empty), cli.Send(sid!, "from the panel", "panel"));
        var first = Py.Str(agy.Turns[^1]["prompt"]);
        Assert.StartsWith("<aiflow-instructions>", first);
        Assert.EndsWith("from the panel", first);

        Close();
        Assert.Equal((sid, string.Empty), cli.Send(sid!, "and more", "panel"));
        Assert.Equal("and more", Py.Str(agy.Turns[^1]["prompt"]));
    }

    // a session of agent-host: no format in the record, the log has the lines of agy -p
    private string OlderAgySession()
    {
        const string sid = "antigravity-0badc0de";
        HostedSessions.Write(new JsonObject
        {
            ["sid"] = sid,
            ["tool"] = CliCatalog.Antigravity,
            ["cwd"] = _root,
            ["model"] = "gemini-3-pro",
            ["status"] = HostedSessions.Idle,
            ["thread_id"] = "conv-1",
        });
        JsonObject Step(int step, JsonObject extra)
        {
            extra["conversation_id"] = "conv-1";
            extra["step_index"] = step;
            return new JsonObject { ["event"] = "step_update", ["step_update"] = extra };
        }

        File.WriteAllLines(HostedSessions.EventLog(sid), new[]
        {
            new JsonObject { ["aiflow"] = "turn", ["model"] = "gemini-3-pro", ["prompt_at"] = "2026-01-01T00:00:00Z", ["prompt"] = "do it" },
            new JsonObject { ["event"] = "init", ["conversation_id"] = "conv-1", ["init"] = new JsonObject { ["cwd"] = _root } },
            Step(0, new JsonObject
            {
                ["tool_info"] = new JsonObject { ["name"] = "run_command", ["parameters"] = new JsonObject { ["CommandLine"] = "git status" } },
                ["state"] = "DONE",
            }),
            Step(1, new JsonObject { ["text_delta"] = "готово, " }),
            Step(1, new JsonObject { ["text_delta"] = "всё сделано" }),
            new JsonObject
            {
                ["event"] = "result",
                ["result"] = new JsonObject
                {
                    ["conversation_id"] = "conv-1",
                    ["status"] = "SUCCESS",
                    ["usage"] = new JsonObject
                    {
                        ["input_tokens"] = 1200,
                        ["cache_read_tokens"] = 200,
                        ["output_tokens"] = 250,
                        ["thinking_tokens"] = 50,
                    },
                },
            },
        }.Select(PyJson.Line));
        return sid;
    }

    [Fact]
    public void An_older_qwen_session_goes_on_in_the_holder_and_keeps_its_old_turns()
    {
        const string sid = "qwen-0badc0de";
        HostedSessions.Write(new JsonObject
        {
            ["sid"] = sid,
            ["tool"] = CliCatalog.Qwen,
            ["cwd"] = _root,
            ["model"] = "qwen3-coder-plus",
            ["status"] = HostedSessions.Idle,
            ["thread_id"] = "chat-1",
        });
        File.WriteAllLines(HostedSessions.EventLog(sid), new[]
        {
            new JsonObject { ["aiflow"] = "turn", ["model"] = "qwen3-coder-plus", ["prompt_at"] = "2026-01-01T00:00:00Z", ["prompt"] = "do it" },
            new JsonObject { ["type"] = "system", ["subtype"] = "init", ["session_id"] = "chat-1" },
            new JsonObject
            {
                ["type"] = "assistant",
                ["session_id"] = "chat-1",
                ["message"] = new JsonObject
                {
                    ["content"] = new JsonArray(
                        new JsonObject
                        {
                            ["type"] = "tool_use",
                            ["name"] = "run_shell_command",
                            ["input"] = new JsonObject { ["command"] = "git status" },
                        },
                        new JsonObject { ["type"] = "text", ["text"] = "old answer" }),
                },
            },
            new JsonObject
            {
                ["type"] = "result",
                ["subtype"] = "success",
                ["is_error"] = false,
                ["session_id"] = "chat-1",
                ["usage"] = new JsonObject { ["input_tokens"] = 1200, ["cache_read_input_tokens"] = 200, ["output_tokens"] = 300 },
            },
        }.Select(PyJson.Line));
        var row = (JsonObject)HostedSessions.Totals(sid)!.Models["qwen3-coder-plus"]!;
        Assert.Equal((1000L, 200L, 300L), (Py.Int(row["input"]), Py.Int(row["cache_read"]), Py.Int(row["output"])));

        var qwen = new FakeAgentCli(CliCatalog.Qwen, _root);
        Assert.Equal((sid, string.Empty), qwen.Cli.Resume(sid, "next", new LaunchSpec()));

        Assert.True(HolderEvents.IsFormat(HostedSessions.Read(sid)));
        var (messages, _) = Transcripts.Messages(sid);
        Assert.Equal(
            [("user", "do it"), ("tool", "Bash: git status"), ("assistant", "old answer"),
                ("user", "next"), ("tool", "Bash: git status"), ("assistant", "done")],
            messages.Select(m => (Py.Str(m["who"]), Py.Str(m["text"]))));
    }

    [Fact]
    public void The_tools_of_an_acp_agent_show_as_commands_and_changed_files()
    {
        JsonObject Tool(string name, JsonObject input) => new()
        {
            ["v"] = 1,
            ["kind"] = "tool",
            ["id"] = name,
            ["name"] = name,
            ["title"] = "the title",
            ["status"] = "done",
            ["input"] = input,
        };

        var lines = new HolderEvents().Lines(
        [
            Tool("execute", new JsonObject { ["command"] = "git status" }),
            Tool("execute", []),
            Tool("edit", new JsonObject { ["path"] = "src/A.cs" }),
            new JsonObject { ["v"] = 1, ["kind"] = "plan", ["id"] = "plan", ["entries"] = new JsonArray() },
        ]).Select(l => l.Show).ToList();

        Assert.Equal(["$ git status", "$ the title", "✎ src/A.cs"], lines);
    }

    [Fact]
    public void The_readers_handle_a_message_split_around_a_tool_call_and_a_failed_result()
    {
        var reader = HostedEvents.For(CliCatalog.Antigravity);
        JsonObject Step(int step, JsonObject extra)
        {
            extra["step_index"] = step;
            return new JsonObject { ["event"] = "step_update", ["step_update"] = extra };
        }

        JsonObject Canceled() => new()
        {
            ["event"] = "result",
            ["result"] = new JsonObject { ["conversation_id"] = "conv-1", ["status"] = "CANCELED" },
        };

        var lines = reader.Lines(
        [
            Step(0, new JsonObject { ["text_delta"] = "смотрю " }),
            Step(0, new JsonObject { ["text_delta"] = "файлы" }),
            Step(1, new JsonObject
            {
                ["tool_info"] = new JsonObject { ["name"] = "edit_file", ["parameters"] = new JsonObject { ["Path"] = "src/A.cs" } },
                ["state"] = "DONE",
            }),
            Step(1, new JsonObject { ["tool_info"] = new JsonObject { ["name"] = "run_command" }, ["state"] = "ACTIVE" }),
            Step(2, new JsonObject { ["text_delta"] = "правлю" }),
            Canceled(),
        ]).ToList();

        Assert.Equal([("assistant", "смотрю файлы"), ("tool", "✎ src/A.cs"), ("assistant", "правлю"), ("error", "! turn canceled")],
            lines.Select(l => (l.Who, l.Show)));
        var end = reader.Signal(Canceled());
        Assert.Equal(("conv-1", "turn canceled"), (end.Thread, end.Failure));
        var init = new JsonObject { ["event"] = "init", ["conversation_id"] = "conv-2", ["init"] = new JsonObject() };
        Assert.Equal(new TurnSignal("conv-2"), reader.Signal(init));

        var qwen = HostedEvents.For(CliCatalog.Qwen);
        var signal = qwen.Signal(new JsonObject { ["type"] = "result", ["is_error"] = true, ["session_id"] = "s", ["result"] = "quota" });
        Assert.Equal(("s", false, "quota"), (signal.Thread, signal.Completed, signal.Failure));
        Assert.True(qwen.Signal(new JsonObject { ["type"] = "result", ["is_error"] = false }).Completed);
    }

    [Fact]
    public void Without_the_cli_the_launch_fails_with_a_message()
    {
        foreach (var tool in new[] { CliCatalog.Qwen, CliCatalog.Antigravity })
        {
            var fake = new FakeAgentCli(tool, _root) { Installed = false };
            var (sid, output) = fake.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });
            Assert.Null(sid);
            Assert.NotEmpty(output);
            Assert.Empty(fake.Turns);
        }
    }
}
