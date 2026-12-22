using System.Collections.Concurrent;
using Aiflow.Tools.Sessions;

namespace Aiflow.Tools.Tests;

/// <summary>Detached processes with real programs: their lines and their ends come to the starter.</summary>
public sealed class DetachedProcessTests
{
    private sealed class Heard
    {
        public ConcurrentQueue<string> Lines { get; } = new();

        public TaskCompletionSource<(long Pid, int Code)> End { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ProcessWatch Watch => new(Lines.Enqueue, (pid, code) => End.TrySetResult((pid, code)));
    }

    // writes a line, waits a second, writes a line to stderr and ends with the code
    private static string[] Script(string name, int code) => OperatingSystem.IsWindows()
        ? ["cmd.exe", "/d", "/c", $"echo {name}-out& ping -n 2 127.0.0.1 >nul& echo {name}-err>&2& exit {code}"]
        : ["/bin/sh", "-c", $"echo {name}-out; sleep 1; echo {name}-err >&2; exit {code}"];

    [Fact]
    public async Task Processes_that_run_at_the_same_time_all_start_and_tell_their_end()
    {
        var heard = Enumerable.Range(0, 3).Select(_ => new Heard()).ToList();

        var pids = heard.Select((h, i) => DetachedProcess.Start(Script($"p{i}", 10 + i), Path.GetTempPath(), h.Watch)).ToList();

        Assert.All(pids, p => Assert.True(DetachedProcess.Watches(Assert.NotNull(p)))); // the first still runs
        for (var i = 0; i < heard.Count; i++)
        {
            Assert.Equal((pids[i]!.Value, 10 + i), await heard[i].End.Task.WaitAsync(TimeSpan.FromSeconds(30)));
            Assert.Equal([$"p{i}-err", $"p{i}-out"], heard[i].Lines.Select(l => l.Trim()).Order(StringComparer.Ordinal));
        }

        Assert.True(SpinWait.SpinUntil(() => pids.All(p => !DetachedProcess.Watches(p!.Value)), TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void A_program_that_is_not_there_does_not_start_and_says_why()
    {
        var heard = new Heard();

        Assert.Null(DetachedProcess.Start([Path.Combine(Path.GetTempPath(), "no-such-program.exe")], Path.GetTempPath(), heard.Watch));

        Assert.NotEmpty(Assert.Single(heard.Lines));
        Assert.False(heard.End.Task.IsCompleted);
    }
}
