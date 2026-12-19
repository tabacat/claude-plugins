using Aiflow.Core;
using Aiflow.Service.Desktop;

namespace Aiflow.Service.Tests;

/// <summary>
/// <c>aiflow desktop</c>: what it runs and where the output goes. The child is never started: the seam records it.
/// </summary>
public sealed class DesktopVerbTests : IDisposable
{
    private const string Address = "aiflow://open?id=a&project=b";
    private readonly string _tmp = Directory.CreateTempSubdirectory("aiflow-desktop-").FullName;
    private readonly List<DesktopChild> _children = [];
    private readonly Dictionary<string, string> _variables = [];
    private readonly StringWriter _stderr = new();

    private string Home => Path.Combine(_tmp, "home");

    private string Exe => Path.Combine(_tmp, "app", "current", "aiflow.exe");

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
        Exe = () => Exe,
        Clock = new FixedClock(new DateTimeOffset(2026, 12, 15, 7, 0, 0, TimeSpan.Zero)),
        ShowRunning = home =>
        {
            _showAsked.Add(home);
            return _running;
        },
        AllowForeground = () => _steps.Add("grant"),
    };

    private readonly List<string> _steps = [];

    [Fact]
    public void Url_lets_any_process_take_the_foreground_before_it_starts_the_child()
    {
        var seams = Seams with
        {
            Spawn = child =>
            {
                _steps.Add("spawn");
                return 0;
            },
        };

        DesktopVerb.Run(["url", Address], _stderr, seams);
        Assert.Equal(["grant", "spawn"], _steps);

        _steps.Clear();
        DesktopVerb.Run(["service"], _stderr, seams);
        DesktopVerb.Run(["mcp"], _stderr, seams);
        Assert.Equal(["spawn", "spawn"], _steps); // only a click passes the foreground on
    }

    private readonly List<string> _showAsked = [];
    private bool _running;

    [Fact]
    public void Open_with_the_service_running_asks_it_and_starts_no_child()
    {
        _running = true;

        Assert.Equal(0, Run("open"));

        Assert.Empty(_children);
        Assert.Equal([Home], _showAsked);
        Assert.Contains($"ярлык: {Exe} {BuildInfo.Current}\n", File.ReadAllText(Log), StringComparison.Ordinal);
    }

    [Fact]
    public void Url_keeps_its_child_with_the_service_running()
    {
        _running = true;

        Run("url", Address);

        Assert.Single(_children); // the child passes the address to the service: a button runs in it, not only a window
        Assert.Empty(_showAsked);
    }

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
    public void Url_runs_this_binary_and_logs_the_line()
    {
        var code = Run("url", Address);

        Assert.Equal(7, code);
        var child = Assert.Single(_children);
        Assert.Equal([Exe, "url", Address], child.Args);
        Assert.Equal(Home, child.Cwd);
        Assert.Equal(Log, child.LogPath);
        Assert.Equal($"2026-12-15T10:00:00+0300 адрес: {Exe} {BuildInfo.Current}\n", File.ReadAllText(Log));
    }

    [Fact]
    public void Service_and_open_run_in_the_background_with_the_log()
    {
        Run("service");
        Run("open");

        Assert.Equal([Exe, "service"], _children[0].Args);
        Assert.Equal([Exe, "up", "--open"], _children[1].Args);
        Assert.All(_children, c => Assert.Equal(Log, c.LogPath));
        Assert.Contains($"ярлык: {Exe} {BuildInfo.Current}\n", File.ReadAllText(Log), StringComparison.Ordinal);
    }

    [Fact]
    public void Open_logs_while_the_running_service_holds_the_log()
    {
        Directory.CreateDirectory(Home);
        // the running service: its output goes to service.log through a writer that stays open
        using (var service = new FileStream(Log, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
        {
            Assert.Equal(7, Run("open"));
        }

        Assert.Equal([Exe, "up", "--open"], Assert.Single(_children).Args);
        Assert.Contains($"ярлык: {Exe} {BuildInfo.Current}\n", File.ReadAllText(Log), StringComparison.Ordinal);
    }

    [Fact]
    public void Mcp_shares_the_console_and_names_the_binary_on_stderr()
    {
        Run("mcp");

        Assert.Equal([Exe, "mcp"], Assert.Single(_children).Args);
        Assert.Null(_children[0].LogPath);
        Assert.False(File.Exists(Log));
        Assert.Contains($"aiflow mcp: {Exe} {BuildInfo.Current}\n", _stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Without_the_executable_nothing_runs()
    {
        Assert.Equal(1, DesktopVerb.Run(["service"], _stderr, Seams with { Exe = () => null }));

        Assert.Empty(_children);
        Assert.Equal("aiflow: the aiflow executable is not found\n", _stderr.ToString());
    }

    [Fact]
    public void Path_of_the_child_is_the_claude_path_then_the_current_one_without_repeats()
    {
        _variables["PATH"] = "/b" + Path.PathSeparator + "/c";

        Run("service");

        var sep = Path.PathSeparator;
        Assert.Equal($"/a{sep}/b{sep}/c", Assert.Single(_children).Env["PATH"]);
    }

    [Theory]
    [InlineData]
    [InlineData("url")]
    [InlineData("service", "extra")]
    [InlineData("start")]
    [InlineData("cli", "status")]
    [InlineData("--cache", "c", "service")]
    public void Wrong_arguments_print_the_usage(params string[] args)
    {
        Assert.Equal(2, Run(args));
        Assert.StartsWith("usage: aiflow desktop {service|open|url <address>|mcp}", _stderr.ToString(), StringComparison.Ordinal);
        Assert.Empty(_children);
    }

    private int Run(params string[] args) => DesktopVerb.Run(args, _stderr, Seams);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone { get; } =
            TimeZoneInfo.CreateCustomTimeZone("test", TimeSpan.FromHours(3), "test", "test");
    }
}
