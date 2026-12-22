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
    public void InputThatTheProgramDoesNotReadCountsForTheTimeLimit()
    {
        string[] cmd = OperatingSystem.IsWindows() ? ["ping", "-n", "60", "127.0.0.1"] : ["sleep", "60"];
        var watch = Stopwatch.StartNew();
        Assert.Throws<RunTimeoutException>(() => ProcessRunner.RunTree(cmd, timeoutSeconds: 1, input: new string('x', 1_000_000)));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), watch.Elapsed.ToString());
    }

    [Fact]
    public void LargeInputAndOutputPassAtTheSameTime()
    {
        var text = string.Concat(Enumerable.Range(0, 50_000).Select(i => $"line {i}\n"));
        string[] echo = OperatingSystem.IsWindows() ? ["findstr", "^"] : ["cat"];
        var r = ProcessRunner.RunTree(echo, timeoutSeconds: 60, input: text);
        Assert.Equal(0, r.ExitCode);
        Assert.Equal(text, r.Stdout);
    }

    [Fact]
    public void ABackgroundChildThatHoldsTheOutputDoesNotHoldTheCall()
    {
        // the program ends at once, its child keeps the output open for about 40 s
        string[] cmd = OperatingSystem.IsWindows()
            ? ["cmd", "/c", "echo hi& start /b ping -n 40 127.0.0.1"]
            : ["sh", "-c", "echo hi; sleep 40 &"];
        var watch = Stopwatch.StartNew();
        var r = ProcessRunner.RunTree(cmd, timeoutSeconds: 120);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(25), watch.Elapsed.ToString());
        Assert.Equal(0, r.ExitCode);
        Assert.StartsWith("hi\n", r.Stdout, StringComparison.Ordinal);
        Assert.Equal("hi"u8.ToArray(), r.StdoutBytes!.Take(2));
    }

    [Fact]
    public void StaleShellDirectoryIsNotPassedToChildPrograms()
    {
        // a shell that started aiflow left its folder in PWD: a child program run in another folder must not get it
        var stale = Path.Combine(Path.GetTempPath(), "aiflow-stale-shell-folder");
        var (pwd, oldPwd) = (Environment.GetEnvironmentVariable("PWD"), Environment.GetEnvironmentVariable("OLDPWD"));
        Environment.SetEnvironmentVariable("PWD", stale);
        Environment.SetEnvironmentVariable("OLDPWD", stale);
        try
        {
            string[] env = OperatingSystem.IsWindows() ? ["cmd", "/c", "set"] : ["env"];
            var inherited = ProcessRunner.RunTree(env, cwd: Path.GetTempPath());
            Assert.DoesNotContain(stale, inherited.Stdout, StringComparison.Ordinal);
            var given = ProcessRunner.RunTree(env, env: new Dictionary<string, string>
            {
                ["PATH"] = Environment.GetEnvironmentVariable("PATH") ?? string.Empty,
                ["SystemRoot"] = Environment.GetEnvironmentVariable("SystemRoot") ?? string.Empty,
                ["PWD"] = stale,
            });
            Assert.DoesNotContain(stale, given.Stdout, StringComparison.Ordinal);
            Assert.Equal(stale, Environment.GetEnvironmentVariable("PWD")); // aiflow's own environment stays
        }
        finally
        {
            Environment.SetEnvironmentVariable("PWD", pwd);
            Environment.SetEnvironmentVariable("OLDPWD", oldPwd);
        }
    }

    [Fact]
    public void WhichSearchesTheGivenPath()
    {
        var tmp = Directory.CreateTempSubdirectory("aiflow-which-");
        try
        {
            var name = OperatingSystem.IsWindows() ? "aiflow-which-probe.cmd" : "aiflow-which-probe";
            var (first, second) = (tmp.CreateSubdirectory("first").FullName, tmp.CreateSubdirectory("second").FullName);
            foreach (var dir in new[] { first, second })
            {
                var file = Path.Combine(dir, name);
                File.WriteAllText(file, string.Empty);
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                }
            }

            var found = ProcessRunner.Which(name, string.Join(Path.PathSeparator, first, second));
            Assert.Equal(Path.Combine(first, name), found);
            Assert.Null(ProcessRunner.Which(name)); // not in the PATH of the process
            Assert.Null(ProcessRunner.Which(name, string.Empty));
            Assert.Null(ProcessRunner.Which(name, null));
        }
        finally
        {
            tmp.Delete(recursive: true);
        }
    }

    [Fact]
    public void WhichDoesNotFindAFileThatCannotRun()
    {
        if (OperatingSystem.IsWindows())
        {
            return; // Windows has no execute permission
        }

        var tmp = Directory.CreateTempSubdirectory("aiflow-which-");
        try
        {
            var file = Path.Combine(tmp.FullName, "aiflow-which-probe");
            File.WriteAllText(file, string.Empty);
            File.SetUnixFileMode(file, UnixFileMode.UserRead);
            Assert.Null(ProcessRunner.Which("aiflow-which-probe", tmp.FullName));
        }
        finally
        {
            tmp.Delete(recursive: true);
        }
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
