using Aiflow.Core;
using Aiflow.Queue.Dispatch;
using Aiflow.Service;
using Aiflow.Service.Desktop;
using Aiflow.Tools;
using Aiflow.Tools.Sessions;

namespace Aiflow;

/// <summary>
/// What <see cref="Cli.Run"/> takes from outside: the repository, programs, the clock, the service, the terminal.
/// The defaults are the real ones; tests give fakes.
/// </summary>
public sealed record CliSeams
{
    /// <summary>
    /// The main folder of the repository of the current folder; throws <see cref="AiflowError"/> outside a repository.
    /// </summary>
    public Func<string> RepoRoot { get; init; } = () => ProcessRunner.RepoRoot();

    /// <summary>The main folder of the repository of a given folder (a hook knows only the folder of its session); throws outside a repository.</summary>
    public Func<string, string> RepoRootOf { get; init; } = dir => ProcessRunner.RepoRoot(dir);

    /// <summary>The current folder: relative file arguments and <c>aiflow reply</c> use it.</summary>
    public Func<string> CurrentDirectory { get; init; } = Directory.GetCurrentDirectory;

    /// <summary>How commands run programs.</summary>
    public RunProcess RunProcess { get; init; } = ProcessRunner.Default;

    /// <summary>The path of a program on PATH; throws <see cref="AiflowError"/> when there is none.</summary>
    public Func<string, string> Need { get; init; } = ProcessRunner.Need;

    /// <summary>The session CLIs of a project root; null: the real ones over <see cref="Hosted"/> (<see cref="ClisOf"/>).</summary>
    public Func<string, SessionClis>? Sessions { get; init; }

    /// <summary>GitHub for a project root; null: the <c>gh</c> program on PATH.</summary>
    public Func<string, IGh>? Gh { get; init; }

    /// <summary>What the session CLIs reach outside; null: the real ones.</summary>
    public HostedSeams? Hosted { get; init; }

    /// <summary>The background processes of a queue pass; null: the defaults of the Dispatcher.</summary>
    public DispatchSpawners? Spawners { get; init; }

    /// <summary>The session CLIs of the project <paramref name="root"/>.</summary>
    public SessionClis ClisOf(string root) => Sessions?.Invoke(root) ?? SessionClis.ForRoot(root, Hosted);

    /// <summary>The clock of the state files and the waits.</summary>
    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>The sleep of the waits.</summary>
    public Action<TimeSpan> Sleep { get; init; } = Thread.Sleep;

    /// <summary>How many seconds <c>aiflow enqueue</c> waits for the planner sessions.</summary>
    public double EnqueueWait { get; init; } = Commands.EnqueueCommand.WaitSeconds;

    /// <summary>How many seconds a command waits for a running queue pass before <see cref="TickBusy"/>.</summary>
    public double TickWait { get; init; } = 60;

    /// <summary>The aiflow service on this machine: the panel address and its actions.</summary>
    public ServiceClient Service { get; init; } = new();

    /// <summary>The panel links of <c>aiflow status</c>; null: those of the running service.</summary>
    public IPanelLinks? Links { get; init; }

    /// <summary>Starts the hub with the host arguments (<c>up --hub</c>); returns the exit code.</summary>
    public Func<string[], int> RunHub { get; init; } = _ => throw new InvalidOperationException("the hub is not available");

    /// <summary>The seams of the service of <c>run</c>, <c>up</c>, <c>down</c>, <c>ui</c>, <c>stop</c>; null: the real
    /// ones with the queue pass of <c>tick</c> and <see cref="Sessions"/>, <see cref="Gh"/>, <see cref="Time"/>.</summary>
    public Func<Commands.CliContext, ServiceSeams>? ServiceSeams { get; init; }

    /// <summary>The start at sign-in is on, for <c>aiflow projects</c>; null: the setting of this machine.</summary>
    public Func<bool>? AutostartEnabled { get; init; }

    /// <summary>
    /// Where the start of the service lives (the home, the user folders, the registry keys, the binary) for
    /// <c>aiflow app</c>, <c>up --autostart</c> and the composed service seams; null: the real places of this machine.
    /// </summary>
    public DesktopPlaces? Desktop { get; init; }

    /// <summary>What <c>aiflow desktop</c> takes from outside (the start of the child, the binary, the home).</summary>
    public DesktopVerbSeams DesktopVerb { get; init; } = new();

    /// <summary>
    /// Turns the start at sign-in on or off → where; null: <see cref="Service.Desktop.Autostart.Enable"/> with
    /// <see cref="Desktop"/>.
    /// </summary>
    public Func<bool, string>? SetAutostart { get; init; }

    /// <summary><c>aiflow update</c>: the check of the newest release (<see cref="AppUpdate.Check"/>).</summary>
    public Func<System.Text.Json.Nodes.JsonObject> CheckUpdate { get; init; } = AppUpdate.Check;

    /// <summary><c>aiflow update</c>: the update itself (<see cref="AppUpdate.Apply(Action{UpdateProgress})"/>); the caller exits after it.</summary>
    public Func<Action<UpdateProgress>, string> ApplyUpdate { get; init; } = report => AppUpdate.Apply(report, exitAfter: null);

    /// <summary>
    /// What the harnesses of <c>plugin update</c>, <c>mcp install</c> and <c>update --harness</c> take from outside
    /// (<see cref="Service.Harness.Harnesses"/>).
    /// </summary>
    public Service.Harness.HarnessEnv HarnessEnv { get; init; } = new();

    /// <summary>The width of the terminal of stdout; null when stdout is not a terminal.</summary>
    public Func<int?> TerminalColumns { get; init; } = ConsoleColumns;

    /// <summary>The path of a program on PATH, or null.</summary>
    public Func<string, string?> Which { get; init; } = ProcessRunner.Which;

    /// <summary>Stdin is a terminal, not a pipe or a file.</summary>
    public Func<bool> StdinIsTerminal { get; init; } = () => !Console.IsInputRedirected;

    /// <summary>A variable of the environment, or null.</summary>
    public Func<string, string?> Environment { get; init; } = System.Environment.GetEnvironmentVariable;

    /// <summary>
    /// An interactive program in this console (the argv, the folder, the whole environment); returns its exit code.
    /// <c>aiflow chat</c> runs the chat of the session with it.
    /// </summary>
    public Func<IReadOnlyList<string>, string, IReadOnlyDictionary<string, string>, int> Attach { get; init; } = RunInConsole;

    /// <summary>
    /// The command line that starts this aiflow (the apphost, or <c>dotnet aiflow.dll</c>); null when it is not known
    /// (a test host).
    /// </summary>
    public Func<IReadOnlyList<string>?> Command { get; init; } = AiflowProcess.Command;

    private static int RunInConsole(IReadOnlyList<string> argv, string cwd, IReadOnlyDictionary<string, string> env)
    {
        var info = new System.Diagnostics.ProcessStartInfo(argv[0]) { WorkingDirectory = cwd, UseShellExecute = false };
        foreach (var arg in argv.Skip(1))
        {
            info.ArgumentList.Add(arg);
        }

        info.Environment.Clear();
        foreach (var (key, value) in env)
        {
            info.Environment[key] = value;
        }

        using var process = System.Diagnostics.Process.Start(info)
            ?? throw new AiflowError(Lang.L($"не удалось запустить {argv[0]}", $"could not start {argv[0]}"));
        process.WaitForExit();
        return process.ExitCode;
    }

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
