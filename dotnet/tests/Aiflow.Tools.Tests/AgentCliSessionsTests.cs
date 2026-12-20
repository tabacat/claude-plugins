using System.Text.Json.Nodes;
using Aiflow.Core.CliTools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Tools.Tests;

/// <summary>The sessions aiflow hosts for Qwen Code and Antigravity CLI, with fake programs.</summary>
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
    public void A_qwen_turn_runs_headless_with_the_session_settings_and_the_next_one_resumes()
    {
        var qwen = new FakeAgentCli(CliCatalog.Qwen, _root);
        var shared = Path.Combine(_env.Dir, "shared");
        var (sid, output) = qwen.Cli.Launch(new LaunchSpec
        {
            Agent = "aiflow:worker",
            Name = "worker: a",
            Prompt = "do it",
            Model = "qwen3-coder-plus",
            Dirs = [shared],
        });

        Assert.Equal(string.Empty, output);
        Assert.StartsWith("qwen-", sid);
        var first = Assert.Single(qwen.Turns);
        var argv = Argv(first);
        Assert.Equal(["/fake/bin/qwen", "-p", "do it", "--output-format", "stream-json", "--approval-mode", "yolo"], argv[..7]);
        Assert.Equal("qwen3-coder-plus", After(argv, "-m"));
        Assert.DoesNotContain("--resume", argv);
        var folders = After(argv, "--include-directories").Split(',');
        Assert.Equal([HostedSessions.JobDir(sid!), shared], folders);

        // the settings and the rules are files of the session, named by the environment
        var settingsPath = Py.Str(first["env"]![QwenCli.SettingsVariable]);
        Assert.Equal(Path.Combine(HostedSessions.JobDir(sid!), "settings.json"), settingsPath);
        Assert.Equal(sid, Py.Str(first["env"]!["AIFLOW_SESSION"]));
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
        Assert.Equal((HostedSessions.Idle, $"thread-{sid}"), (Py.AsString(record["status"]), Py.AsString(record["thread_id"])));
        Assert.Equal("done", HostedSessions.LastWords(sid!));

        qwen.Cli.Resume(sid!, "next", new LaunchSpec());
        var second = Argv(qwen.Turns[^1]);
        Assert.Equal("next", After(second, "-p"));
        Assert.Equal($"thread-{sid}", After(second, "--resume"));

        var command = qwen.Cli.Interactive(sid!)!;
        Assert.Equal(["/fake/bin/qwen", "--approval-mode", "yolo", "--resume", $"thread-{sid}"], command.Take(5));
        Assert.DoesNotContain("-p", command);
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

    [Fact]
    public void An_antigravity_turn_opens_with_the_rules_and_the_next_one_continues_the_conversation()
    {
        var agy = new FakeAgentCli(CliCatalog.Antigravity, _root);
        var shared = Path.Combine(_env.Dir, "shared");
        var (sid, _) = agy.Cli.Launch(new LaunchSpec
        {
            Agent = "aiflow:worker",
            Name = "worker: a",
            Prompt = "do it",
            Model = "gemini-3-pro",
            Effort = "xhigh",
            Dirs = [shared],
        });

        Assert.StartsWith("antigravity-", sid);
        var argv = Argv(Assert.Single(agy.Turns));
        Assert.Equal("/fake/bin/agy", argv[0]);
        var prompt = After(argv, "-p");
        Assert.StartsWith("<aiflow-instructions>", prompt);
        Assert.Contains("Antigravity CLI", prompt);
        Assert.EndsWith("</aiflow-instructions>\n\ndo it", prompt);
        Assert.Equal("stream-json", After(argv, "--output-format"));
        Assert.Equal(("gemini-3-pro", "xhigh"), (After(argv, "--model"), After(argv, "--effort")));
        Assert.Contains("--dangerously-skip-permissions", argv);
        Assert.Equal([HostedSessions.JobDir(sid!), shared], AllAfter(argv, "--add-dir"));
        var settings = (JsonObject)PyJson.Read(After(argv, "--settings"))!;
        Assert.Equal([_root], settings["trustedWorkspaces"]!.AsArray().Select(p => Py.Str(p)));
        Assert.Equal("do it", Py.Str(agy.Turns[0]["prompt"]));

        Assert.Equal($"thread-{sid}", Py.AsString(HostedSessions.Read(sid!)!["thread_id"]));
        Assert.Equal("done", HostedSessions.LastWords(sid!));

        agy.Cli.Resume(sid!, "next", new LaunchSpec { Effort = "minimal" });
        var second = Argv(agy.Turns[^1]);
        Assert.Equal("next", After(second, "-p")); // the conversation keeps the rules
        Assert.Equal($"thread-{sid}", After(second, "--conversation"));
        Assert.DoesNotContain("--effort", second); // not a level of Antigravity

        var command = agy.Cli.Interactive(sid!)!;
        Assert.Equal(["/fake/bin/agy", "--conversation", $"thread-{sid}"], command.Take(3));
        Assert.DoesNotContain("-p", command);
    }

    [Fact]
    public void The_plan_mode_runs_as_the_plan_mode_of_antigravity()
    {
        var agy = new FakeAgentCli(CliCatalog.Antigravity, _root);
        agy.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go", Mode = "plan" });

        var argv = Argv(agy.Turns[^1]);
        Assert.Equal("plan", After(argv, "--mode"));
        Assert.DoesNotContain("--dangerously-skip-permissions", argv);
    }

    [Fact]
    public void Long_rules_are_read_from_their_file()
    {
        var agy = new FakeAgentCli(CliCatalog.Antigravity, _root);
        var (sid, _) = agy.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go", System = new string('r', AntigravityCli.InlineRules) });

        var prompt = After(Argv(agy.Turns[^1]), "-p");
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
    public void The_antigravity_conversation_joins_the_chunks_and_counts_the_thinking_as_output()
    {
        var agy = new FakeAgentCli(CliCatalog.Antigravity, _root) { Reply = "готово, всё сделано" };
        var (sid, _) = agy.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "do it", Model = "gemini-3-pro" });

        var (messages, _) = Transcripts.Messages(sid!);

        Assert.Equal([("user", "do it"), ("tool", "Bash: git status"), ("assistant", "готово, всё сделано")],
            messages.Select(m => (Py.Str(m["who"]), Py.Str(m["text"]))));
        var row = (JsonObject)HostedSessions.Totals(sid!)!.Models["gemini-3-pro"]!;
        Assert.Equal((1000L, 200L, 300L), (Py.Int(row["input"]), Py.Int(row["cache_read"]), Py.Int(row["output"])));
    }

    [Fact]
    public void The_qwen_conversation_has_the_tools_and_the_answer()
    {
        var qwen = new FakeAgentCli(CliCatalog.Qwen, _root);
        var (sid, _) = qwen.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "do it", Model = "qwen3-coder-plus" });

        var (messages, _) = Transcripts.Messages(sid!);

        Assert.Equal([("user", "do it"), ("tool", "Bash: git status"), ("assistant", "done")],
            messages.Select(m => (Py.Str(m["who"]), Py.Str(m["text"]))));
        var row = (JsonObject)HostedSessions.Totals(sid!)!.Models["qwen3-coder-plus"]!;
        Assert.Equal((1000L, 200L, 300L), (Py.Int(row["input"]), Py.Int(row["cache_read"]), Py.Int(row["output"])));
    }

    [Fact]
    public void The_readers_handle_a_message_split_around_a_tool_call_and_a_failed_result()
    {
        var reader = HostedEvents.For(CliCatalog.Antigravity);
        JsonObject Step(int step, JsonObject extra)
        {
            extra["type"] = "step_update";
            extra["step_index"] = step;
            return extra;
        }

        var lines = reader.Lines(
        [
            Step(0, new JsonObject { ["text_delta"] = "смотрю " }),
            Step(0, new JsonObject { ["text_delta"] = "файлы" }),
            Step(1, new JsonObject
            {
                ["tool_info"] = new JsonObject { ["name"] = "edit_file", ["parameters"] = new JsonObject { ["Path"] = "src/A.cs" } },
                ["state"] = "DONE",
            }),
            Step(1, new JsonObject { ["tool_info"] = new JsonObject { ["name"] = "run_command" }, ["state"] = "RUNNING" }),
            Step(2, new JsonObject { ["text_delta"] = "правлю" }),
            new JsonObject { ["type"] = "result", ["status"] = "CANCELLED" },
        ]).ToList();

        Assert.Equal([("assistant", "смотрю файлы"), ("tool", "✎ src/A.cs"), ("assistant", "правлю"), ("error", "! turn cancelled")],
            lines.Select(l => (l.Who, l.Show)));
        Assert.Equal("turn cancelled", reader.Signal(new JsonObject { ["type"] = "result", ["status"] = "CANCELLED" }).Failure);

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
