using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Aiflow.Queue.Dispatch;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>
/// <c>Serve</c> of <c>test_session.py</c>: the processes of <c>aiflow serve</c> that the pass keeps. The process is
/// started by <see cref="ServeProcesses.Spawn"/> and written to serve.json by the test (the command
/// <c>aiflow serve</c> is <c>dotnet-service</c>'s); the server is <see cref="FakeServer"/>.
/// </summary>
public sealed class ServeTests : ProjectCase
{
    private const string Tid = "live";

    public ServeTests() => Add(Tid, new JsonObject { ["kind"] = "session" });

    public override void Dispose()
    {
        ServeProcesses.Stop(Store, Tid); // no process stays behind a test
        base.Dispose();
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private static bool WaitPort(int port, bool open, double seconds = 20)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (ServeProcesses.PortOpen(port) != open)
        {
            if (DateTime.UtcNow > deadline)
            {
                return false;
            }

            Thread.Sleep(100);
        }

        return true;
    }

    private string ServePath => ServeFile.ServePath(Store, Tid);

    private JsonObject Entry(string cmd, int port, int pid, string cwd, string? at = null, int restarts = 0) => new()
    {
        ["name"] = "dev",
        ["command"] = cmd,
        ["cmd"] = cmd,
        ["cwd"] = cwd,
        ["port"] = port,
        ["url"] = $"http://localhost:{port}/",
        ["pid"] = pid,
        ["at"] = at ?? Time.Iso(),
        ["status"] = "running",
        ["log"] = Path.Combine(Store.Runs, Tid, "serve-dev.log"),
        ["restarts"] = restarts,
    };

    private void Write(JsonObject entry) => AiflowJson.Write(ServePath, new JsonObject { ["dev"] = entry.DeepClone() });

    /// <summary>A server on a free port, started and recorded as <c>start</c> does it.</summary>
    private (int Port, int Pid) StartServer()
    {
        var port = FreePort();
        var cmd = FakeServer.Listen(port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var entry = Entry(cmd, port, 0, Project.Root);
        var pid = ServeProcesses.Spawn(cmd, Project.Root, port, JsonRead.Str(entry["log"]));
        entry["pid"] = pid;
        Write(entry);
        Assert.True(WaitPort(port, open: true), "the server did not open its port");
        return (port, pid);
    }

    private JsonObject Recorded() => (JsonObject)ServeFile.Entries(Store, Tid)["dev"]!;

    [Fact]
    public void TheServiceRestartsADeadProcessAndStopsAllAtTheEnd()
    {
        var (port, pid) = StartServer();
        ServeProcesses.Kill(pid);
        Assert.True(WaitPort(port, open: false, 10));
        Assert.DoesNotContain("serve", Kinds(Tick())); // just started: no restart sooner than in 2 minutes
        var old = Recorded();
        old["at"] = Ago(3);
        Write(old);
        var events = Tick();
        Assert.Contains(events, e => JsonRead.Str(e["text"]).Contains("перезапущен", StringComparison.Ordinal));
        Assert.Equal(1, JsonRead.Int(Recorded()["restarts"]));
        Assert.NotEqual(pid, JsonRead.Int(Recorded()["pid"]));
        Patch(Tid, new JsonObject { ["state"] = "cancelled" });
        Tick();
        Assert.Empty(ServeFile.Entries(Store, Tid));
        Assert.True(WaitPort(port, open: false, 10));
    }

    [Fact]
    public void WithoutSetsidAProcessIsNotStarted()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // Windows has no setsid: the processes start in another way
        }

