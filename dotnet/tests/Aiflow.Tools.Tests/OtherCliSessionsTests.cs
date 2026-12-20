using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Tools.Tests;

/// <summary>The sessions aiflow hosts for opencode, Cursor CLI and a CLI the user added, with fake programs.</summary>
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

    [Fact]
    public void An_opencode_turn_runs_with_its_session_config_and_the_next_one_resumes()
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
        Assert.Equal(["/fake/bin/opencode", "run", "--format", "json"], argv[..4]);
        Assert.Equal(("opencode/glm-5", "plan", "high"), (After(argv, "--model"), After(argv, "--agent"), After(argv, "--variant")));
        Assert.Equal(OpencodeCli.Message, argv[^1]);
        Assert.DoesNotContain("--session", argv);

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
        Assert.Equal("done", HostedSessions.LastWords(sid!));
        Assert.Contains("$ git status", HostedSessions.Shown(sid!));
        // one usage row for the turn: the sum of its steps, the cached input apart, the reasoning as output
        var usage = HostedSessions.TurnUsage(sid!)!;
        Assert.Equal((1000L, 300L, 200L, 1L), (Tokens(usage["input"]), Tokens(usage["output"]), Tokens(usage["cache_read"]), Tokens(usage["cycles"])));

        oc.Cli.Resume(sid!, "next", new LaunchSpec { Mode = "bypassPermissions" });
        var second = Argv(oc.Turns[^1]);
        Assert.Equal($"ses_{sid}", After(second, "--session"));
        Assert.DoesNotContain("--agent", second);
        Assert.Equal("allow", Py.Str(((JsonObject)PyJson.Read(configPath)!)["permission"]!["external_directory"]));

        var command = oc.Cli.Interactive(sid!)!;
        Assert.Equal(["/fake/bin/opencode", "-s", $"ses_{sid}", "--model", "opencode/glm-5"], command);
    }

    [Fact]
    public void Opencode_2_runs_its_own_server()
    {
        var oc = new FakeAgentCli(CliCatalog.Opencode, _root) { OpencodeVersion = "opencode v2.1.0" };
        var (sid, _) = oc.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });

        Assert.Equal(["/fake/bin/opencode", "run", "--standalone", "--format", "json"], Argv(oc.Turns[^1])[..5]);
        Assert.Equal(["/fake/bin/opencode", "--standalone", "-s", $"ses_{sid}"], oc.Cli.Interactive(sid!));
    }

    [Fact]
    public void A_failed_opencode_turn_keeps_the_error()
    {
        var oc = new FakeAgentCli(CliCatalog.Opencode, _root) { FailTurn = true };
        var (sid, _) = oc.Cli.Launch(new LaunchSpec { Name = "x", Prompt = "go" });

        var record = HostedSessions.Read(sid!)!;
        Assert.Equal((HostedSessions.Failed, "model refused"), (Py.AsString(record["status"]), Py.AsString(record["error"])));
    }

    [Fact]
    public void A_cursor_turn_names_the_rules_and_keeps_its_allow_rules_out_of_the_commits()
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
        var argv = Argv(Assert.Single(cursor.Turns));
        Assert.Equal(["/fake/bin/cursor-agent", "-p", "--output-format", "stream-json", "--model", "gpt-5"], argv[..6]);
        Assert.DoesNotContain("--force", argv);
        Assert.DoesNotContain("--resume", argv);
        var rules = Path.Combine(HostedSessions.JobDir(sid!), "instructions.md");
        Assert.Contains(rules, argv[^1]);
        Assert.EndsWith("do it", argv[^1]);
        Assert.Contains("Cursor CLI", File.ReadAllText(rules));

        var allow = ((JsonObject)PyJson.Read(Path.Combine(_root, ".cursor", "cli.json"))!)["permissions"]!["allow"]!.AsArray().Select(a => Py.Str(a)).ToList();
        Assert.Contains("Shell(*)", allow);
        Assert.Contains("Write(**)", allow);
        Assert.Contains($"Write({Slash(shared)}/**)", allow);
        Assert.Contains("/.cursor/cli.json", File.ReadAllLines(Path.Combine(_root, ".git", "info", "exclude")));

        var record = HostedSessions.Read(sid!)!;
        Assert.Equal((HostedSessions.Idle, $"chat-{sid}"), (Py.AsString(record["status"]), Py.AsString(record["thread_id"])));
        Assert.Equal("done", HostedSessions.LastWords(sid!));
        // the result repeats the last message: it is not a second answer
        Assert.Single(HostedSessions.Lines(sid!), l => l.Who == "assistant");
        Assert.Equal(0L, Tokens(HostedSessions.TurnUsage(sid!)!["cycles"])); // Cursor reports no tokens

        // a long message goes through a file of the job folder
        cursor.Cli.Resume(sid!, new string('x', CursorCli.InlinePrompt + 1), new LaunchSpec());
        var second = Argv(cursor.Turns[^1]);
        Assert.Equal($"chat-{sid}", After(second, "--resume"));
        Assert.StartsWith("Your message is in the file ", second[^1]);
        Assert.Equal(["/fake/bin/cursor-agent", "--resume", $"chat-{sid}", "--model", "gpt-5"], cursor.Cli.Interactive(sid!));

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
        Assert.Contains("--force", Argv(cursor.Turns[^1]));
        Assert.Equal(HostedSessions.Idle, Py.AsString(HostedSessions.Read(bypass!)!["status"]));
        Assert.False(File.Exists(Path.Combine(_root, ".cursor", "cli.json")));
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
