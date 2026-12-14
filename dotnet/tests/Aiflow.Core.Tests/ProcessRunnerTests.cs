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

    [Fact]
    public void ATimeoutKillsTheWholeProcessTree()
    {
        // a wrapper starts a child that keeps the output open: the time limit must kill both and return
        string[] wrapper = OperatingSystem.IsWindows() ? ["cmd", "/c", "ping -n 120 127.0.0.1"] : ["sh", "-c", "sleep 120; true"];
        var watch = Stopwatch.StartNew();
        Assert.Throws<RunTimeoutException>(() => ProcessRunner.RunTree(wrapper, timeoutSeconds: 2));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), watch.Elapsed.ToString());

        string[] echo = OperatingSystem.IsWindows() ? ["findstr", "^"] : ["cat"];
        var ok = ProcessRunner.RunTree(echo, input: "hello");
        Assert.Equal(0, ok.ExitCode);
        Assert.Equal("hello", ok.Stdout.Trim());
    }

    [Fact]
    public void AnExitedChildIsNotAlive()
    {
        // test_an_exited_child_is_not_alive of test_session.py: on POSIX an exited child stays a zombie until its
        // parent waits for it, and kill(pid, 0) still reaches it; on Windows the open handle keeps the exited process
        using var proc = Process.Start(new ProcessStartInfo("dotnet", "--version") { RedirectStandardOutput = true })!;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (ProcessInfo.PidAlive(proc.Id) && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(50);
        }

        Assert.False(ProcessInfo.PidAlive(proc.Id));
        proc.WaitForExit();
    }
}
