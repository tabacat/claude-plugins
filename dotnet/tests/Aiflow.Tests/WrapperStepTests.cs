using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Testing;

namespace Aiflow.Tests;

/// <summary>
/// The launcher of the plugin (<c>bin/aiflow</c>, <c>bin/aiflow.cmd</c> on Windows) without an engine setting (the default
/// is <c>dotnet</c>) runs the published .NET build of this repository, and an agent step through it writes its report. Needs the build in
/// <c>dotnet/artifacts/aiflow</c> (<c>dotnet publish src/Aiflow -r &lt;rid&gt; -o artifacts/aiflow</c>): skipped without it,
/// failed without it when <c>AIFLOW_REQUIRE_DOTNET_BUILD=1</c> (CI).
/// </summary>
public sealed class WrapperStepTests : CliCase
{
    private static readonly string Artifact =
        Path.Combine(RepoPaths.Root, "dotnet", "artifacts", "aiflow", OperatingSystem.IsWindows() ? "aiflow.exe" : "aiflow");

    [SkippableFact]
    public void ReportThroughTheWrapperRunsTheDotnetBuild()
    {
        if (!File.Exists(Artifact))
        {
            Assert.False(Environment.GetEnvironmentVariable("AIFLOW_REQUIRE_DOTNET_BUILD") == "1", $"no .NET build {Artifact}");
            Skip.If(true, $"no .NET build {Artifact}");
        }

        Assert.Equal(0, Exec("git", ["init", "-q"]).Code);
        Add("a");

        var direct = Exec(Artifact, ["--version"]);
        var wrapped = Wrapper("--version");
        Assert.Equal(0, wrapped.Code);
        Assert.StartsWith("aiflow ", direct.Out);
        Assert.Equal(direct.Out, wrapped.Out);
        Assert.Equal(string.Empty, wrapped.Err); // no "no .NET build …, using Python"

        var report = Wrapper("report", "a", "--role", "planner", "--status", "started", "--summary", "s");
        Assert.True(report.Code == 0, report.Err);
        Assert.Equal("Отчёт записан: a planner started\n", report.Out.Replace("\r\n", "\n"));
        var rep = (JsonObject)PyJson.Read(Path.Combine(Store.Runs, "a", "report.json"))!;
        Assert.Equal(("planner", "started", "s"), (Py.Str(rep["role"]), Py.Str(rep["status"]), Py.Str(rep["summary"])));
    }

    private (int Code, string Out, string Err) Wrapper(params string[] args)
    {
        var bin = Path.Combine(RepoPaths.Root, "plugins", "aiflow", "bin");
        return OperatingSystem.IsWindows()
            ? Exec("cmd.exe", ["/d", "/c", Path.Combine(bin, "aiflow.cmd"), .. args])
            : Exec("sh", [Path.Combine(bin, "aiflow"), .. args]);
    }

    private (int Code, string Out, string Err) Exec(string program, string[] args)
    {
        var psi = new ProcessStartInfo(program)
        {
            WorkingDirectory = Root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            // aiflow writes UTF-8 whatever the console code page is
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }

        // no engine setting at all: the wrapper's default is the .NET build
        psi.Environment.Remove("AIFLOW_ENGINE");
        psi.Environment.Remove(BuildInfo.PluginRootVariable);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEnd();
        Assert.True(p.WaitForExit(TimeSpan.FromMinutes(1)), $"{program} hangs");
        return (p.ExitCode, stdout.Result, stderr);
    }
}
