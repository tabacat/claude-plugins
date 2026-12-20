using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Queue.Dispatch;
using Aiflow.Service;
using Aiflow.Service.Desktop;
using Aiflow.Testing;
using Aiflow.View;

namespace Aiflow.Tests;

/// <summary>The real-tool guard is on before the first test of this assembly.</summary>
internal static class Guard
{
#pragma warning disable CA2255 // a test assembly sets the process-wide guard once
    [ModuleInitializer]
    internal static void Install() => ToolGuard.Install();
#pragma warning restore CA2255
}

/// <summary>No running service: the panel state of a test reads nothing of this machine.</summary>
public sealed class NoPanel : IPanelLinks
{
    public static readonly NoPanel Instance = new();

    public string PanelUrl() => string.Empty;

    public bool ProtocolRegistered() => false;
}

/// <summary>
/// The panel of the service over HTTP: records every request and the actions; answers <c>{"ok": true}</c>, and
/// <c>/api/notify</c> with <see cref="NotifyStatus"/> and <see cref="NotifyAnswer"/>.
/// </summary>
public sealed class FakePanel : HttpMessageHandler
{
    /// <summary>The actions in order: name and project key.</summary>
    public List<(string Action, string Project)> Actions { get; } = [];

    /// <summary>Every request: its path, its token header, its content type and its body.</summary>
    public List<(string Path, string? Token, string? ContentType, JsonObject Body)> Requests { get; } = [];

    /// <summary>Runs on each action, e.g. to start the sessions the pass would start.</summary>
    public Action? OnAction { get; set; }

    /// <summary>The status of the answers to <c>/api/notify</c>.</summary>
    public HttpStatusCode NotifyStatus { get; set; } = HttpStatusCode.OK;

    /// <summary>The body of the answers to <c>/api/notify</c>.</summary>
    public string NotifyAnswer { get; set; } = "{\"ok\": true}";

    /// <summary>The panel does not answer: every request fails as a refused connection.</summary>
    public bool Down { get; set; }

    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Down)
        {
            throw new HttpRequestException("connection refused");
        }

        var body = PyJson.Parse(request.Content!.ReadAsStringAsync(cancellationToken).GetAwaiter().GetResult()) as JsonObject ?? [];
        var path = request.RequestUri!.AbsolutePath;
        Requests.Add((path, request.Headers.TryGetValues("X-Aiflow-Token", out var tokens) ? tokens.Single() : null,
            request.Content.Headers.ContentType?.MediaType, body));
        if (path == "/api/notify")
        {
            return new HttpResponseMessage(NotifyStatus) { Content = new StringContent(NotifyAnswer, Encoding.UTF8, "application/json") };
        }

        Actions.Add((Py.Str(body["action"]), Py.Str(body["project"])));
        OnAction?.Invoke();
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"ok\": true}", Encoding.UTF8, "application/json") };
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(Send(request, cancellationToken));
}

/// <summary>
/// A run of <c>aiflow</c> through <see cref="Cli.Run"/> in a temporary project, as <c>ProjectCase</c> of the Python
/// tests: Russian texts, a temporary aiflow home, <see cref="FakeClaude"/> and <see cref="FakeGh"/> in place of claude
/// and gh, the background processes and the panel recorded, a help width of 80 columns. The old environment comes back
/// on dispose.
/// </summary>
[Collection(ProcessStateCollection.Name)]
public abstract class CliCase : IDisposable
{
    /// <summary>The panel address of the tests with a running service.</summary>
    public const string Base = "http://127.0.0.1:8765/";

    private static readonly string[] Names = ["AIFLOW_LANG", "COLUMNS", "CLAUDE_CODE_SESSION_ID"];
    private static readonly HashSet<string> Normalized = ["depends_on", "kind", "complexity"];
    private readonly Dictionary<string, string?> _old = [];

