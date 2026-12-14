using System.Diagnostics;

namespace Aiflow.Core.Tests;

/// <summary><c>run_tree</c> and <c>run</c>: output, a missing program, the time limit.</summary>
public sealed class ProcessRunnerTests
{
    [Fact]
    public void RunGivesTheOutput()
    {
        var r = ProcessRunner.Run(["dotnet", "--version"]);
        Assert.Equal(0, r.ExitCode);
        Assert.Matches(@"^\d+\.\d+", r.Stdout);
        Assert.DoesNotContain("\r", r.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void AMissingProgramIsAnError()
    {
        Assert.Throws<FileNotFoundException>(() => ProcessRunner.RunTree(["aiflow-no-such-program-x"]));
        Assert.Throws<AiflowError>(() => ProcessRunner.Run(["aiflow-no-such-program-x"]));
    }

    [Fact]
    public void ATimeoutKillsTheProgram()
    {
        string[] cmd = OperatingSystem.IsWindows() ? ["ping", "-n", "30", "127.0.0.1"] : ["sleep", "30"];
        var watch = Stopwatch.StartNew();
        var e = Assert.Throws<RunTimeoutException>(() => ProcessRunner.RunTree(cmd, timeoutSeconds: 1));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), watch.Elapsed.ToString());
        Assert.Equal(1, e.Seconds);
        Assert.Throws<AiflowError>(() => ProcessRunner.Run(cmd, timeoutSeconds: 1));
    }
}
