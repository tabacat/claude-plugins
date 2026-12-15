using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Service.Desktop;

namespace Aiflow.Service.Tests;

/// <summary>
/// <c>aiflow desktop</c>: which install it picks, what it runs and where the output goes. The child is never started:
/// the seam records it.
/// </summary>
public sealed class DesktopVerbTests : IDisposable
{
    private const string Address = "aiflow://open?id=a&project=b";
    private readonly string _tmp = Directory.CreateTempSubdirectory("aiflow-desktop-").FullName;
    private readonly List<DesktopChild> _children = [];
    private readonly Dictionary<string, string> _variables = [];
    private readonly StringWriter _stderr = new();

    private string Home => Path.Combine(_tmp, "home");

    private string Cache => Path.Combine(_tmp, "claude", "plugins", "cache", "mkt", "aiflow");

    private string Log => Path.Combine(Home, "service.log");

    private DesktopVerbSeams Seams => new()
    {
        Spawn = child =>
        {
            _children.Add(child);
            return 7;
        },
        Variable = name => _variables.GetValueOrDefault(name),
        Environ = () => new Dictionary<string, string> { ["PATH"] = "/a" + Path.PathSeparator + "/b" },
        Home = () => Home,
        Windows = true,
        Clock = new FixedClock(new DateTimeOffset(2026, 12, 15, 7, 0, 0, TimeSpan.Zero)),
    };

    public void Dispose()
    {
        _stderr.Dispose();
        try
        {
            Directory.Delete(_tmp, recursive: true);
        }
        catch (IOException)
        {
            // a leftover temporary folder is harmless
        }
    }

    [Fact]
    public void Url_runs_the_binary_of_the_newest_install_and_logs_the_line()
    {
        Plugin(Path.Combine(Cache, "1.9.0"));
        var newest = Plugin(Path.Combine(Cache, "1.10.0"));
        Plugin(Path.Combine(Cache, "2.0.0"), name: "other");
        var exe = Binary("1.10.0");

        var code = Run("--cache", Cache, "--root", Path.Combine(Cache, "1.9.0"), "url", Address);

        Assert.Equal(7, code);
        var child = Assert.Single(_children);
        Assert.Equal([exe, "url", Address], child.Args);
        Assert.Equal(Home, child.Cwd);
        Assert.Equal(Log, child.LogPath);
        Assert.Equal(newest, child.Env[BuildInfo.PluginRootVariable]);
        Assert.False(child.Env.ContainsKey("PYTHONUTF8"));
        Assert.Equal($"2026-12-15T10:00:00+0300 адрес: {newest} (dotnet {exe})\n", File.ReadAllText(Log));
    }

    [Fact]
    public void Cli_passes_every_argument_on_and_shares_the_console()
    {
        Plugin(Path.Combine(Cache, "1.2.3"));
        var exe = Binary("1.2.3");

        Assert.Equal(7, Run("--cache", Cache, "cli", "list", "--json", "--cache", "x"));

        var child = Assert.Single(_children);
        Assert.Equal([exe, "list", "--json", "--cache", "x"], child.Args);
        Assert.Null(child.LogPath);
        Assert.False(File.Exists(Log));
    }

    [Fact]
    public void Service_open_and_mcp_without_a_binary_use_the_wrapper_of_the_install()
    {
        var install = Plugin(Path.Combine(Cache, "1.2.3"));
        var wrapper = Wrapper(install);

        Run("--cache", Cache, "service");
        Run("--cache", Cache, "open");
        Run("--cache", Cache, "mcp");

        Assert.Equal(["cmd", "/d", "/c", wrapper, "service"], _children[0].Args);
        Assert.Equal(["cmd", "/d", "/c", wrapper, "up", "--open"], _children[1].Args);
        Assert.Equal(["cmd", "/d", "/c", wrapper, "mcp"], _children[2].Args);
        Assert.Contains($"ярлык: {install} (dotnet {wrapper})\n", File.ReadAllText(Log), StringComparison.Ordinal);
    }

    [Fact]
    public void Wrapper_outside_windows_runs_itself()
    {
        var install = Plugin(Path.Combine(Cache, "1.2.3"));
        var wrapper = Path.Combine(install, "bin", "aiflow");
        Directory.CreateDirectory(Path.GetDirectoryName(wrapper)!);
        File.WriteAllText(wrapper, "#!/bin/sh");

        Assert.Equal(7, DesktopVerb.Run(["--cache", Cache, "service"], _stderr, Seams with { Windows = false }));

        Assert.Equal([wrapper, "service"], Assert.Single(_children).Args);
    }

