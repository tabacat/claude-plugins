using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Testing;

namespace Aiflow.Service.Tests;

/// <summary>One service per home: the guard, the pipe and what a second start does.</summary>
public sealed class ServiceInstanceTests : ServiceCase
{
    private readonly List<string> _opened = [];
    private ManualResetEventSlim? _slow;

    public ServiceInstanceTests()
    {
        AiflowJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["ui_port"] = 0 });
        Seams = Seams with
        {
            OpenWindow = url =>
            {
                _slow?.Wait(TimeSpan.FromSeconds(30)); // a window that starts through WMI
                lock (_opened)
                {
                    _opened.Add(url);
                }

                return "окно aiflow";
            },
        };
    }

    [Fact]
    public void Key_is_the_start_of_sha256_of_the_path_shared_with_the_shell()
    {
        // the same vector is in desktop/src/channel.test.ts
        Assert.Equal("d2005583265c2f72", ServiceInstance.Hash(@"c:\users\u\.aiflow"));
        Assert.Equal(ServiceInstance.Key(Home), ServiceInstance.Key(Home + Path.DirectorySeparatorChar));
        Assert.Equal($"aiflow-{ServiceInstance.Key(Home)}", ServiceInstance.PipeName(Home));
    }

    [Fact]
    public void An_abandoned_guard_is_taken()
    {
        var holder = new Thread(() => ServiceInstance.Acquire(Home, TimeSpan.Zero)); // ends without giving it back
        holder.Start();
        holder.Join();

        using var guard = ServiceInstance.Acquire(Home, TimeSpan.FromSeconds(1));

        Assert.NotNull(guard);
        guard.ReleaseMutex();
    }

    [Fact]
    public void A_second_service_of_the_home_ends_and_the_first_keeps_its_files()
    {
        var (first, serve) = StartHost();
        var lockFile = Path.Combine(Home, "service.lock");

        Assert.Equal(0, new ServiceHost(Seams).Serve());

        Assert.True(File.Exists(lockFile));
        Assert.True(File.Exists(Path.Combine(Home, "service.json")));
        Assert.Contains("служба aiflow уже работает", LogText.ToString(), StringComparison.Ordinal);
        Stop(first, serve);
    }

    [Fact]
    public void Pipe_answers_ping_show_and_a_broken_line()
    {
        var (host, serve) = StartHost();

        var ping = ServiceInstance.Ping(Home)!;
        var show = ServiceInstance.Send(Home, new JsonObject { ["cmd"] = "show", ["url"] = "http://127.0.0.1:1/#t" })!;
        var broken = (JsonObject)JsonNode.Parse(ServiceInstance.SendLine(Home, "not json")!)!;
        var unknown = ServiceInstance.Send(Home, new JsonObject { ["cmd"] = "dance" })!;
        var notHttp = ServiceInstance.Send(Home, new JsonObject { ["cmd"] = "show", ["url"] = "file:///c:/x" })!;

        Assert.Equal(Environment.ProcessId, JsonRead.Int(ping["pid"]));
        Assert.Equal("1.0.0", JsonRead.Str(ping["version"]));
        Assert.Equal(ServiceInstance.Session(), JsonRead.Int(ping["session"]));
        Assert.Equal(string.Empty, JsonRead.Str(ping["url"])); // the panel is off
        Assert.Equal("окно aiflow", JsonRead.Str(show["how"]));
        Assert.Equal(["http://127.0.0.1:1/#t"], _opened);
        Assert.False(ServiceInstance.Ok(broken));
        Assert.StartsWith("bad request", JsonRead.Str(broken["error"]), StringComparison.Ordinal);
        Assert.Equal("unknown command: dance", JsonRead.Str(unknown["error"]));
        Assert.False(ServiceInstance.Ok(notHttp));
        Assert.NotNull(ServiceInstance.Ping(Home)); // the server goes on
        Stop(host, serve);
    }

    [Fact]
    public void Panel_link_is_an_error_while_the_panel_is_off()
    {
        var (host, serve) = StartHost();

        var reply = ServiceInstance.Send(Home, new JsonObject { ["cmd"] = "panel_link" })!;

        Assert.False(ServiceInstance.Ok(reply));
        Assert.Equal("the panel is turned off", JsonRead.Str(reply["error"]));
        Stop(host, serve);
    }

    [Fact]
    public void Panel_link_is_a_sign_in_link_of_the_own_panel_only_and_is_not_logged()
    {
        FakeRunning(); // service.lock and service.json with the port 8765
        var host = new ServiceHost(Seams);
        string Ask(string? url) => JsonRead.Str(host.Answer(new JsonObject { ["cmd"] = "panel_link", ["url"] = url })["url"]);

        Assert.Matches(@"^http://127\.0\.0\.1:8765/signin\?code=[^#]+$", Ask(null));
        Assert.Matches(@"^http://127\.0\.0\.1:8765/signin\?code=[^#]+$", Ask("http://localhost:8765/"));
        Assert.Matches(@"^http://127\.0\.0\.1:8765/signin\?code=[^#]+#open=p/t$", Ask("http://127.0.0.1:8765/#open=p/t"));
        foreach (var other in new[]
                 {
                     "http://127.0.0.1:9100/", "http://127.0.0.1:8765/terminal/abc", "http://127.0.0.1:8765/?x=1", "https://hub.example/",
                     "http://hub.example:8765/", "http://127.0.0.1:8765/signin?code=1.a.b",
                 })
        {
            Assert.Equal(other, Ask(other));
        }

        Assert.NotEqual(Ask(null), Ask(null)); // each link is a new one
        Assert.DoesNotContain("signin", LogText.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Tokens_are_readable_by_the_owner_only()
    {
        var token = ServiceClient.PanelToken();
        var path = Path.Combine(Home, "panel.token");
        AssertOwnerOnly(path);

        // the file of an older version: the rights change, the token stays
        File.Delete(path);
        File.WriteAllText(path, token);
        ServiceClient.RestrictTokens();

        AssertOwnerOnly(path);
        Assert.Equal(token, ServiceClient.PanelToken());
    }

    private static void AssertOwnerOnly(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            return;
        }

        using var user = System.Security.Principal.WindowsIdentity.GetCurrent();
        var rules = new FileInfo(path).GetAccessControl().GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier));
        var rule = Assert.Single(rules.Cast<System.Security.AccessControl.AuthorizationRule>());
        Assert.Equal(user.User, rule.IdentityReference);
    }

    [Fact]
    public void Show_replies_before_a_slow_window_has_opened()
    {
        using var slow = new ManualResetEventSlim();
        _slow = slow;
        var (host, serve) = StartHost();
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var show = ServiceInstance.Send(Home, new JsonObject { ["cmd"] = "show", ["url"] = "http://127.0.0.1:1/" }, TimeSpan.FromSeconds(10));

        Assert.True(ServiceInstance.Ok(show));
        Assert.True(watch.Elapsed < ServiceHost.ShowWait + TimeSpan.FromSeconds(3));
        Assert.Equal("окно открывается", JsonRead.Str(show!["how"]));
        slow.Set();
        Assert.True(NodeServerStub.WaitFor(() =>
        {
            lock (_opened)
            {
                return _opened.Contains("http://127.0.0.1:1/");
            }
        }, TimeSpan.FromSeconds(10)));
        Stop(host, serve);
    }

    [Fact]
    public void Stop_of_the_pipe_ends_the_service_and_frees_the_guard()
    {
        var (_, serve) = StartHost();

        Assert.True(ServiceInstance.Ok(ServiceInstance.Send(Home, new JsonObject { ["cmd"] = "stop" })));

        Assert.True(serve.Join(TimeSpan.FromSeconds(20)));
        Assert.False(ServiceInstance.Held(Home));
    }

    [Fact]
    public void An_older_service_with_the_guard_gets_stop_and_is_replaced()
    {
        using var older = new FakeService(Home, version: "0.9.0");

        var (host, serve) = StartHost();

        Assert.Contains("stop", older.Commands);
        Assert.Empty(Killed);
        Stop(host, serve);
    }

    [Fact]
    public void An_older_service_of_2_0_is_killed_by_its_pid()
    {
        FakeRunning(version: "0.9.0", piped: false);

        var (host, serve) = StartHost();

        Assert.Equal([(Environment.ProcessId, false)], Killed);
        Stop(host, serve);
    }

    [Fact]
    public void A_service_of_2_0_of_the_same_version_keeps_running()
    {
        FakeRunning(piped: false);

        Assert.Equal(0, new ServiceHost(Seams).Serve());

        Assert.Empty(Killed);
        Assert.False(ServiceInstance.Held(Home)); // the guard is given back
    }

    // a service of this home on a thread of its own, once its pipe answers ping with its own version
    private (ServiceHost Host, Thread Serve) StartHost()
    {
        var host = new ServiceHost(Seams);
        var serve = new Thread(() => host.Serve()) { IsBackground = true };
        serve.Start();
        Assert.True(NodeServerStub.WaitFor(
            () => JsonRead.Str(ServiceInstance.Ping(Home, TimeSpan.FromSeconds(1))?["version"]) == "1.0.0"
                && File.Exists(Path.Combine(Home, "service.json")),
            TimeSpan.FromSeconds(30)));
        return (host, serve);
    }

    private static void Stop(ServiceHost host, Thread serve)
    {
        host.RequestStop();
        Assert.True(serve.Join(TimeSpan.FromSeconds(20)));
    }
}