    protected CliCase(string lang = "ru")
    {
        foreach (var name in Names)
        {
            _old[name] = Environment.GetEnvironmentVariable(name);
        }

        Environment.SetEnvironmentVariable("AIFLOW_LANG", lang);
        Environment.SetEnvironmentVariable("COLUMNS", "80");
        Environment.SetEnvironmentVariable("CLAUDE_CODE_SESSION_ID", null);
        Lang.Forget();
        Env = new TempEnv();
        Project = new TempProject();
        RepoRoot = () => Project.Root;
        Desktop = new DesktopPlaces
        {
            Platform = "linux",
            Home = () => Env.AiflowHome,
            UserHome = Path.Combine(Project.Tmp, "user"),
            Run = (cmd, _, _, _) => throw new InvalidOperationException("no program runs in the CLI tests: " + cmd[0]),
            Which = _ => null,
        };
        HarnessEnv = new Service.Harness.HarnessEnv
        {
            Run = Runner.Run,
            Which = name => Tools.GetValueOrDefault(name),
            Variable = name => Variables.GetValueOrDefault(name),
            Platform = "linux",
            UserHome = Path.Combine(Project.Tmp, "user"),
            McpEntry = () => Autostart.DesktopEntry(Desktop),
            ClaudeEnvironment = () => new Dictionary<string, string>(),
            OpencodeExe = () => Tools.GetValueOrDefault("opencode"),
            AiflowHome = () => Env.AiflowHome,
        };
        // the base branch is on origin, as helpers.py seeds it for every case: no pass runs git ls-remote
        Dispatcher.SeeBase(Project.Store.Root, "master", true, DateTimeOffset.UtcNow);
    }

    protected TempEnv Env { get; }

    protected TempProject Project { get; }

    protected Store Store => Project.Store;

    protected string Root => Project.Root;

    protected string Tmp => Project.Tmp;

    protected FakeClaude Claude { get; } = new();

    protected FakeGh Gh { get; } = new();

    /// <summary>The seams of the hosted CLIs of the runs (<c>CliSeams.Hosted</c>), e.g. of a <see cref="FakeCodex"/>.</summary>
    protected Aiflow.Tools.Sessions.HostedSeams? Hosted { get; set; }

    protected RecordingRunner Runner { get; } = new();

    protected FakePanel Panel { get; } = new();

    /// <summary>The wakes the commands sent to the service (<c>ServiceClient.Poke</c>): project keys, in order.</summary>
    protected List<string> Pokes { get; } = [];

    /// <summary>Runs on each wake, e.g. to start the sessions the pass would start.</summary>
    protected Action? OnPoke { get; set; }

    /// <summary>The address of the running panel; empty: no service.</summary>
    protected string PanelUrl { get; set; } = string.Empty;

    /// <summary>The panel links of the runs (<c>CliSeams.Links</c>): by default no service and no <c>aiflow://</c> address.</summary>
    protected IPanelLinks Links { get; set; } = NoPanel.Instance;

    /// <summary><c>ENQUEUE_WAIT_SECONDS</c> of the runs.</summary>
    protected double EnqueueWait { get; set; } = EnqueueWaitDefault;

    /// <summary>How long the runs wait for a running queue pass (<c>CliSeams.TickWait</c>).</summary>
    protected double TickWait { get; set; } = 60;

    /// <summary>The clock of the runs (<c>CliSeams.Time</c>).</summary>
    protected TimeProvider SeamsTime { get; set; } = TimeProvider.System;

    /// <summary>The waits of the runs (<c>time.sleep</c>): recorded, not slept.</summary>
    protected List<TimeSpan> Sleeps { get; } = [];

    /// <summary>The host arguments of <c>up --hub</c> runs.</summary>
    protected List<string[]> HubRuns { get; } = [];

    /// <summary><c>repo_root</c> of the runs: the project, unless a test says otherwise.</summary>
    protected Func<string> RepoRoot { get; set; }

    /// <summary>The <c>aiflow review</c> runs that the queue started: task ids.</summary>
    protected List<string> Spawned { get; } = [];

    /// <summary>The terminal tabs opened for task sessions: task ids.</summary>
    protected List<string> Tabs { get; } = [];

    /// <summary>The programs on PATH of the runs (<c>shutil.which</c>): name → path. None by default.</summary>
    protected Dictionary<string, string> Tools { get; } = [];

    /// <summary>The environment variables the runs read through <c>CliSeams.Environment</c>. None by default.</summary>
    protected Dictionary<string, string> Variables { get; } = [];

    /// <summary>Stdin of the runs is a terminal (<c>sys.stdin.isatty()</c>).</summary>
    protected bool StdinIsTerminal { get; set; }

    /// <summary>The interactive runs (<c>aiflow chat</c>): the argv, the folder, the environment.</summary>
    protected List<(IReadOnlyList<string> Argv, string Cwd, IReadOnlyDictionary<string, string> Env)> Attached { get; } = [];

