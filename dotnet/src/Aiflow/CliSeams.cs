using Aiflow.Core;
using Aiflow.Queue.Dispatch;
using Aiflow.Service;
using Aiflow.Tools;

namespace Aiflow;

/// <summary>
/// What <see cref="Cli.Run"/> takes from outside: the repository, programs, the clock, the service, the terminal.
/// The defaults are the real ones; tests give fakes, as the Python tests patch <c>repo_root</c>, <c>Claude</c> and
/// <c>GH</c>.
/// </summary>
public sealed record CliSeams
{
    /// <summary><c>repo_root</c>: throws <see cref="AiflowError"/> outside a repository.</summary>
    public Func<string> RepoRoot { get; init; } = () => ProcessRunner.RepoRoot();

    /// <summary><c>Path.cwd()</c>: relative file arguments and <c>aiflow reply</c> use it.</summary>
    public Func<string> CurrentDirectory { get; init; } = Directory.GetCurrentDirectory;

    /// <summary>How commands run programs (<c>run</c>).</summary>
    public RunProcess RunProcess { get; init; } = ProcessRunner.Default;

    /// <summary><c>need</c>: the path of a program on PATH.</summary>
    public Func<string, string> Need { get; init; } = ProcessRunner.Need;

    /// <summary><c>Claude(root)</c>; null: the <c>claude</c> program on PATH.</summary>
    public Func<string, IClaude>? Claude { get; init; }

    /// <summary><c>GH(root)</c>; null: the <c>gh</c> program on PATH.</summary>
    public Func<string, IGh>? Gh { get; init; }

    /// <summary>The background processes of a queue pass; null: the real ones.</summary>
    public DispatchSpawners? Spawners { get; init; }

    /// <summary>The clock of the state files and the waits.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary><c>time.sleep</c> of the waits.</summary>
    public Action<TimeSpan> Sleep { get; init; } = Thread.Sleep;

    /// <summary><c>ENQUEUE_WAIT_SECONDS</c>: how long <c>aiflow enqueue</c> waits for the planner sessions.</summary>
    public double EnqueueWait { get; init; } = Commands.EnqueueCommand.WaitSeconds;

    /// <summary>How long a command waits for a running queue pass (<c>run_tick_now(wait=60)</c>) before <see cref="TickBusy"/>.</summary>
    public double TickWait { get; init; } = 60;

    /// <summary>The aiflow service on this machine: the panel address and its actions.</summary>
    public ServiceClient Service { get; init; } = new();

    /// <summary>The panel links of <c>aiflow status</c>; null: those of the running service.</summary>
    public IPanelLinks? Links { get; init; }

    /// <summary>Starts the hub with the host arguments (<c>up --hub</c>); returns the exit code.</summary>
    public Func<string[], int> RunHub { get; init; } = _ => throw new InvalidOperationException("the hub is not available");

    /// <summary>The seams of the service of <c>run</c>, <c>up</c>, <c>down</c>, <c>ui</c>, <c>stop</c>; null: the real
    /// ones with the queue pass of <c>tick</c> and <see cref="Claude"/>, <see cref="Gh"/>, <see cref="Time"/>.</summary>
    public Func<Commands.CliContext, ServiceSeams>? ServiceSeams { get; init; }

    /// <summary><c>autostart_enabled</c> of <c>aiflow projects</c>; null: the real setting of this machine.</summary>
    public Func<bool>? AutostartEnabled { get; init; }

    /// <summary>The width of the terminal of stdout; null when stdout is not a terminal.</summary>
    public Func<int?> TerminalColumns { get; init; } = ConsoleColumns;

    private static int? ConsoleColumns()
    {
        if (Console.IsOutputRedirected)
        {
            return null;
        }

        try
        {
            return Console.WindowWidth > 0 ? Console.WindowWidth : null;
        }
        catch (Exception e) when (e is IOException or PlatformNotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }
}
