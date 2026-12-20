using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;
using Aiflow.Service.Desktop;

namespace Aiflow.Service.Tests;

/// <summary>A window list that records what was looked for; <see cref="Open"/>: the titles of the open windows.</summary>
public sealed class FakeWindows : IWindowFocus
{
    public HashSet<string> Open { get; } = [];

    public List<(string Title, bool Exact)> Focused { get; } = [];

    public List<string> Kept { get; } = [];

    public List<string> Explorers { get; } = [];

    public bool Focus(string title, double wait = 0, bool exact = false)
    {
        Focused.Add((title, exact));
        return Open.Contains(title);
    }

    public nint Foreground() => 42;

    public void KeepFocus(nint previous, string title, double wait = 8) => Kept.Add(title);

    public void RaiseExplorer(string path, double wait = 5) => Explorers.Add(path);

    /// <summary>The foreground grants in order: the pid, or <c>any</c> for <see cref="AllowAnyForeground"/>.</summary>
    public List<string> Grants { get; } = [];

    public void AllowForeground(int pid) => Grants.Add(pid.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public void AllowAnyForeground() => Grants.Add("any");
}

/// <summary>
/// The panel actions over the project of <see cref="ServiceCase"/>: a desktop that records the programs it would start
/// and the links it would open; the queue is woken through a counter.
/// </summary>
public abstract class PanelCase : ServiceCase
{
    protected PanelCase(string lang = "ru")
        : base(lang)
    {
        Seams = Seams with
        {
            Launch = Launched.Add,
            ShellOpen = path =>
            {
                Opened.Add(path);
                return ShellOk;
            },
            Which = name => Programs.Contains(name) ? name : null,
            Windows = Windows,
            Platform = "windows",
            Background = work => work(),
            OpencodeExe = () => OpencodeFound ? "opencode" : null,
            // the plugin rows read the CLI folders of a temporary user, never of this machine
            HarnessEnv = new Harness.HarnessEnv
            {
                UserHome = Path.Combine(Project.Tmp, "user"),
                AiflowHome = () => Path.Combine(Project.Tmp, "aiflow-home"),
                Variable = _ => null,
                AppVersion = "1.2.3",
            },
            Run = (cmd, cwd, timeout, env) =>
            {
                ModelRuns++;
                return new ProcessResult(cmd, 0, ModelsOutput, string.Empty);
            },
        };
    }

    protected List<DesktopLaunch> Launched { get; } = [];

    protected List<string> Opened { get; } = [];

    protected bool ShellOk { get; set; } = true;

    /// <summary>The programs <see cref="ServiceSeams.Which"/> finds.</summary>
    protected HashSet<string> Programs { get; } = ["wt.exe"];

    protected FakeWindows Windows { get; } = new();

    protected bool OpencodeFound { get; set; } = true;

    protected string ModelsOutput { get; set; } = "deepseek/deepseek-chat\nopenai/gpt-5\n";

    protected int ModelRuns { get; private set; }

    protected int Wakes { get; private set; }

    protected string Key => PanelLinks.ProjectKey(Root);

    /// <summary>The actions of the panel without the service (<c>aiflow ui</c>).</summary>
    protected LocalActions Actions(ServiceSeams? seams = null) =>
        PanelHost.ActionsOf(new LocalProjects(() => [Root], Clock), null, () => Wakes++, seams ?? Seams);

    /// <summary>The action of the body, with the project of this case unless the body names one.</summary>
    protected (int Status, JsonObject Body) Run(string action, JsonObject? body = null, string origin = LocalActions.Panel,
        LocalActions? actions = null)
    {
        var request = body ?? [];
        request["action"] = action;
        if (!request.ContainsKey("project"))
        {
            request["project"] = Key;
        }

        return (actions ?? Actions()).Run(request, origin);
    }

    /// <summary><c>add</c> of the Python tests: a task of the queue; <paramref name="extra"/> over the normal fields.</summary>
    protected JsonObject Add(string tid, JsonObject? extra = null)
    {
        var t = TaskIntake.NormalizeTask(new JsonObject { ["id"] = tid, ["title"] = tid, ["text"] = "сделать" }, Clock);
        foreach (var (k, v) in extra ?? [])
        {
            t[k] = v?.DeepClone();
        }

        Store.SaveTask(t);
        return t;
    }

    protected void Patch(string tid, JsonObject fields)
    {
        var t = Store.Task(tid)!;
        foreach (var (k, v) in fields)
        {
            t[k] = v?.DeepClone();
        }

        Store.SaveTask(t);
    }

    /// <summary>The queued commands, taken as a queue pass takes them.</summary>
    protected List<JsonObject> TakeCommands() => [.. Store.TakeCommands().OfType<JsonObject>()];

    protected static JsonObject Json(string json) => (JsonObject)JsonNode.Parse(json)!;

    protected List<string> ConfigTexts() =>
        [.. LoggedEvents().Where(e => Py.AsString(e["kind"]) == "config").Select(e => Py.Str(e["text"]))];
}