    /// <summary>The exit code of the interactive runs.</summary>
    protected int AttachCode { get; set; }

    /// <summary>The command line of this aiflow (<c>CliSeams.Command</c>).</summary>
    protected IReadOnlyList<string>? CommandLine { get; set; } = [Path.Combine("opt", "aiflow", "aiflow")];

    private const double EnqueueWaitDefault = 60;

    protected DispatchSpawners Spawners => new()
    {
        OpenTab = (_, t, _) => Tabs.Add(Py.Str(t["id"])),
        SpawnSetup = (_, _, _) => Environment.ProcessId,
        SpawnReview = (_, t, _) =>
        {
            Spawned.Add(Py.Str(t["id"]));
            return Environment.ProcessId;
        },
        SpawnPlanCheck = (_, _, _) => Environment.ProcessId,
        SpawnDrop = (_, _, _) => Environment.ProcessId,
        SpawnAfterMerge = (_, _) => Environment.ProcessId,
    };

    protected CliSeams Seams => new()
    {
        RepoRoot = RepoRoot,
        RepoRootOf = dir => Path.GetFullPath(dir).StartsWith(Path.GetFullPath(Root), StringComparison.OrdinalIgnoreCase)
            ? Root
            : throw new AiflowError("not a git repository"),
        CurrentDirectory = () => Tmp,
        RunProcess = Runner.Run,
        Need = program => program,
        Claude = _ => Claude,
        Gh = _ => Gh,
        Hosted = Hosted,
        Spawners = Spawners,
        Time = SeamsTime,
        Sleep = Sleeps.Add,
        EnqueueWait = EnqueueWait,
        TickWait = TickWait,
        Service = new ServiceClient(Panel, () => PanelUrl, poke: root =>
        {
            Pokes.Add(PanelLinks.ProjectKey(root));
            OnPoke?.Invoke();
        }),
        Links = Links,
        RunHub = args =>
        {
            HubRuns.Add(args);
            return 0;
        },
        TerminalColumns = () => null,
        ServiceSeams = ServiceSeams,
        AutostartEnabled = () => false,
        Which = name => Tools.GetValueOrDefault(name),
        StdinIsTerminal = () => StdinIsTerminal,
        Environment = name => Variables.GetValueOrDefault(name),
        Attach = (argv, cwd, env) =>
        {
            Attached.Add((argv, cwd, env));
            return AttachCode;
        },
        Command = () => CommandLine,
        Desktop = Desktop,
        DesktopVerb = DesktopVerb,
        SetAutostart = enable =>
        {
            Autostarts.Add(enable);
            return "autostart-place";
        },
        CheckUpdate = CheckUpdate,
        ApplyUpdate = ApplyUpdate,
        HarnessEnv = HarnessEnv,
    };

    /// <summary>The harnesses of the runs: the recording runner, <see cref="Tools"/> and <see cref="Variables"/>, Linux places in the temporary folder.</summary>
    protected Service.Harness.HarnessEnv HarnessEnv { get; set; }

    /// <summary>The release check of <c>aiflow update</c>: by default no network in the tests.</summary>
    protected Func<System.Text.Json.Nodes.JsonObject> CheckUpdate { get; set; } =
        () => throw new InvalidOperationException("no release check in the CLI tests");

    /// <summary>The update of <c>aiflow update</c>: by default nothing is installed in the tests.</summary>
    protected Func<string> ApplyUpdate { get; set; } = () => throw new InvalidOperationException("no update in the CLI tests");

    /// <summary>The places of the start at sign-in of the runs: Linux folders in the temporary folder, no Python.</summary>
    protected DesktopPlaces Desktop { get; set; }

    /// <summary>What <c>aiflow desktop</c> of the runs takes: by default no child is started.</summary>
    protected DesktopVerbSeams DesktopVerb { get; set; } = new()
    {
        Spawn = child => throw new InvalidOperationException("no program runs in the CLI tests: " + child.Args[0]),
    };

    /// <summary>The calls of <c>autostart(enable)</c> of the runs.</summary>
    protected List<bool> Autostarts { get; } = [];

    /// <summary>The seams of the service commands; null: the real ones.</summary>
    protected Func<Commands.CliContext, ServiceSeams>? ServiceSeams { get; set; }