        var path = Environment.GetEnvironmentVariable("PATH");
        Environment.SetEnvironmentVariable("PATH", Project.Root); // a folder without setsid
        try
        {
            var e = Assert.Throws<IOException>(() =>
                ServeProcesses.Spawn("sleep 30", Project.Root, FreePort(), Path.Combine(Project.Root, "serve.log")));
            Assert.Equal("setsid is not found: cannot start the process in its own session", e.Message);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", path);
        }
    }

    [Fact]
    public void StopEndsTheProcessesAndDropsTheFile()
    {
        // the serve half of test_cancel_stops_the_processes: cancel_tasks → the task that ports `aiflow cancel`
        var (port, _) = StartServer();
        Assert.Equal(["dev"], ServeProcesses.Stop(Store, Tid));
        Assert.True(WaitPort(port, open: false, 10));
        Assert.False(File.Exists(ServePath));
        Assert.Empty(ServeProcesses.Stop(Store, Tid)); // nothing left
    }

    [Fact]
    public void ADeadProcessThatKeepsExitingIsReportedAndNotRestarted()
    {
        Write(Entry("sleep", FreePort(), 0, Project.Root, Ago(10), restarts: ServeProcesses.RestartsMax));
        var events = ServeProcesses.Check(Store, Tid, finished: false);
        var (kind, text) = Assert.Single(events);
        Assert.Equal("error", kind);
        Assert.Equal($"{Tid}: процесс dev падает раз за разом — больше не перезапускаю. Журнал: "
            + Path.Combine(Store.Runs, Tid, "serve-dev.log"), text);
        Assert.Equal("failed", JsonRead.Str(Recorded()["status"]));
        Assert.Empty(ServeProcesses.Check(Store, Tid, finished: false)); // a failed one is left alone
    }

    [Fact]
    public void ADeadProcessWhoseFolderIsGoneIsNotRestarted()
    {
        var gone = Path.Combine(Project.Root, "gone");
        Write(Entry("sleep", FreePort(), 0, gone, Ago(10)));
        var (kind, text) = Assert.Single(ServeProcesses.Check(Store, Tid, finished: false));
        Assert.Equal("error", kind);
        Assert.Equal($"{Tid}: процесс dev остановился, а его папки {gone} уже нет — не перезапускаю", text);
        Assert.Equal("failed", JsonRead.Str(Recorded()["status"]));
    }

    [Fact]
    public void AProcessThatWorkedLongStartsCountingAgain()
    {
        // it worked for more than 30 minutes: the old failures do not count, so it is restarted, not failed
        var gone = Path.Combine(Project.Root, "gone");
        Write(Entry("sleep", FreePort(), 0, gone, Ago(40), restarts: ServeProcesses.RestartsMax));
        var (_, text) = Assert.Single(ServeProcesses.Check(Store, Tid, finished: false));
        Assert.Contains("уже нет", text, StringComparison.Ordinal); // it passed the count and met the next check
        Assert.Equal(0, JsonRead.Int(Recorded()["restarts"]));
    }

    [Fact]
    public void ATaskThatIsFinishedGetsItsProcessesStopped()
    {
        Write(Entry("sleep", FreePort(), 0, Project.Root, Ago(10)));
        var (kind, text) = Assert.Single(ServeProcesses.Check(Store, Tid, finished: true));
        Assert.Equal("serve", kind);
        Assert.Equal($"{Tid}: задача закончена — остановлены dev", text);
        Assert.False(File.Exists(ServePath));
        Assert.Empty(ServeProcesses.Check(Store, Tid, finished: true)); // no file, no event
    }

    [Fact]
    public void LogTailKeepsTheLastLines()
    {
        var log = Path.Combine(Project.Root, "x.log");
        File.WriteAllText(log, "a\nb\r\nc\nd\n");
        Assert.Equal("c\nd", ServeProcesses.LogTail(log, 2));
        Assert.Equal("a\nb\nc\nd", ServeProcesses.LogTail(log));
        Assert.Equal(string.Empty, ServeProcesses.LogTail(Path.Combine(Project.Root, "none.log")));
    }

    [Fact]
    public void DescendsFromFollowsTheParentsUpToTwelveSteps()
    {
        var parents = new Dictionary<int, int> { [5] = 4, [4] = 3, [3] = 2, [2] = 1 };
        Assert.True(ServeProcesses.DescendsFrom(5, 1, parents));
        Assert.False(ServeProcesses.DescendsFrom(5, 9, parents));
        Assert.False(ServeProcesses.DescendsFrom(1, 1, parents));
    }
}
