using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Tests;

/// <summary>
/// The service as a real process: <c>aiflow up</c> through the launcher of the plugin with <c>AIFLOW_ENGINE=dotnet</c>
/// starts the published .NET build detached, <c>aiflow projects</c> sees it and <c>aiflow down</c> stops it. Needs the
/// build in <c>dotnet/artifacts/aiflow</c>: skipped without it, failed without it when
/// <c>AIFLOW_REQUIRE_DOTNET_BUILD=1</c> (CI).
/// </summary>
public sealed class ServiceProcessTests : CliCase
{
    private static readonly string Artifact =
        Path.Combine(RepoPaths.Root, "dotnet", "artifacts", "aiflow", OperatingSystem.IsWindows() ? "aiflow.exe" : "aiflow");

    [SkippableFact]
    public void Up_starts_the_service_process_and_down_stops_it()
    {
        if (!File.Exists(Artifact))
        {
            Assert.False(Environment.GetEnvironmentVariable("AIFLOW_REQUIRE_DOTNET_BUILD") == "1", $"no .NET build {Artifact}");
            Skip.If(true, $"no .NET build {Artifact}");
        }

        Assert.Equal(0, Exec("git", ["init", "-q"]).Code); // the root of a project is the root of its repository
        var port = FreePort();
        // "engine": "python" in the config keeps `up` from starting the service through WMI (Windows): that process has
        // no environment, so it would not see this test's AIFLOW_HOME; the engine of the commands is the variable
        PyJson.Write(Path.Combine(Env.AiflowHome, "config.json"), new JsonObject { ["ui_port"] = port, ["engine"] = "python" });
        var lockFile = Path.Combine(Env.AiflowHome, "service.lock");
        var infoFile = Path.Combine(Env.AiflowHome, "service.json");
        try
        {
            var up = Wrapper("up");
            Assert.True(up.Code == 0, up.Err);
            Assert.Contains($"Проект {Path.GetFileName(Root)} добавлен в службу.", up.Out, StringComparison.Ordinal);

            var held = (JsonObject)PyJson.Read(lockFile)!;
            var info = (JsonObject)PyJson.Read(infoFile)!;
            var pid = Py.Int(info["pid"]);
            Assert.NotNull(pid);
            Assert.NotEqual(Environment.ProcessId, pid);
            Assert.Equal(pid, Py.Int(held["pid"]));
            Assert.Equal(port, Py.Int(info["port"]));
            Assert.True(ProcessInfo.PidAlive(pid!.Value));

            var projects = Wrapper("projects");
            Assert.True(projects.Code == 0, projects.Err);
            Assert.Contains($"pid {pid}", projects.Out, StringComparison.Ordinal);
            Assert.True(projects.Out.Contains(PyPath.Pure(Root), StringComparison.Ordinal), projects.Out);

            var down = Wrapper("down");
            Assert.True(down.Code == 0, down.Err);
            Assert.False(File.Exists(lockFile));
            Assert.False(File.Exists(infoFile));
        }
        finally
        {
            // the service must not outlive the test, whatever failed
            if (PyJson.Read(infoFile) is JsonObject left && Py.Int(left["pid"]) is long alive and > 0)
            {
                try
                {
                    using var p = Process.GetProcessById((int)alive);
                    p.Kill(entireProcessTree: true);
                    p.WaitForExit(TimeSpan.FromSeconds(10));
                }
                catch (ArgumentException)
                {
                }
                catch (InvalidOperationException)
                {
                }
            }
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private (int Code, string Out, string Err) Wrapper(params string[] args)
    {
        var bin = Path.Combine(RepoPaths.Root, "plugins", "aiflow", "bin");
        return OperatingSystem.IsWindows()
            ? Exec("cmd.exe", ["/d", "/c", Path.Combine(bin, "aiflow.cmd"), .. args])
            : Exec("sh", [Path.Combine(bin, "aiflow"), .. args]);
    }

    // the detached service inherits the pipes of `up`: their end never comes while it runs, so both are read in the
    // background and only the exit of the command is waited for
    private (int Code, string Out, string Err) Exec(string program, string[] args)
    {
        var psi = new ProcessStartInfo(program)
        {
            WorkingDirectory = Root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        psi.Environment["AIFLOW_ENGINE"] = "dotnet";
        psi.Environment.Remove(BuildInfo.PluginRootVariable);
        using var p = new Process { StartInfo = psi };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        p.OutputDataReceived += (_, e) => Append(stdout, e.Data);
        p.ErrorDataReceived += (_, e) => Append(stderr, e.Data);
        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        Assert.True(p.WaitForExit(TimeSpan.FromMinutes(1)), $"{program} {string.Join(' ', args)} hangs");
        Thread.Sleep(200); // the last lines of the readers
        lock (stdout)
        {
            lock (stderr)
            {
                return (p.ExitCode, stdout.ToString(), stderr.ToString());
            }
        }
    }

    private static void Append(StringBuilder to, string? line)
    {
        if (line is not null)
        {
            lock (to)
            {
                to.Append(line).Append('\n');
            }
        }
    }
}