    /// <summary>One <c>aiflow</c> command line: the exit code, stdout and stderr.</summary>
    protected (int Code, string Out, string Err) Run(params string[] args) => RunWithInput(string.Empty, args);

    /// <summary>One command line with <paramref name="stdin"/> as its input (UTF-8).</summary>
    protected (int Code, string Out, string Err) RunWithInput(string stdin, params string[] args) =>
        RunWithBytes(Encoding.UTF8.GetBytes(stdin), args);

    protected (int Code, string Out, string Err) RunWithBytes(byte[] stdin, params string[] args)
    {
        using var input = new MemoryStream(stdin);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = Cli.Run(args, input, stdout, stderr, Seams);
        return (code, stdout.ToString(), stderr.ToString());
    }

    /// <summary>Changes the interface language of the next runs.</summary>
    protected static void SetLang(string lang)
    {
        Environment.SetEnvironmentVariable("AIFLOW_LANG", lang);
        Lang.Forget();
    }

    /// <summary>Writes the tasks (an object or a list) as UTF-8 JSON into the temporary folder; returns the path.</summary>
    protected string WriteTasks(JsonNode items, string name = "tasks.json")
    {
        var path = Path.Combine(Tmp, name);
        File.WriteAllText(path, PyJson.Dumps(items), new UTF8Encoding(false));
        return path;
    }

    /// <summary>
    /// <c>add</c>: <c>depends_on</c>, <c>kind</c> and <c>complexity</c> go through the normalization of the task, the
    /// other fields are set as they are.
    /// </summary>
    protected JsonObject Add(string tid, JsonObject? fields = null, Store? store = null)
    {
        var raw = new JsonObject { ["id"] = tid, ["text"] = $"сделать {tid}" };
        foreach (var (key, value) in fields ?? [])
        {
            if (Normalized.Contains(key))
            {
                raw[key] = value?.DeepClone();
            }
        }

        var t = TaskIntake.NormalizeTask(raw);
        foreach (var (key, value) in fields ?? [])
        {
            if (!Normalized.Contains(key))
            {
                t[key] = value?.DeepClone();
            }
        }

        (store ?? Store).SaveTask(t);
        return t;
    }

    /// <summary><c>set_config</c>: changes the given settings and keeps the others.</summary>
    protected void SetConfig(JsonObject values)
    {
        var path = Path.Combine(Root, ".aiflow", "config.json");
        var cfg = PyJson.Read(path) as JsonObject ?? [];
        foreach (var (key, value) in values)
        {
            cfg[key] = value?.DeepClone();
        }

        PyJson.Write(path, cfg);
    }

    protected JsonObject Task(string tid, Store? store = null) => (store ?? Store).Task(tid) ?? throw new InvalidOperationException(tid);

    protected string State(string tid, Store? store = null) => Py.Str(Task(tid, store)["state"]);

    protected void Patch(string tid, JsonObject fields)
    {
        var t = Task(tid);
        foreach (var (key, value) in fields)
        {
            t[key] = value?.DeepClone();
        }

        Store.SaveTask(t);
    }

    protected string Sid(string tid, string role) => Py.Str(((JsonArray)Task(tid)["sessions"]![role]!)[^1]!["id"]);

    /// <summary>A queue pass of the project (or of <paramref name="store"/>) with the fakes, as a pass of the service.</summary>
    protected List<JsonObject> Tick(Store? store = null) => new Dispatcher(store ?? Store, Claude, Gh, Spawners).Tick();

    protected void Report(string tid, string role, string status, long? pr = null, string summary = "", string details = "",
        string? complexity = null) =>
        Reports.WriteReport(Root, tid, role, status, pr, summary, details, complexity);

    protected static List<string> Kinds(IEnumerable<JsonObject> events) => [.. events.Select(e => Py.Str(e["kind"]))];

    /// <summary><c>ago</c>: the time <paramref name="minutes"/> minutes ago.</summary>
    protected static string Ago(double minutes) => Time.Iso(DateTimeOffset.UtcNow - TimeSpan.FromMinutes(minutes));

    public virtual void Dispose()
    {
        Project.Dispose();
        Env.Dispose();
        Panel.Dispose();
        foreach (var (name, value) in _old)
        {
            Environment.SetEnvironmentVariable(name, value);
        }

        Lang.Forget();
        GC.SuppressFinalize(this);
    }
}
