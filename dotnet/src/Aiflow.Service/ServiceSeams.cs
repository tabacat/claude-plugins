using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Queue.Dispatch;
using Aiflow.Service.Desktop;
using Aiflow.Service.Node;
using Aiflow.Tools;
using Aiflow.Tools.Sessions;
using Microsoft.AspNetCore.Builder;

namespace Aiflow.Service;

/// <summary>
/// An external event source of the service (an adapter of <c>aiflow_events</c>): it runs on its own thread with its
/// settings, the project roots, the submit function and the log. The commands of the CLI fill them from
/// <see cref="EventAdapters.All"/>.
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

    /// <summary>The session CLIs of a project root (<see cref="SessionClis.ForRoot"/>): the sessions of the panel.</summary>
    public Func<string, SessionClis> Sessions { get; init; } = root => SessionClis.ForRoot(root);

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

    /// <summary>
    /// The full version of this app (<see cref="BuildInfo.Current"/>, <c>2.3.0-12.gabc1234</c> for a pre-release): an
    /// older service is replaced by this one.
    /// </summary>
    public string OwnVersion { get; init; } = BuildInfo.Current;

    /// <summary>The lines of the service log (<c>print(…, flush=True)</c>).</summary>
    public TextWriter Log { get; init; } = Console.Out;

    /// <summary>One line of the service log, after the time stamp.</summary>
    public void WriteLog(string line)
    {
        lock (Log)
        {
            Log.Write($"{Time.Iso(Clock)} {line}\n");
            Log.Flush();
        }
    }

    /// <summary>
    /// <c>show_toasts</c>: shows desktop notifications. No-op by default (tests show nothing); the executable composes
    /// <see cref="Notifier.Show"/>.
    /// </summary>
    public Action<IReadOnlyList<ToastItem>> ShowToasts { get; init; } = _ => { };

    /// <summary>
    /// <c>clear_toasts</c>: removes the shown notifications of a tag. No-op by default; the executable composes
    /// <see cref="Notifier.Clear"/>.
    /// </summary>
    public Action<(string Tag, string Group)> ClearToasts { get; init; } = _ => { };

    /// <summary>
    /// <c>protocol_registered</c>: <c>aiflow://</c> addresses open the service. False by default; the executable
    /// composes <see cref="PanelLinksProvider.ProtocolRegistered"/>.
    /// </summary>
    public Func<bool> AppLinks { get; init; } = () => false;

    /// <summary>
    /// The HTTP handler of the opencode usage request (<see cref="Limits.OpencodeUsage"/>); tests give a fake. It is
    /// asked only when an opencode key is stored.
    /// </summary>
    public Func<HttpMessageHandler> LimitsHttp { get; init; } = () => new HttpClientHandler();

    /// <summary>
    /// The Claude Code config folder whose <c>.credentials.json</c> the Claude usage request reads
    /// (<see cref="Limits.ClaudeUsage"/>): <c>CLAUDE_CONFIG_DIR</c> or <c>~/.claude</c>; tests give a temporary folder.
    /// </summary>
    public Func<string> ClaudeConfigDir { get; init; } = () => Limits.ClaudeUsage.ConfigDir(Environment.GetEnvironmentVariable);

    /// <summary>Starts the web server of a panel; throws when the port is busy or refused.</summary>
    public Action<WebApplication> StartPanel { get; init; } = app => app.StartAsync().GetAwaiter().GetResult();

    /// <summary>Stops the web server of a panel.</summary>
    public Action<WebApplication> StopPanel { get; init; } = app => app.StopAsync().GetAwaiter().GetResult();

    /// <summary><c>_start_tray</c>: the tray icon of the panel port (0: no panel). False by default; the executable composes <see cref="Tray.Starter"/>.</summary>
    public Func<int, bool> StartTray { get; init; } = _ => false;

    /// <summary>
    /// <c>heal_autostart</c>: the line to log, or empty. No-op by default; the executable composes
    /// <see cref="Autostart.Heal"/>.
    /// </summary>
    public Func<string> HealAutostart { get; init; } = () => string.Empty;

    /// <summary>
    /// <c>_spawn_wmi</c>: starts the service through WMI (Windows), outside the job object of the caller; false: not
    /// started that way. False by default; the executable composes <see cref="Autostart.SpawnWmi"/>.
    /// </summary>
    public Func<bool> SpawnWmi { get; init; } = () => false;

    /// <summary>
    /// <c>register_protocol(enable)</c>: writes or removes <c>aiflow://</c> in <c>HKCU</c>; true: something changed.
    /// No-op by default; the executable composes <see cref="AppProtocol.Register"/>.
    /// </summary>
    public Func<bool, bool> RegisterProtocol { get; init; } = _ => false;

    /// <summary>
    /// Writes the AppUserModelId of the notifications (sender name and icon) when it is missing or stale; true: it was
    /// written. No-op by default; the executable composes <see cref="ToastAppId.Register"/>.
    /// </summary>
    public Func<bool> RegisterToastApp { get; init; } = () => false;

    /// <summary>
    /// The traces of the old delivery removed at the start of the service (launchers, the old terminal command, entries
    /// that run something else than this executable). None by default; the executable composes
    /// <see cref="LegacyCleanup.Run"/>.
    /// </summary>
    public Func<List<string>> CleanLegacy { get; init; } = () => [];

    /// <summary><c>drop_old_shortcut</c>: removes the Start menu shortcut of aiflow before 0.2.91. No-op by default.</summary>
    public Func<bool> DropOldShortcut { get; init; } = () => false;

    /// <summary><c>app_installed</c>: the Start menu shortcut of the installed aiflow app, or null. None by default.</summary>
    public Func<string?> InstalledApp { get; init; } = () => null;

    /// <summary>
    /// <c>aiflow_node.record_pass</c> after a pass (the service pokes its node client after it). No-op by default; the
    /// executable sets <c>NodeFiles.RecordPass</c>.
    /// </summary>
    public Action<string> RecordPass { get; init; } = _ => { };

    /// <summary>
    /// <c>aiflow_node.start(wake)</c>: the node client of the service, started once after the event sources, poked after
    /// each pass and closed when the service stops. None by default (tests start no node threads); the executable
    /// composes <see cref="NodeClient.ForHost"/>.
    /// </summary>
    public Func<ServiceHost, INodeClient?> StartNode { get; init; } = _ => null;

    /// <summary>The event sources by type (<c>aiflow_events.adapters</c>). Empty by default: tests start no source.</summary>
    public IReadOnlyDictionary<string, EventSource> Sources { get; init; } = new Dictionary<string, EventSource>();

    /// <summary>
    /// The desktop shell of the panel installed with the app (<see cref="ServiceState.DesktopShell"/>), or null.
    /// </summary>
    public Func<string?> DesktopShell { get; init; } = () => ServiceState.DesktopShell();

    /// <summary>
    /// <c>open_window</c>: opens the panel; → how. The desktop shell when it is installed, else an app window of the
    /// browser of this machine by default; the executable composes the one that also tries the installed app.
    /// </summary>
    public Func<string, string> OpenWindow { get; init; } = url =>
        ServiceState.OpenWindow(url, () => null, Launcher.ShellOpen, desktop: () => ServiceState.DesktopShell(),
            aiflowExe: Environment.ProcessPath, signIn: ServiceState.SignInLink);

    /// <summary>Starts a terminal or another desktop program and does not wait (<c>subprocess.Popen</c> of the tabs).</summary>
    public Action<DesktopLaunch> Launch { get; init; } = Launcher.Start;

    /// <summary><c>os.startfile</c> / <c>open</c> / <c>xdg-open</c> of an address or a folder; false when it failed.</summary>
    public Func<string, bool> ShellOpen { get; init; } = Launcher.ShellOpen;

    /// <summary><c>shutil.which</c> of the tabs: <c>wt</c>, <c>claude</c>, the terminals of Linux.</summary>
    public Func<string, string?> Which { get; init; } = ProcessRunner.Which;

    /// <summary>The windows of the desktop (Windows only).</summary>
    public IWindowFocus Windows { get; init; } = WindowFocus.Instance;

    /// <summary>The operating system of the tabs: <c>windows</c>, <c>macos</c> or <c>linux</c>.</summary>
    public string Platform { get; init; } = Launcher.CurrentPlatform;

    /// <summary>Runs a wait for a window on a background thread; tests run it at once.</summary>
    public Action<Action> Background { get; init; } = Launcher.Background;

    /// <summary><c>opencode_exe</c>: the opencode program, or null.</summary>
    public Func<string?> OpencodeExe { get; init; } = () => Opencode.Exe();

    /// <summary><c>run</c> of the programs the panel waits for (<c>opencode models</c>).</summary>
    public RunProcess Run { get; init; } = ProcessRunner.Default;

    /// <summary>The app version for the panel: <c>{build, release_url, can_update, reason}</c> (<see cref="AppUpdate.Info"/>).</summary>
    public Func<JsonObject> VersionInfo { get; init; } = AppUpdate.Info;

    /// <summary>The newest app release: <c>{current, latest, update, latest_url}</c> (<see cref="AppUpdate.Check"/>).</summary>
    public Func<JsonObject> CheckUpdate { get; init; } = AppUpdate.Check;

    /// <summary>Downloads the newest release and restarts the app with it; → what was done (<see cref="AppUpdate.Apply"/>).</summary>
    public Func<string> ApplyUpdate { get; init; } = AppUpdate.Apply;

    /// <summary>What the harnesses of the panel take from outside: the plugin buttons and <c>update_plugin</c>.</summary>
    public Harness.HarnessEnv HarnessEnv { get; init; } = new();

    /// <summary><see cref="HarnessEnv"/> with opencode found as the panel finds it (<see cref="OpencodeExe"/>).</summary>
    public Harness.HarnessEnv PanelHarnessEnv => HarnessEnv with { OpencodeExe = OpencodeExe };

    /// <summary>
    /// <c>_node_view</c>: the link of this machine to the server for the settings form. "Not joined" by default, so
    /// tests read no node files; the executable sets <c>NodeCli.SettingsView</c>.
    /// </summary>
    public Func<JsonObject> NodeView { get; init; } = () => new JsonObject
    {
        ["origin"] = null,
        ["name"] = null,
        ["status"] = "not_joined",
        ["fingerprint"] = null,
        ["error"] = string.Empty,
    };

    /// <summary>
    /// <c>queue_or_apply</c> of the panel actions (<c>allow_paths</c>): puts a command into the queue and has it applied.
    /// Null: the command is written and the project is hurried (the loop of the service applies it); the executable
    /// gives the one of the CLI.
    /// </summary>
    public Action<Store, JsonObject>? QueueOrApply { get; init; }
}
