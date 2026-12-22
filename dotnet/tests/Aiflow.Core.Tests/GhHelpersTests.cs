using System.Text.Json.Nodes;

namespace Aiflow.Core.Tests;

/// <summary><c>test_gh_account.Account</c>: gh of aiflow and of task sessions runs as the project's account.</summary>
[Collection(LanguageCollection.Name)]
public sealed class AccountTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "aiflow-gh-" + Guid.NewGuid().ToString("N"));
    private readonly string _root;
    private readonly string _wt;
    private readonly string? _lang = Environment.GetEnvironmentVariable("AIFLOW_LANG");

    public AccountTests()
    {
        _root = Path.Combine(_tmp, "repo");
        _wt = Path.Combine(_root, ".claude", "worktrees", "task", "src");
        Directory.CreateDirectory(_wt);
        AiflowJson.Write(Config, new JsonObject { ["gh_account"] = "anon-cat" });
        Environment.SetEnvironmentVariable("AIFLOW_LANG", "ru");
        Lang.Forget();
    }

    private string Config => Path.Combine(_root, ".aiflow", "config.json");

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("AIFLOW_LANG", _lang);
        Lang.Forget();
        GhAccount.ForgetTokens();
        try
        {
            Directory.Delete(_tmp, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void AccountIsFoundFromTheRootAndFromAWorktree()
    {
        Assert.Equal("anon-cat", GhAccount.For(_root));
        Assert.Equal("anon-cat", GhAccount.For(_wt));
        Assert.Equal(string.Empty, GhAccount.For(_tmp));
        Assert.Equal(string.Empty, GhAccount.For(null));
    }

    [Fact]
    public void BadLoginIsIgnored()
    {
        // the login goes into a shell command (CLAUDE_ENV_FILE): letters, digits and hyphens only
        AiflowJson.Write(Config, new JsonObject { ["gh_account"] = "x; rm -rf /" });
        Assert.Equal(string.Empty, GhAccount.For(_root));
    }

    [Fact]
    public void GhCallsGetTheProjectToken()
    {
        var (env, error) = GhAccount.Env(["C:/bin/gh.exe", "pr", "list"], _wt, NoToken(), Tok);
        Assert.Equal(("tok-anon-cat", string.Empty), (env!["GH_TOKEN"], error));
    }

    [Fact]
    public void OtherCommandsAndProjectsWithoutAnAccountAreUntouched()
    {
        var none = NoToken();
        Assert.Equal((none, string.Empty), GhAccount.Env(["git", "push"], _root, none, Tok));
        AiflowJson.Write(Config, new JsonObject { ["gh_account"] = string.Empty });
        Assert.Equal((none, string.Empty), GhAccount.Env(["gh", "pr", "list"], _root, none, Tok));
    }

    [Fact]
    public void ExplicitTokenWins()
    {
        // the review bot (review_identity: bot) passes its own GH_TOKEN: it is not replaced
        var (env, _) = GhAccount.Env(["gh", "pr", "review"], _root, new Dictionary<string, string> { ["GH_TOKEN"] = "bot" }, Tok);
        Assert.Equal("bot", env!["GH_TOKEN"]);
    }

    [Fact]
    public void AccountNotSignedInStopsGhInsteadOfUsingTheActiveOne()
    {
        // the guard of the test library hides gh: its token is "" as for an account that is not signed in
        var p = ProcessRunner.RunTree(["gh", "pr", "create"], _root, env: NoToken());
        Assert.Equal(1, p.ExitCode);
        Assert.Contains("anon-cat", p.Stderr, StringComparison.Ordinal);
        Assert.Contains("gh auth login", p.Stderr, StringComparison.Ordinal);
    }

    // the environment without GH_TOKEN: env=None of Python with os.environ.pop("GH_TOKEN"), not changing this process
    private static Dictionary<string, string> NoToken()
    {
        var env = GhAccount.CurrentEnvironment();
        env.Remove("GH_TOKEN");
        return env;
    }

    private static string Tok(string login) => $"tok-{login}";
}

/// <summary>Unit tests of <c>gh_token</c>, <c>is_gh</c> and <c>gh_with_retry</c>.</summary>
public sealed class GhHelpersTests
{
    [Fact]
    public void TokenIsAskedOnceAndCachedForItsTime()
    {
        var calls = new List<IReadOnlyList<string>>();
        var clock = new FixedClock(DateTimeOffset.Parse("2026-12-13T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        RunProcess run = (cmd, _, timeout, _) =>
        {
            calls.Add(cmd);
            Assert.Equal(30, timeout);
            return new ProcessResult(cmd, 0, "gho_x\n", string.Empty);
        };
        var login = "cache-" + Guid.NewGuid().ToString("N")[..8];
        try
        {
            Assert.Equal("gho_x", GhAccount.Token(login, run, clock));
            clock.Now += TimeSpan.FromSeconds(GhAccount.TokenTtlSeconds - 1);
            Assert.Equal("gho_x", GhAccount.Token(login, run, clock));
            Assert.Single(calls);
            Assert.Equal(["auth", "token", "--hostname", "github.com", "--user", login], calls[0].Skip(1));
            clock.Now += TimeSpan.FromSeconds(2);
            GhAccount.Token(login, run, clock);
            Assert.Equal(2, calls.Count);
        }
        finally
        {
            GhAccount.ForgetTokens();
        }
    }

    [Fact]
    public void TokenOfAnAccountThatIsNotSignedInIsEmptyAndNotCached()
    {
        var count = 0;
        RunProcess run = (cmd, _, _, _) =>
        {
            count++;
            return new ProcessResult(cmd, 1, string.Empty, "no oauth token");
        };
        var login = "none-" + Guid.NewGuid().ToString("N")[..8];
        Assert.Equal(string.Empty, GhAccount.Token(login, run));
        Assert.Equal(string.Empty, GhAccount.Token(login, run));
        Assert.Equal(2, count);
    }

    [Theory]
    [InlineData("gh", true)]
    [InlineData("C:/bin/gh.exe", true)]
    [InlineData("/usr/bin/GH", true)]
    [InlineData("git", false)]
    [InlineData("ghx", false)]
    public void IsGhLooksAtTheFileStem(string exe, bool expected) => Assert.Equal(expected, GhAccount.IsGh(exe));

    [Fact]
    public void ReadsAndWritesAreTold()
    {
        Assert.True(GhRetry.IsRead(["pr", "view", "1"]));
        Assert.True(GhRetry.IsRead(["run", "list"]));
        Assert.False(GhRetry.IsRead(["pr", "edit", "1"]));
        Assert.False(GhRetry.IsRead(["pr"]));
        Assert.True(GhRetry.IsRead(["api", "repos/o/r"]));
        Assert.True(GhRetry.IsRead(["api", "graphql", "-f", "query=query { x }"]));
        Assert.False(GhRetry.IsRead(["api", "graphql", "-f", "query=mutation { x }"]));
        Assert.False(GhRetry.IsRead(["api", "repos/o/r", "--method", "POST"]));
        Assert.True(GhRetry.IsRead(["api", "repos/o/r", "-X", "get"]));
    }

    [Fact]
    public void ASafeNetworkFailureIsRetriedForAWrite()
    {
        var waits = new List<TimeSpan>();
        var answers = new Queue<ProcessResult>([Fail("dial tcp: lookup api.github.com"), Ok()]);
        var p = GhRetry.WithRetry(answers.Dequeue, ["pr", "edit", "1"], waits.Add);
        Assert.Equal(0, p.ExitCode);
        Assert.Equal([TimeSpan.FromSeconds(3)], waits);
    }

    [Fact]
    public void AFailureAfterSendingIsRetriedOnlyForARead()
    {
        var waits = new List<TimeSpan>();
        var p = GhRetry.WithRetry(() => Fail("HTTP 502: Bad Gateway"), ["pr", "edit", "1"], waits.Add);
        Assert.Equal(1, p.ExitCode);
        Assert.Empty(waits);

        p = GhRetry.WithRetry(() => Fail("HTTP 502: Bad Gateway"), ["pr", "view", "1"], waits.Add);
        Assert.Equal(1, p.ExitCode);
        Assert.Equal([3, 10, 30], waits.Select(w => (int)w.TotalSeconds));
    }

    [Fact]
    public void AHangingReadIsRunAgainOnceAtOnce()
    {
        var count = 0;
        ProcessResult Call()
        {
            count++;
            return count == 1 ? throw new AiflowError("таймаут 60 с: gh pr view") : Ok();
        }

        Assert.Equal(0, GhRetry.WithRetry(Call, ["pr", "view", "1"], _ => { }).ExitCode);
        Assert.Equal(2, count);
        Assert.Throws<AiflowError>(() => GhRetry.WithRetry(() => throw new AiflowError("timeout 60 s"), ["pr", "view"], _ => { }));
        Assert.Throws<AiflowError>(() => GhRetry.WithRetry(() => throw new AiflowError("timeout 60 s"), ["pr", "edit"], _ => { }));
    }

    private static ProcessResult Fail(string stderr) => new(["gh"], 1, string.Empty, stderr);

    private static ProcessResult Ok() => new(["gh"], 0, "{}", string.Empty);
}

/// <summary><c>test_opencode2.Pick</c>: which opencode aiflow runs, and its own server for opencode 2.</summary>
[Collection(LanguageCollection.Name)]
public sealed class PickTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "aiflow-oc-" + Guid.NewGuid().ToString("N"));
    private readonly string? _home = Environment.GetEnvironmentVariable("AIFLOW_HOME");
    private readonly string? _local = Environment.GetEnvironmentVariable("LOCALAPPDATA");

    public PickTests()
    {
        Directory.CreateDirectory(_tmp);
        Environment.SetEnvironmentVariable("AIFLOW_HOME", Path.Combine(_tmp, "home"));
        Environment.SetEnvironmentVariable("LOCALAPPDATA", Path.Combine(_tmp, "local"));
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("AIFLOW_HOME", _home);
        Environment.SetEnvironmentVariable("LOCALAPPDATA", _local);
        Opencode.ForgetMajors();
        try
        {
            Directory.Delete(_tmp, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void PathIsUsedWithoutDesktop() => Assert.Equal("/bin/opencode", Opencode.Exe(_ => "/bin/opencode"));

    [SkippableFact]
    public void DesktopCliWinsOverPath()
    {
        // OpenCode Desktop installs its CLI so only on Windows; an old opencode of npm on PATH failed on its database
        Skip.IfNot(OperatingSystem.IsWindows(), "OpenCode Desktop installs the CLI so only on Windows");
        var exe = Desktop();
        Assert.Equal(exe, Opencode.Exe(_ => "C:/npm/opencode.cmd"));
    }

    [Fact]
    public void ExplicitPathInTheConfigWins()
    {
        var mine = Path.Combine(_tmp, "my-opencode.exe");
        File.WriteAllText(mine, string.Empty);
        AiflowJson.Write(Path.Combine(_tmp, "home", "config.json"), new JsonObject { ["opencode"] = mine });
        if (OperatingSystem.IsWindows())
        {
            Desktop();
        }

        Assert.Equal(mine, Opencode.Exe());
    }

    [Fact]
    public void PrivateServerOnlyForOpencode2()
    {
        foreach (var (output, flags) in new[] { ("1.19.5\n", Array.Empty<string>()), ("opencode v2.2.0\n", ["--standalone"]), (string.Empty, []) })
        {
            Opencode.ForgetMajors();
            RunProcess run = (cmd, _, _, _) => new ProcessResult(cmd, 0, output, string.Empty);
            Assert.Equal(flags, Opencode.Private("oc", run));
        }
    }

    private string Desktop()
    {
        var exe = Path.Combine(_tmp, "local", "Programs", "@opencode-aidesktop", "resources", "opencode-cli.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.WriteAllText(exe, string.Empty);
        return exe;
    }
}

/// <summary><c>test_dispatcher.ContextWindow</c> 1-2: the context window of each role.</summary>
public sealed class ContextWindowTests
{
    [Fact]
    public void WindowIsSetForEachRole()
    {
        var cfg = Settings.DefaultConfig();
        cfg["planner_context"] = 200000;
        cfg["worker_context"] = new JsonObject { ["complex"] = 300000, ["simple"] = 150000 };
        Assert.Equal(200000, Models.ContextChoice(cfg, [], "planner"));
        Assert.Equal(300000, Models.ContextChoice(cfg, new JsonObject { ["complexity"] = "complex" }, "worker"));
        Assert.Equal(150000, Models.ContextChoice(cfg, [], "worker"));
    }

    [Fact]
    public void ZeroLeavesTheDefaultWindowAndLimitsApply()
    {
        Assert.Equal(0, Models.ContextChoice(new JsonObject { ["planner_context"] = 0 }, [], "planner"));
        Assert.Equal(0, Models.ContextChoice([], [], "worker"));
        Assert.Equal(100000, Models.ContextChoice(new JsonObject { ["worker_context"] = 5000 }, [], "worker"));
    }
}
