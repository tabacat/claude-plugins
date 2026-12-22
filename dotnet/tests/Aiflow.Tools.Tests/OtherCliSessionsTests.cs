using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Tools.Tests;

/// <summary>The sessions of opencode and Cursor CLI in a fake holder and of a CLI the user added, with fake programs.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class OtherCliSessionsTests : IDisposable
{
    private readonly TempEnv _env = new();
    private readonly string _root;

    public OtherCliSessionsTests()
    {
        _root = Path.Combine(_env.Dir, "repo");
        Directory.CreateDirectory(_root);
        Opencode.ForgetMajors();
    }

    public void Dispose()
    {
        Opencode.ForgetMajors();
        _env.Dispose();
    }

    private static List<string> Argv(JsonObject turn) => [.. ((JsonArray)turn["argv"]!).Select(a => Py.Str(a))];

    private static string After(List<string> argv, string flag) => argv[argv.IndexOf(flag) + 1];

    private static string Slash(string path) => path.Replace('\\', '/');

    private static long Tokens(JsonNode? n) => n?.GetValue<long>() ?? 0;

    private static List<string> Serve(JsonObject turn) => [.. ((JsonArray)turn["launch"]!["serve_argv"]!).Select(a => Py.Str(a))];

    [Fact]
    public void An_opencode_session_runs_in_a_holder_with_its_session_config_and_the_next_message_opens_it_again()
    {
        var oc = new FakeAgentCli(CliCatalog.Opencode, _root);
        var shared = Path.Combine(_env.Dir, "shared");
        var (sid, output) = oc.Cli.Launch(new LaunchSpec
        {
            Agent = "aiflow:worker",
            Name = "worker: a",
            Prompt = "do it",
            Model = "opencode/glm-5",
            Effort = "high",
            Mode = "plan",
            Dirs = [shared],
        });

        Assert.Equal(string.Empty, output);
        Assert.StartsWith("opencode-", sid);
        var first = Assert.Single(oc.Turns);
        var argv = Argv(first);
        Assert.Equal((FakeAgentCli.HolderExe, "--sid", sid), (argv[0], argv[^2], argv[^1]));
        Assert.Contains("--home", argv);
        Assert.Equal(["/fake/bin/opencode", "serve", "--port", "0"], Serve(first)); // opencode 1
        var launch = (JsonObject)first["launch"]!;
        Assert.Equal(("opencode/glm-5", "plan", 1L, 30L), (Py.AsString(launch["model"]), Py.AsString(launch["agent"]), Py.Int(launch["major"]), Py.Int(launch["idle_minutes"])));
        Assert.StartsWith("1.", Py.AsString(launch["version"])); // the holder remembers what this version cannot do
        Assert.Equal("do it", Py.AsString(first["prompt"]));

        // the config of the session: the rules, the MCP server, the folders
        var job = HostedSessions.JobDir(sid!);
        var configPath = Py.Str(first["env"]![OpencodeCli.ConfigVariable]);
        Assert.Equal(Path.Combine(job, "opencode.json"), configPath);
        var config = (JsonObject)PyJson.Read(configPath)!;
        Assert.Equal([Slash(Path.Combine(job, "instructions.md"))], config["instructions"]!.AsArray().Select(a => Py.Str(a)));
        Assert.Contains("opencode", File.ReadAllText(Path.Combine(job, "instructions.md")));
        Assert.Equal(["aiflow", "mcp"], config["mcp"]!["aiflow"]!["command"]!.AsArray().Select(a => Py.Str(a)));
        var outside = (JsonObject)config["permission"]!["external_directory"]!;
        Assert.Equal("deny", Py.Str(outside["*"]));
        Assert.Equal("allow", Py.Str(outside[Slash(shared) + "/**"]));
        Assert.Equal("allow", Py.Str(outside[Slash(job)]));

        var record = HostedSessions.Read(sid!)!;
        Assert.Equal((HostedSessions.Idle, $"ses_{sid}"), (Py.AsString(record["status"]), Py.AsString(record["thread_id"])));
        Assert.Equal((HolderCli.Runner, HolderEvents.Format), (Py.AsString(record["runner"]), Py.AsString(record["format"])));
        Assert.Null(record["pending_prompt"]);
        Assert.Equal("done", HostedSessions.LastWords(sid!));
        Assert.Contains("$ git status", HostedSessions.Shown(sid!));
        Assert.Contains("> do it", HostedSessions.Shown(sid!));
        // one usage row for the turn: the sum of its steps, the reasoning as output, the input without its cached part
        var usage = HostedSessions.TurnUsage(sid!)!;
        Assert.Equal((1000L, 300L, 200L), (Tokens(usage["input"]), Tokens(usage["output"]), Tokens(usage["cache_read"])));

        // the holder closed: the next message starts a new one on the same thread
        oc.Cli.Resume(sid!, "next", new LaunchSpec { Mode = "bypassPermissions" });
        Assert.Equal(2, oc.Turns.Count);
        Assert.Equal("next", Py.AsString(oc.Turns[^1]["prompt"]));
        Assert.Null(oc.Turns[^1]["launch"]!["agent"]);
        Assert.Equal("allow", Py.Str(((JsonObject)PyJson.Read(configPath)!)["permission"]!["external_directory"]));
        Assert.Equal($"ses_{sid}", Py.AsString(HostedSessions.Read(sid!)!["thread_id"]));

        // no TUI: the console of the session is its event log
        Assert.Null(oc.Cli.Interactive(sid!));
        Assert.Equal(["aiflow", "session-events", sid!, "--follow"], oc.Cli.AttachCommand(sid!, running: false));
    }

    [Fact]
    public void A_live_opencode_holder_takes_messages_answers_and_interrupts_over_its_channel()
    {
        var oc = new FakeAgentCli(CliCatalog.Opencode, _root) { KeepHolder = true };
        var (sid, _) = oc.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });
        var holder = (HolderCli)oc.Cli;
        Assert.True(holder.Live(HostedSessions.Read(sid!)!));

        Assert.Equal((sid, string.Empty), oc.Cli.Resume(sid!, "more", new LaunchSpec()));
        Assert.Equal((sid, string.Empty), holder.Send(sid!, "from the panel", "panel"));
        Assert.Equal((true, (string?)null), holder.Answer(sid!, "per_1", JsonValue.Create("once"), null));
        Assert.Equal((true, (string?)null), holder.Interrupt(sid!));
        Assert.Single(oc.Turns, t => t["launch"] is not null); // one holder for every message

        Assert.Equal(
            [("send", "more", "queue"), ("send", "from the panel", "panel"), ("answer", null, null), ("interrupt", null, null)],
            oc.Channel.Select(c => (Py.Str(c["cmd"]), Py.AsString(c["text"]), Py.AsString(c["source"]))));
        Assert.Equal("per_1", Py.AsString(oc.Channel[2]["ask_id"]));

        // a session that waits for an answer is blocked and says what it asks; continue is refused while it runs
        HostedSessions.Update(sid!, r =>
        {
            r["status"] = HostedSessions.Waiting;
            r["waiting_for"] = new JsonObject { ["id"] = "per_2", ["text"] = "Run git push?", ["options"] = new JsonArray("once", "reject") };
        });
        var entry = oc.Cli.Sessions()[sid!];
        Assert.Equal("blocked", Py.AsString(entry["state"]));
        Assert.Contains("Run git push?", Py.AsString(entry["waitingFor"]));
        Assert.Null(holder.Continue(sid!).Sid);

        Assert.True(oc.Cli.Stop(sid!));
        var record = HostedSessions.Read(sid!)!;
        Assert.Equal(HostedSessions.Stopped, Py.AsString(record["status"]));
        Assert.Null(record["holder"]);
        Assert.False(holder.Live(record));
        Assert.False(holder.Interrupt(sid!).Ok);

        // continue opens a stopped session again without a turn
        Assert.Equal((sid, string.Empty), holder.Continue(sid!));
        Assert.Null(oc.Turns[^1]["prompt"]);
        Assert.Equal(HostedSessions.Idle, Py.AsString(HostedSessions.Read(sid!)!["status"]));
    }

    [Fact]
    public void An_opencode_session_compacts_at_its_own_threshold_in_every_role()
    {
        var oc = new FakeAgentCli(CliCatalog.Opencode, _root);
        var spec = new LaunchSpec { Name = "x", Prompt = "go", Window = 400_000, WindowDefault = 400_000, WindowSetting = "planner_context" };
        var (sid, _) = oc.Cli.Launch(spec);

        var record = HostedSessions.Read(sid!)!;
        Assert.Equal((200_000L, 200_000L, string.Empty), (Py.Int(record["window"]), Py.Int(record["window_default"]), Py.Str(record["window_setting"])));

        // a threshold chosen while the holder is down survives the next message
        HostedSessions.Update(sid!, r => r["compact"] = true);
        Assert.Equal((true, (string?)null), ((HolderCli)oc.Cli).Window(sid!, 150_000));
        oc.Cli.Resume(sid!, "next", spec);
        Assert.Equal(150_000L, Py.Int(HostedSessions.Read(sid!)!["window"]));
    }

    [Fact]
    public void An_opencode_session_says_why_it_cannot_start()
    {
        var oc = new FakeAgentCli(CliCatalog.Opencode, _root) { OpencodeVersion = "unknown" };
        var (none, why) = oc.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });
        Assert.Null(none);
        Assert.Contains("opencode", why);
        Assert.Empty(oc.Turns);
    }

    [Fact]
    public void Opencode_2_runs_its_own_server()
    {
        var oc = new FakeAgentCli(CliCatalog.Opencode, _root) { OpencodeVersion = "opencode v2.1.0" };
        var (sid, _) = oc.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });

        Assert.Equal(["/fake/bin/opencode", "serve", "--hostname", "127.0.0.1", "--port", "0"], Serve(oc.Turns[^1]));
        Assert.Equal(2L, Py.Int(oc.Turns[^1]["launch"]!["major"]));

        // opencode 2 reads its own config form: rules of permissions, the MCP servers under servers
        var config = (JsonObject)PyJson.Read(Py.Str(oc.Turns[^1]["env"]![OpencodeCli.ConfigVariable]))!;
        Assert.Null(config["permission"]);
        var rules = config["permissions"]!.AsArray().Select(r => (Py.Str(r!["action"]), Py.Str(r["resource"]), Py.Str(r["effect"]))).ToList();
        Assert.Contains(("shell", "*", "allow"), rules);
        Assert.Contains(("external_directory", "*", "deny"), rules);
        var job = Slash(HostedSessions.JobDir(sid!));
        Assert.Contains(("external_directory", job + "/*", "allow"), rules);
        Assert.True(rules.IndexOf(("external_directory", "*", "deny")) < rules.IndexOf(("external_directory", job + "/*", "allow")));
        var server = config["mcp"]!["servers"]!["aiflow"]!;
        Assert.Equal(["aiflow", "mcp"], server["command"]!.AsArray().Select(a => Py.Str(a)));
        Assert.False((bool)server["disabled"]!);
    }

    [Fact]
    public void The_opencode_usage_of_a_turn_that_ended_without_its_last_step_does_not_go_to_the_next_one()
    {
        static JsonObject Step(string reason, long input) => new()
        {
            ["type"] = "step_finish",
            ["part"] = new JsonObject { ["reason"] = reason, ["tokens"] = new JsonObject { ["input"] = input, ["output"] = 0 } },
        };

        var reader = new OpencodeEvents();
        Assert.Null(reader.Usage(Step("tool-calls", 900)));
        reader.NewTurn();

        Assert.Equal(100L, Tokens(reader.Usage(Step("stop", 100))!["input"]));
    }

    [Fact]
    public void A_failed_cursor_turn_keeps_the_error()
    {
        var cursor = new FakeAgentCli(CliCatalog.Cursor, _root) { FailTurn = true };
        var (sid, _) = cursor.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go", Mode = "bypassPermissions" });

        var record = HostedSessions.Read(sid!)!;
        Assert.Equal((HostedSessions.Failed, "model refused"), (Py.AsString(record["status"]), Py.AsString(record["error"])));
        Assert.Contains("! model refused", HostedSessions.Shown(sid!));
    }

    [Fact]
    public void A_bypass_cursor_session_leaves_the_config_of_the_working_copy_alone()
    {
        var cursor = new FakeAgentCli(CliCatalog.Cursor, _root) { Tracked = false };
        var path = Path.Combine(_root, ".cursor", "cli.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, """{"permissions":{"allow":["Shell(*)"],"deny":[]}}""");
        var (sid, _) = cursor.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go", Mode = "bypassPermissions" });

        Assert.True(cursor.Cli.Rm(sid!));

        Assert.True(File.Exists(path));
    }

    [Fact]
    public void A_failed_opencode_turn_keeps_the_error()
    {
        var oc = new FakeAgentCli(CliCatalog.Opencode, _root) { FailTurn = true };
        var (sid, _) = oc.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });

        var record = HostedSessions.Read(sid!)!;
        Assert.Equal((HostedSessions.Failed, "model refused"), (Py.AsString(record["status"]), Py.AsString(record["error"])));
        Assert.Contains("! model refused", HostedSessions.Shown(sid!));
    }

    [Fact]
    public void A_cursor_session_runs_over_acp_names_the_rules_and_keeps_its_allow_rules_out_of_the_commits()
    {
        var cursor = new FakeAgentCli(CliCatalog.Cursor, _root) { Tracked = false, GitDir = ".git" };
        Directory.CreateDirectory(Path.Combine(_root, ".git", "info"));
        var shared = Path.Combine(_env.Dir, "shared");
        var (sid, output) = cursor.Cli.Launch(new LaunchSpec
        {
            Agent = "aiflow:worker",
            Name = "worker: a",
            Prompt = "do it",
            Model = "gpt-5",
            Mode = "acceptEdits",
            Dirs = [shared],
        });

        Assert.Equal(string.Empty, output);
        Assert.StartsWith("cursor-", sid);
        var first = Assert.Single(cursor.Turns);
        Assert.Equal(["/fake/bin/cursor-agent", "--model", "gpt-5", "--trust", "acp"], Serve(first)); // no --force
        var launch = (JsonObject)first["launch"]!;
        Assert.Equal(("acp", "cursor", _root),
            (Py.AsString(launch["harness"]), Py.AsString(launch["dialect"]), Py.AsString(launch["cwd"])));
        Assert.Equal(sid, Py.Str(launch["env"]!["AIFLOW_SESSION"]));
        // the holder puts the words about the rules before the first message; the log keeps the user's own words
        var rules = Path.Combine(HostedSessions.JobDir(sid!), "instructions.md");
        Assert.Contains(rules, Py.Str(launch["preface"]));
        Assert.EndsWith("\n\n", Py.Str(launch["preface"]));
        Assert.Equal(HostedSessions.JobDir(sid!), Py.Str(launch["prompt_dir"]));
        Assert.Equal("do it", Py.Str(first["prompt"]));
        Assert.Contains("Cursor CLI", File.ReadAllText(rules));

        var allow = ((JsonObject)PyJson.Read(Path.Combine(_root, ".cursor", "cli.json"))!)["permissions"]!["allow"]!.AsArray().Select(a => Py.Str(a)).ToList();
        Assert.Contains("Shell(*)", allow);
        Assert.Contains("Write(**)", allow);
        Assert.Contains($"Write({Slash(shared)}/**)", allow);
        Assert.Contains("/.cursor/cli.json", File.ReadAllLines(Path.Combine(_root, ".git", "info", "exclude")));

        var record = HostedSessions.Read(sid!)!;
        Assert.Equal((HostedSessions.Idle, $"ses_{sid}"), (Py.AsString(record["status"]), Py.AsString(record["thread_id"])));
        Assert.Equal("done", HostedSessions.LastWords(sid!));

        cursor.Cli.Resume(sid!, "next", new LaunchSpec());
        Assert.Equal("next", Py.Str(cursor.Turns[^1]["prompt"]));
        Assert.Equal($"ses_{sid}", Py.AsString(HostedSessions.Read(sid!)!["thread_id"]));
        Assert.Null(cursor.Cli.Interactive(sid!));
        Assert.False(((HolderCli)cursor.Cli).SteersMidTurn);

        Assert.True(cursor.Cli.Rm(sid!));
        Assert.False(File.Exists(Path.Combine(_root, ".cursor", "cli.json")));
    }

    [Fact]
    public void A_cursor_session_refuses_a_tracked_config_and_bypass_needs_none()
    {
        var cursor = new FakeAgentCli(CliCatalog.Cursor, _root) { Tracked = true };
        var (sid, output) = cursor.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go", Mode = "acceptEdits" });

        Assert.Null(sid);
        Assert.Contains(".cursor/cli.json", output);
        Assert.Empty(cursor.Turns);

        var (bypass, _) = cursor.Cli.Launch(new LaunchSpec { Name = "y", Prompt = "go", Mode = "bypassPermissions" });
        Assert.Contains("--force", Serve(cursor.Turns[^1]));
        Assert.Equal(HostedSessions.Idle, Py.AsString(HostedSessions.Read(bypass!)!["status"]));
        Assert.False(File.Exists(Path.Combine(_root, ".cursor", "cli.json")));
    }

    [Fact]
    public void The_cursor_reviewer_asks_before_it_acts_and_writes_nothing_into_the_working_copy()
    {
        var cursor = new FakeAgentCli(CliCatalog.Cursor, _root) { Tracked = false };
        var sid = HostedSessions.NewSid(CliCatalog.Cursor);

        var launch = ((HolderCli)cursor.Cli).ReviewerLaunch(new ReviewerSpec(sid, "reviewer", "RULES", [], string.Empty, string.Empty,
            new Dictionary<string, string> { ["GH_TOKEN"] = "t" }, _root))!;

        Assert.Equal(["/fake/bin/cursor-agent", "--trust", "acp"], ((JsonArray)launch["serve_argv"]!).Select(a => Py.Str(a)));
        var rules = Path.Combine(HostedSessions.JobDir(sid), "instructions.md");
        Assert.Contains(rules, Py.Str(launch["preface"]));
        Assert.Equal("RULES", File.ReadAllText(rules));
        Assert.Equal("t", Py.AsString(launch["env"]!["GH_TOKEN"]));
        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Fact]
    public void The_log_of_an_older_cursor_session_stays_readable()
    {
        const string sid = "cursor-0badc0de";
        HostedSessions.Write(new JsonObject
        {
            ["sid"] = sid,
            ["tool"] = CliCatalog.Cursor,
            ["cwd"] = _root,
            ["status"] = HostedSessions.Idle,
            ["thread_id"] = "chat-1",
        });
        File.WriteAllLines(HostedSessions.EventLog(sid), new[]
        {
            new JsonObject { ["aiflow"] = "turn", ["prompt_at"] = "2026-01-01T00:00:00Z", ["prompt"] = "do it" },
            new JsonObject
            {
                ["type"] = "tool_call",
                ["subtype"] = "completed",
                ["tool_call"] = new JsonObject { ["shellToolCall"] = new JsonObject { ["args"] = new JsonObject { ["command"] = "git status" } } },
            },
            new JsonObject
            {
                ["type"] = "assistant",
                ["timestamp_ms"] = 1,
                ["message"] = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "old answer" }) },
            },
            new JsonObject { ["type"] = "result", ["subtype"] = "success", ["is_error"] = false, ["result"] = "old answer" },
        }.Select(PyJson.Line));

        // the result repeats the last message: it is not a second answer
        var (messages, _) = Transcripts.Messages(sid);
        Assert.Equal([("user", "do it"), ("tool", "Bash: git status"), ("assistant", "old answer")],
            messages.Select(m => (Py.Str(m["who"]), Py.Str(m["text"]))));
    }

    [Fact]
    public void A_custom_turn_runs_its_commands_and_the_next_one_continues_the_session()
    {
        var my = new FakeAgentCli(FakeAgentCli.MyCli.Id, _root, custom: FakeAgentCli.MyCli);
        var (sid, output) = my.Cli.Launch(new LaunchSpec { Agent = "aiflow:worker", Name = "worker: a", Prompt = "do it", Model = "m1", Mode = "plan" });

        Assert.Equal(string.Empty, output);
        Assert.StartsWith("custom-mycli-", sid);
        var argv = Argv(Assert.Single(my.Turns));
        Assert.Equal(["/fake/bin/mycli", "--model", "m1", "--message-file"], argv[..4]);
        Assert.Contains("CLI the user added", my.PromptTexts[0]);
        Assert.EndsWith("do it", my.PromptTexts[0]);

        var record = HostedSessions.Read(sid!)!;
        Assert.Equal((HostedSessions.Idle, "abc123"), (Py.AsString(record["status"]), Py.AsString(record["thread_id"])));
        Assert.False(Py.Truthy(record["history"]));
        Assert.Equal(FakeAgentCli.MyCli.Resume, Py.AsString(record["resume"]));
        Assert.Contains("working…\nsession: abc123\ndone", HostedSessions.LastWords(sid!));
        Assert.Contains("done", HostedSessions.Shown(sid!));
        Assert.Null(my.Cli.Interactive(sid!));

        my.Cli.Resume(sid!, "next", new LaunchSpec());
        var second = Argv(my.Turns[^1]);
        Assert.Equal(["/fake/bin/mycli", "--resume", "abc123", "--message-file"], second[..4]);
        Assert.Equal("next", my.PromptTexts[^1]);
    }

    [Fact]
    public void A_custom_cli_without_a_session_id_goes_on_with_a_short_history()
    {
        var my = new FakeAgentCli(FakeAgentCli.MyCli.Id, _root, custom: FakeAgentCli.MyCli) { PrintSession = false, Reply = "first answer" };
        var (sid, _) = my.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "first question" });

        var record = HostedSessions.Read(sid!)!;
        Assert.Equal(HostedSessions.Idle, Py.AsString(record["status"]));
        Assert.True(Py.Truthy(record["history"]));

        var (again, error) = my.Cli.Resume(sid!, "second question", new LaunchSpec());
        Assert.Equal((sid, string.Empty), (again, error));
        var argv = Argv(my.Turns[^1]);
        Assert.DoesNotContain("--model", argv); // no model: the flag goes with {model}
        Assert.DoesNotContain("--resume", argv);
        var text = my.PromptTexts[^1];
        Assert.Contains("User: first question", text);
        Assert.Contains("first answer", text);
        Assert.EndsWith("second question", text);
    }

    [Fact]
    public void A_failed_custom_turn_keeps_the_error_output()
    {
        var my = new FakeAgentCli(FakeAgentCli.MyCli.Id, _root, custom: FakeAgentCli.MyCli) { FailTurn = true };
        var (sid, _) = my.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });

        var record = HostedSessions.Read(sid!)!;
        Assert.Equal((HostedSessions.Failed, "mycli: model refused"), (Py.AsString(record["status"]), Py.AsString(record["error"])));
    }

    [Fact]
    public void After_a_failed_continuation_the_next_custom_turn_is_a_new_run_with_the_history()
    {
        var my = new FakeAgentCli(FakeAgentCli.MyCli.Id, _root, custom: FakeAgentCli.MyCli) { Reply = "first answer" };
        var (sid, _) = my.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "first question", Model = "m1" });
        my.FailTurn = true;
        my.Cli.Resume(sid!, "second question", new LaunchSpec());
        Assert.Contains("--resume", Argv(my.Turns[^1]));

        var record = HostedSessions.Read(sid!)!;
        Assert.Equal(HostedSessions.Failed, Py.AsString(record["status"]));
        Assert.Null(Py.AsString(record["thread_id"]));

        my.FailTurn = false;
        var (again, error) = my.Cli.Resume(sid!, "third question", new LaunchSpec());
        Assert.Equal((sid, string.Empty), (again, error));
        var argv = Argv(my.Turns[^1]);
        Assert.Equal(["/fake/bin/mycli", "--model", "m1", "--message-file"], argv[..4]);
        Assert.Contains("User: first question", my.PromptTexts[^1]);
        Assert.EndsWith("third question", my.PromptTexts[^1]);
    }

    [Fact]
    public void The_history_of_a_new_custom_run_keeps_the_last_entries_up_to_its_limit()
    {
        var my = new FakeAgentCli(FakeAgentCli.MyCli.Id, _root, custom: FakeAgentCli.MyCli)
        {
            PrintSession = false,
            Reply = new string('a', CustomSessionCli.HistoryEntry * 2),
        };
        var (sid, _) = my.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "question 0" });
        for (var i = 1; i < 8; i++)
        {
            my.Cli.Resume(sid!, $"question {i}", new LaunchSpec());
        }

        var history = ((CustomSessionCli)my.Cli).History(sid!);

        Assert.InRange(history.Length, CustomSessionCli.HistoryChars / 2, CustomSessionCli.HistoryChars);
        Assert.DoesNotContain("User: question 0", history);
        Assert.Contains("User: question 7", history);
        Assert.Contains("a …", history); // a long answer is cut
        Assert.DoesNotContain(new string('a', CustomSessionCli.HistoryEntry + 1), history);
    }

    [Fact]
    public void A_custom_session_goes_on_with_its_own_commands_when_the_entry_is_edited_or_removed()
    {
        var my = new FakeAgentCli(FakeAgentCli.MyCli.Id, _root, custom: FakeAgentCli.MyCli);
        var (sid, _) = my.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });

        var edited = new FakeAgentCli(FakeAgentCli.MyCli.Id, _root, custom: FakeAgentCli.MyCli with { Resume = "other {session} {prompt}", SessionRe = "id=(\\w+)" });
        Assert.Equal((sid, string.Empty), edited.Cli.Resume(sid!, "next", new LaunchSpec()));
        Assert.Equal(["/fake/bin/mycli", "--resume", "abc123", "--message-file"], Argv(edited.Turns[^1])[..4]);

        var removed = new FakeAgentCli(FakeAgentCli.MyCli.Id, _root);
        Assert.Equal((sid, string.Empty), removed.Cli.Resume(sid!, "again", new LaunchSpec()));
        Assert.Equal(["/fake/bin/mycli", "--resume", "abc123", "--message-file"], Argv(removed.Turns[^1])[..4]);
        Assert.Equal(HostedSessions.Idle, Py.AsString(HostedSessions.Read(sid!)!["status"]));

        // a new session needs the entry
        Assert.Null(removed.Cli.Launch(new LaunchSpec { Name = "y", Prompt = "go" }).Sid);
    }

    [Fact]
    public void A_custom_cli_needs_its_entry_and_its_continuation_command()
    {
        var removed = new FakeAgentCli(FakeAgentCli.MyCli.Id, _root);
        var (none, why) = removed.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });
        Assert.Null(none);
        Assert.Contains("custom-mycli", why);

        var plain = FakeAgentCli.MyCli with { Resume = null, SessionRe = null };
        var noResume = new FakeAgentCli(plain.Id, _root, custom: plain);
        var (sid, output) = noResume.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });
        Assert.Null(sid);
        Assert.NotEmpty(output);
        Assert.Empty(noResume.Turns);
    }

    [Fact]
    public void The_registry_has_every_session_cli_and_the_custom_ones_with_sessions_left()
    {
        var home = AiflowPaths.Home();
        HostedSessions.Write(new JsonObject { ["sid"] = "custom-gone-1a2b3c4d", ["tool"] = "custom-gone", ["root"] = "x" }, home);
        var seams = new HostedSeams { Customs = () => [FakeAgentCli.MyCli] };

        var tools = SessionClis.HostedOf(_root, seams).Select(c => c.Tool).ToList();

        Assert.Equal(["codex", "qwen", "antigravity", "opencode", "cursor", "custom-mycli", "custom-gone"], tools);
        Assert.Equal("custom-mycli", SessionClis.Of(new FakeClaude(), _root, seams).Of("custom-mycli-0a1b2c3d").Tool);
        Assert.IsType<CustomEvents>(HostedEvents.ForSid("custom-mycli-0a1b2c3d"));
    }
}
