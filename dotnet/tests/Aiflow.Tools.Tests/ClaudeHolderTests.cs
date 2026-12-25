using System.Text.Json.Nodes;
using Aiflow.Core.CliTools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Tools.Tests;

/// <summary>Claude Code in a holder: the launch of the reviewer and the version it needs, with a fake claude.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class ClaudeHolderTests : IDisposable
{
    private readonly TempEnv _env = new();

    public void Dispose() => _env.Dispose();

    private FakeAgentCli Fake() => new(CliCatalog.Claude, _env.Dir, home: Path.Combine(_env.Dir, "home"));

    private ReviewerSpec Spec(string model = "sonnet", string effort = "high") => new("claude-0000abcd", "reviewer", "Only read.\n",
        [Path.Combine(_env.Dir, "design")], model, effort, new Dictionary<string, string> { ["GH_TOKEN"] = "" }, _env.Dir);

    private static List<string> Texts(JsonNode? list) => [.. ((JsonArray)list!).Select(x => JsonRead.Str(x))];

    [Fact]
    public void A_reviewer_launch_of_claude_only_reads_and_never_asks()
    {
        var fake = Fake();

        var launch = ((HolderCli)fake.Cli).ReviewerLaunch(Spec())!;

        Assert.Equal(("claude", _env.Dir), (JsonRead.Str(launch["harness"]), JsonRead.Str(launch["cwd"])));
        Assert.Equal(["/fake/bin/claude"], Texts(launch["serve_argv"]));
        var options = (JsonObject)launch["claude"]!;
        Assert.Equal(("dontAsk", "sonnet", "high"),
            (JsonRead.Str(options["permissionMode"]), JsonRead.Str(options["model"]), JsonRead.Str(options["effort"])));
        Assert.Equal(("claude_code", "Only read.\n"),
            (JsonRead.Str(options["systemPrompt"]!["preset"]), JsonRead.Str(options["systemPrompt"]!["append"])));
        Assert.Equal([Path.Combine(_env.Dir, "design")], Texts(options["additionalDirectories"]));
        Assert.False(options.ContainsKey("agent"));

        var allowed = Texts(options["allowedTools"]);
        Assert.Contains("Read", allowed);
        Assert.Contains("Bash(git diff:*)", allowed);
        Assert.DoesNotContain("Bash", allowed);
        var denied = Texts(options["settings"]!["permissions"]!["deny"]);
        Assert.Contains("Write", denied);
        Assert.Contains("PowerShell", denied);
        Assert.All(["Bash(git push:*)", "Bash(git commit:*)", "Bash(gh pr edit:*)", "Bash(aiflow:*)", "Bash(git *--output*)"],
            rule => Assert.Contains(rule, denied));
        Assert.Empty(allowed.Intersect(denied));
    }

    [Fact]
    public void A_reviewer_loads_no_settings_file_no_mcp_server_and_no_memory()
    {
        var launch = ((HolderCli)Fake().Cli).ReviewerLaunch(Spec())!;

        // an empty list, not an absent one: without the list the holder loads every settings file
        Assert.Empty(Assert.IsType<JsonArray>(launch["claude"]!["settingSources"]));
        Assert.True((bool)launch["claude"]!["strictMcpConfig"]!);
        Assert.Equal("1", JsonRead.Str(launch["env"]!["CLAUDE_CODE_DISABLE_AUTO_MEMORY"]));
    }

    [Fact]
    public void A_session_of_a_task_keeps_the_settings_files_of_the_user_and_the_project()
    {
        var fake = Fake();
        _env.Trust(_env.Dir);
        var (sid, output) = fake.Cli.Launch(new LaunchSpec { Agent = "aiflow:worker", Name = "worker: a", Prompt = "do it" });

        Assert.True(sid is not null, output);
        var launch = Assert.Single(fake.Turns)["launch"]!;
        Assert.False(((JsonObject)launch["claude"]!).ContainsKey("settingSources"));
        Assert.False(((JsonObject)launch["claude"]!).ContainsKey("strictMcpConfig"));
        Assert.False(((JsonObject)launch["env"]!).ContainsKey("CLAUDE_CODE_DISABLE_AUTO_MEMORY"));
    }

    [Fact]
    public void A_reviewer_does_not_take_the_session_of_the_worker_that_started_it()
    {
        var fake = Fake();

        var env = ((HolderCli)fake.Cli).ReviewerLaunch(Spec())!["env"]!;

        // "" removes the variable that the holder inherits
        Assert.All(["GH_TOKEN", "AIFLOW_SESSION", "CLAUDE_CODE_SESSION_ID"], name => Assert.Equal(string.Empty, JsonRead.AsString(env[name])));
        Assert.Equal(HostedSessions.JobDir("claude-0000abcd", fake.Seams.Home), JsonRead.Str(env["CLAUDE_JOB_DIR"]));
    }

    private void SetConfig(JsonObject config)
    {
        Directory.CreateDirectory(Path.Combine(_env.Dir, ".aiflow"));
        AiflowJson.Write(Path.Combine(_env.Dir, ".aiflow", "config.json"), config);
    }

    private static string? Ttl(JsonNode env) => JsonRead.AsString(env[ClaudeEnv.CacheTtlVariable]);

    [Theory]
    [InlineData("5m", "5m")]
    [InlineData("", null)]
    [InlineData("10m", null)]
    public void A_reviewer_gets_the_cache_lifetime_of_the_project(string option, string? expected)
    {
        SetConfig(new JsonObject { ["reviewer_cache_ttl"] = option, ["worker_cache_ttl"] = "1h" });

        var env = ((HolderCli)Fake().Cli).ReviewerLaunch(Spec())!["env"]!;

        Assert.Equal(expected, Ttl(env));
    }

    [Theory]
    [InlineData("5m", null)] // aiflow gave it to the session that started this process
    [InlineData(null, "1h")] // the user's own
    public void Only_a_cache_lifetime_that_aiflow_gave_is_not_inherited(string? mark, string? left)
    {
        Environment.SetEnvironmentVariable(ClaudeEnv.CacheTtlMark, mark);
        Environment.SetEnvironmentVariable(ClaudeEnv.CacheTtlVariable, "1h");
        try
        {
            ClaudeEnv.DropInheritedCacheTtl();

            Assert.Equal(left, Environment.GetEnvironmentVariable(ClaudeEnv.CacheTtlVariable));
            Assert.Null(Environment.GetEnvironmentVariable(ClaudeEnv.CacheTtlMark));
        }
        finally
        {
            Environment.SetEnvironmentVariable(ClaudeEnv.CacheTtlMark, null);
            Environment.SetEnvironmentVariable(ClaudeEnv.CacheTtlVariable, null);
        }
    }

    [Fact]
    public void A_start_after_continue_and_after_a_resume_of_the_queue_takes_the_value_of_then()
    {
        var fake = Fake();
        var cli = (HolderCli)fake.Cli;
        _env.Trust(_env.Dir);
        SetConfig(new JsonObject { ["worker_cache_ttl"] = "5m" });
        // a session of an older aiflow: its record names no option
        var (sid, output) = cli.Launch(new LaunchSpec { Name = "worker: a", Prompt = "do it" });
        Assert.True(sid is not null, output);

        // the queue wakes it: the record gets the option
        cli.Resume(sid!, "go on", new LaunchSpec { CacheSetting = "worker_cache_ttl" });
        Assert.Equal("5m", Ttl(fake.Turns[^1]["launch"]!["claude"]!["settings"]!["env"]!));

        // "Continue" of the panel
        SetConfig(new JsonObject { ["worker_cache_ttl"] = "1h" });
        cli.Continue(sid!);
        Assert.Equal("1h", Ttl(fake.Turns[^1]["launch"]!["claude"]!["settings"]!["env"]!));
    }

    [Fact]
    public void A_session_of_another_cli_gets_no_cache_variable()
    {
        var fake = new FakeAgentCli(CliCatalog.Opencode, _env.Dir, home: Path.Combine(_env.Dir, "home"));
        SetConfig(new JsonObject { ["worker_cache_ttl"] = "5m" });

        var (sid, output) = fake.Cli.Launch(new LaunchSpec { Name = "worker: a", Prompt = "do it", CacheSetting = "worker_cache_ttl" });

        Assert.True(sid is not null, output);
        var launch = Assert.Single(fake.Turns)["launch"]!;
        Assert.DoesNotContain(ClaudeEnv.CacheTtlVariable, launch.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Each_start_of_a_session_takes_the_value_of_its_cache_option_then()
    {
        var fake = Fake();
        _env.Trust(_env.Dir);
        SetConfig(new JsonObject { ["worker_cache_ttl"] = "5m" });
        var (sid, output) = fake.Cli.Launch(new LaunchSpec { Name = "worker: a", Prompt = "do it", CacheSetting = "worker_cache_ttl" });
        Assert.True(sid is not null, output);
        Assert.Equal("5m", Ttl(fake.Turns[^1]["launch"]!["claude"]!["settings"]!["env"]!));

        // a message of the panel has no launch data: the record names the option, the config has the value
        SetConfig(new JsonObject { ["worker_cache_ttl"] = "1h" });
        ((HolderCli)fake.Cli).Send(sid!, "go on", "panel");
        Assert.Equal("1h", Ttl(fake.Turns[^1]["launch"]!["claude"]!["settings"]!["env"]!));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void A_session_without_a_cache_option_gets_no_variable(string? setting)
    {
        var fake = Fake();
        _env.Trust(_env.Dir);
        SetConfig(new JsonObject { ["worker_cache_ttl"] = "5m", ["planner_cache_ttl"] = "5m" });

        var (sid, output) = fake.Cli.Launch(new LaunchSpec { Name = "a", Prompt = "do it", CacheSetting = setting });

        Assert.True(sid is not null, output);
        var env = (JsonObject)Assert.Single(fake.Turns)["launch"]!["claude"]!["settings"]!["env"]!;
        Assert.False(env.ContainsKey(ClaudeEnv.CacheTtlVariable));
    }

    [Fact]
    public void Without_a_model_and_an_effort_claude_keeps_its_own()
    {
        var options = (JsonObject)((HolderCli)Fake().Cli).ReviewerLaunch(Spec(string.Empty, string.Empty))!["claude"]!;

        Assert.False(options.ContainsKey("model"));
        Assert.False(options.ContainsKey("effort"));
    }

    [Theory]
    [InlineData("2.1.354 (Claude Code)", true)]
    [InlineData("2.2.0 (Claude Code)", true)]
    [InlineData("2.1.99 (Claude Code)", false)]
    [InlineData("what?", false)]
    public void The_version_is_compared_by_its_numbers(string version, bool fits)
    {
        var fake = Fake();
        fake.ClaudeVersion = version;

        if (fits)
        {
            Assert.NotNull(((HolderCli)fake.Cli).ReviewerLaunch(Spec()));
            return;
        }

        var e = Assert.Throws<AiflowError>(() => ((HolderCli)fake.Cli).ReviewerLaunch(Spec()));
        Assert.Contains(ClaudeHolderCli.MinVersion, e.Message, StringComparison.Ordinal);
        Assert.Contains(version, e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("cli.js")]
    [InlineData("bin/claude.exe")]
    public void An_npm_shim_starts_the_program_of_the_package(string bin)
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // a shim that runs through cmd is only there
        }

        var package = Path.Combine(_env.Dir, "npm", "node_modules", "@anthropic-ai", "claude-code");
        var program = Path.GetFullPath(Path.Combine(package, bin));
        Directory.CreateDirectory(Path.GetDirectoryName(program)!);
        File.WriteAllText(program, string.Empty);
        AiflowJson.Write(Path.Combine(package, "package.json"), new JsonObject { ["bin"] = new JsonObject { ["claude"] = bin } });
        var shim = Path.Combine(_env.Dir, "npm", "claude.cmd");
        File.WriteAllText(shim, string.Empty);
        var seams = Fake().Seams with
        {
            Which = name => name switch { "claude" => shim, "node" => "/fake/node", _ => null },
            Run = (argv, _, _, _) => new ProcessResult([.. argv], 0, ClaudeHolderCli.MinVersion, string.Empty),
        };

        var launch = new ClaudeHolderCli(_env.Dir, seams).ReviewerLaunch(Spec())!;

        // a native program runs itself, a script runs with node
        Assert.Equal(bin.EndsWith(".exe", StringComparison.Ordinal) ? [program] : ["/fake/node", program], Texts(launch["serve_argv"]));
    }
}