    [Fact]
    public void Engine_setting_does_not_change_what_runs()
    {
        Plugin(Path.Combine(Cache, "1.2.3"));
        var exe = Binary("1.2.3");
        PyJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["engine"] = "python" });
        _variables["AIFLOW_ENGINE"] = "python";

        Run("--cache", Cache, "service");

        Assert.Equal([exe, "service"], Assert.Single(_children).Args);
    }

    [Fact]
    public void Mcp_names_the_engine_on_stderr()
    {
        Plugin(Path.Combine(Cache, "1.2.3"));
        var exe = Binary("1.2.3");

        Run("--cache", Cache, "mcp");

        Assert.Equal([exe, "mcp"], Assert.Single(_children).Args);
        Assert.Null(_children[0].LogPath);
        Assert.Contains($"aiflow mcp: dotnet {exe}\n", _stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Without_an_install_in_the_cache_the_root_of_a_repository_copy_runs()
    {
        var root = Plugin(Path.Combine(_tmp, "repo", "plugins", "aiflow"));
        var exe = Path.Combine(_tmp, "repo", "dotnet", "artifacts", "aiflow", "aiflow.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.WriteAllText(exe, string.Empty);

        Run("--cache", Path.Combine(_tmp, "nothing"), "--root", root, "service");

        Assert.Equal([exe, "service"], Assert.Single(_children).Args);
    }

    [Fact]
    public void Missing_plugin_is_an_error_only_for_the_terminal()
    {
        Assert.Equal(1, Run("--cache", Cache, "cli", "status"));
        Assert.Equal("aiflow: the plugin is not installed (claude plugin install aiflow)\n", _stderr.ToString());
        Assert.Equal(0, Run("--cache", Cache, "service"));
        Assert.Empty(_children);
    }

    [Fact]
    public void Url_and_cli_without_a_binary_say_so_where_the_mode_writes()
    {
        var install = Plugin(Path.Combine(Cache, "1.2.3"));
        Wrapper(install); // cmd would break the arguments: the wrapper is not used for these modes

        Assert.Equal(1, Run("--cache", Cache, "url", Address));
        Assert.Equal(1, Run("--cache", Cache, "cli", "status"));

        Assert.Empty(_children);
        // the language of the machine: the line is the same in both
        var line = Lang.L($"aiflow: нет .NET-бинарника для {install}; запустите aiflow один раз, чтобы скачать его",
            $"aiflow: no .NET binary for {install}; start aiflow once to download it");
        Assert.Equal($"2026-12-15T10:00:00+0300 адрес: {line}\n", File.ReadAllText(Log));
        Assert.Equal(line + "\n", _stderr.ToString());
    }

    [Fact]
    public void No_binary_and_no_wrapper_runs_nothing()
    {
        var install = Plugin(Path.Combine(Cache, "1.2.3"));

        Assert.Equal(1, Run("--cache", Cache, "service"));

        Assert.Empty(_children);
        Assert.StartsWith("2026-12-15T10:00:00+0300 автозапуск: aiflow: ", File.ReadAllText(Log), StringComparison.Ordinal);
        Assert.Contains(".NET", File.ReadAllText(Log), StringComparison.Ordinal);
        Assert.Contains(install, File.ReadAllText(Log), StringComparison.Ordinal);
    }

    [Fact]
    public void Path_of_the_child_is_the_claude_path_then_the_current_one_without_repeats()
    {
        Plugin(Path.Combine(Cache, "1.2.3"));
        Binary("1.2.3");
        _variables["PATH"] = "/b" + Path.PathSeparator + "/c";

        Run("--cache", Cache, "service");

        var sep = Path.PathSeparator;
        Assert.Equal($"/a{sep}/b{sep}/c", Assert.Single(_children).Env["PATH"]);
    }

    [Theory]
    [InlineData]
    [InlineData("--cache", "c")]
    [InlineData("--cache", "c", "url")]
    [InlineData("--cache", "c", "service", "extra")]
    [InlineData("--cache", "c", "start")]
    public void Wrong_arguments_print_the_usage(params string[] args)
    {
        Assert.Equal(2, Run(args));
        Assert.StartsWith("usage: aiflow desktop", _stderr.ToString(), StringComparison.Ordinal);
    }

    private int Run(params string[] args) => DesktopVerb.Run(args, _stderr, Seams);

    private static string Plugin(string dir, string name = "aiflow")
    {
        PyJson.Write(Path.Combine(dir, ".claude-plugin", "plugin.json"), new JsonObject { ["name"] = name });
        return dir;
    }

    private static string Wrapper(string install)
    {
        var wrapper = Path.Combine(install, "bin", "aiflow.cmd");
        Directory.CreateDirectory(Path.GetDirectoryName(wrapper)!);
        File.WriteAllText(wrapper, "@echo off");
        return wrapper;
    }

    private string Binary(string version)
    {
        var exe = Path.Combine(Home, "bin", version, "aiflow.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.WriteAllText(exe, string.Empty);
        return exe;
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone { get; } =
            TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(3), "test", "test");
    }
}
