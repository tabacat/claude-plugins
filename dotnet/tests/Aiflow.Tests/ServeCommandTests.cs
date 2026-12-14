using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Queue.Dispatch;
using Aiflow.Testing;

namespace Aiflow.Tests;

/// <summary>
/// <c>aiflow serve</c> (<c>test_session.Serve</c>): real processes of Python's <c>http.server</c> on real ports. Without
/// Python the tests are skipped (in CI they fail).
/// </summary>
public sealed class ServeCommandTests : CliCase
{
    public ServeCommandTests()
    {
        Add("live", new JsonObject { ["kind"] = "session" });
    }

    public override void Dispose()
    {
        ServeProcesses.Stop(Store, "live");
        base.Dispose();
    }

    /// <summary>The Python of the tests as separate arguments; skips the test without Python.</summary>
    private static IReadOnlyList<string> PythonParts()
    {
        Skip.If(TestPython.Command is null && !TestPython.Required, "no Python 3.10+");
        Assert.True(TestPython.Command is not null, TestPython.MissingInCi);
        return TestPython.Command!;
    }

    /// <summary>The Python of the tests, quoted for a command line.</summary>
    private static string Python() =>
        string.Join(' ', PythonParts().Select(p => p.Contains(' ', StringComparison.Ordinal) ? $"\"{p}\"" : p));

    private static string Server() => $"{Python()} -m http.server {{port}} --bind 127.0.0.1";

    private static int FreePort()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)socket.LocalEndPoint!).Port;
    }

    private JsonObject Entry(string name = "dev") => (JsonObject)ServeFile.Entries(Store, "live")[name]!;

    [SkippableFact]
    public void Start_list_and_stop()
    {
        var server = Server();
        var port = FreePort();

        var (code, output, _) = Run("serve", "live", "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--wait", "20", "--", server);

        Assert.Equal(0, code);
        Assert.StartsWith($"dev: http://localhost:{port}/ (pid ", output, StringComparison.Ordinal);
        Assert.Equal((long)port, Py.Int(Entry()["port"]));
        Assert.True(ServeProcesses.PortOpen(port));
        Assert.Equal($"dev: http://localhost:{port}/ работает\n", Run("serve", "live", "--list").Out);
        Assert.Equal("Остановлены: dev\n", Run("serve", "live", "--stop").Out);
        Thread.Sleep(500);
        Assert.False(ServeProcesses.PortOpen(port));
        Assert.False(File.Exists(ServeFile.ServePath(Store, "live")));
    }

    [Fact]
    public void Free_port_skips_a_busy_one()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            socket.Bind(new IPEndPoint(IPAddress.Loopback, ServeProcesses.PortFirst));
            socket.Listen();
        }
        catch (SocketException)
        {
            // something of this machine holds it already: it is busy all the same
        }

        Assert.NotEqual(ServeProcesses.PortFirst, ServeProcesses.FreePort(Store));
    }

    [SkippableFact]
    public void A_command_that_exits_reports_the_log_and_returns_1()
    {
        var python = Python();

        var (code, output, _) = Run("serve", "live", "--wait", "20", "--", $"{python} -c \"print('boom')\"");

        Assert.Equal(1, code);
        Assert.StartsWith("Процесс завершился, не открыв порт ", output, StringComparison.Ordinal);
        Assert.Contains("boom", output, StringComparison.Ordinal);
        Assert.Empty(ServeFile.Entries(Store, "live"));
    }

    [SkippableFact]
    public void Dev_server_setting_is_the_default_command()
    {
        SetConfig(new JsonObject { ["dev_server"] = Server() });

        Assert.Equal(0, Run("serve", "live", "--wait", "20").Code);
        Assert.Contains("http.server", Py.Str(Entry()["cmd"]), StringComparison.Ordinal);
    }

    [SkippableFact]
    public void The_command_after_the_separator_keeps_its_own_options()
    {
        var python = PythonParts();

        // the process prints its arguments and exits: the log shows what it got
        var (code, output, _) = Run(["serve", "live", "--name", "web", "--wait", "20", "--", .. python, "-c",
            "import sys; print(sys.argv[1:])", "--port", "{port}", "--host"]);

        Assert.Equal(1, code);
        Assert.Contains("serve-web.log", output, StringComparison.Ordinal);
        Assert.Matches(@"\['--port', '\d+', '--host'\]", output);
    }

    [SkippableFact]
    public void Start_twice_without_a_port_keeps_the_port_and_url()
    {
        var server = Server();

        Assert.Equal(0, Run("serve", "live", "--wait", "20", "--", server).Code);
        var first = Entry();
        Assert.Equal(0, Run("serve", "live", "--wait", "20", "--", server).Code);
        var second = Entry();

        Assert.Equal(Py.Int(first["port"]), Py.Int(second["port"]));
        Assert.Equal(Py.Str(first["url"]), Py.Str(second["url"]));
        Assert.NotEqual(Py.Int(first["pid"]), Py.Int(second["pid"]));
    }

    [Fact]
    public void A_finished_task_refuses_start_but_lists_and_stops()
    {
        Patch("live", new JsonObject { ["state"] = "merged" });

        var start = Run("serve", "live", "--", "npm run dev");

        Assert.Equal((1, "aiflow: задача live уже закончена\n"), (start.Code, start.Err));
        Assert.Equal("Процессов нет.\n", Run("serve", "live", "--list").Out);
        Assert.Equal("Остановлены: ничего\n", Run("serve", "live", "--stop").Out);
    }

    [Fact]
    public void Process_name_is_checked()
    {
        var (code, _, err) = Run("serve", "live", "--name", "Web Server", "--", "npm run dev");

        Assert.Equal((1, "aiflow: имя процесса 'web server': латиница, цифры, - и _\n"), (code, err));
    }
}
