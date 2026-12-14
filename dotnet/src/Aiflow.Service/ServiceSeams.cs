using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Queue.Dispatch;
using Aiflow.Tools;

namespace Aiflow.Service;

/// <summary>
/// An external event source of the service (an adapter of <c>aiflow_events</c>): it runs on its own thread with its
/// settings, the project roots, the submit function and the log. None is ported yet: <c>dotnet-hooks</c> adds them.
/// </summary>
public delegate void EventSource(JsonObject settings, Func<List<string>> roots, Func<JsonObject, JsonObject> submit,
    Action<string> log);

/// <summary>
/// What the aiflow service takes from outside: the clock, processes, the queue pass, the programs and the parts of the
/// operating system that are ported later (desktop notifications, the tray, autostart, the node client). The defaults
/// are the real ones, or no-ops for what is not ported; tests give fakes.
/// </summary>
public sealed record ServiceSeams
{
    /// <summary>The clock of the files, the pauses between passes and the waits.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary><c>time.sleep</c>.</summary>
    public Action<TimeSpan> Sleep { get; init; } = Thread.Sleep;

    /// <summary>
    /// <c>run_tick_now(store, wait=0)</c>: one queue pass of the project; throws <see cref="TickBusy"/> when another one
    /// runs and <see cref="TaskErrors"/> when single tasks failed. The executable composes the real one.
    /// </summary>
    public Func<Store, List<JsonObject>> Tick { get; init; } =
        _ => throw new InvalidOperationException("the queue pass is not given");

    /// <summary><c>Claude(root)</c> of the panel sessions.</summary>
    public Func<string, IClaude> Claude { get; init; } = Tools.Claude.Create;

    /// <summary>
    /// <c>recent_agents(root)</c>: the last answer of <c>claude agents</c> in this process (a queue pass reads it too), or
    /// null; the panel adopts it instead of asking again.
    /// </summary>
    public Func<string, (DateTimeOffset At, IReadOnlyDictionary<string, JsonObject> Sessions)?> RecentAgents { get; init; } =
        Tools.Claude.RecentAgents;

    /// <summary><c>GH(root)</c> of the repository address.</summary>
    public Func<string, IGh> Gh { get; init; } = GH.Create;

    /// <summary>
    /// Starts a shell command detached from this process (own session, the job left when allowed), its output appended
    /// to the log; → the pid.
    /// </summary>
    public Func<string, string, string, IDictionary<string, string>, int> Start { get; init; } = ServeProcesses.SpawnDetached;

    /// <summary><c>_kill(pid, tree)</c>: true when the process is gone.</summary>
    public Func<long, bool, bool> Kill { get; init; } = ServiceState.KillProcess;

    /// <summary>The running executable (<c>aiflow</c>): what <c>service --spawn</c> starts.</summary>
    public string? Executable { get; init; } = Environment.ProcessPath;

    /// <summary>The plugin root of this executable; null: none (a run from a build folder).</summary>
    public string? PluginRoot { get; init; } =
        BuildInfo.FindPluginRoot(Environment.GetEnvironmentVariable(BuildInfo.PluginRootVariable), AppContext.BaseDirectory);

    /// <summary>The lines of the service log (<c>print(…, flush=True)</c>).</summary>
    public TextWriter Log { get; init; } = Console.Out;

    /// <summary><c>show_toasts</c>: shows desktop notifications. No-op until <c>dotnet-service-app</c>.</summary>
    public Action<IReadOnlyList<ToastItem>> ShowToasts { get; init; } = _ => { };

    /// <summary><c>clear_toasts</c>: removes the shown notifications of a tag. No-op until <c>dotnet-service-app</c>.</summary>
    public Action<(string Tag, string Group)> ClearToasts { get; init; } = _ => { };

    /// <summary><c>protocol_registered</c>: <c>aiflow://</c> addresses open the service. False until <c>dotnet-service-app</c>.</summary>
    public Func<bool> AppLinks { get; init; } = () => false;

    /// <summary><c>_start_tray</c>: the tray icon of the panel port (0: no panel). False by default; the executable composes <see cref="Tray.Starter"/>.</summary>
    public Func<int, bool> StartTray { get; init; } = _ => false;

    /// <summary><c>heal_autostart</c>: the line to log, or empty. No-op until <c>dotnet-service-app</c>.</summary>
    public Func<string> HealAutostart { get; init; } = () => string.Empty;

    /// <summary><c>aiflow_node.record_pass</c> and <c>node.poke</c> after a pass. No-op until <c>dotnet-node</c>.</summary>
    public Action<string> RecordPass { get; init; } = _ => { };

    /// <summary>The event sources by type (<c>aiflow_events.adapters</c>). Empty until <c>dotnet-hooks</c>.</summary>
    public IReadOnlyDictionary<string, EventSource> Sources { get; init; } = new Dictionary<string, EventSource>();

    /// <summary><c>open_window</c>: opens the panel; → how. The browser of this machine by default.</summary>
    public Func<string, string> OpenWindow { get; init; } = ServiceState.OpenWindow;
}
