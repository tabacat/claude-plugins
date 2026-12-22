using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Testing;

namespace Aiflow.Service.Tests;

/// <summary>The real-tool guard is on before the first test of this assembly.</summary>
internal static class Guard
{
#pragma warning disable CA2255 // a test assembly sets the process-wide guard once
    [ModuleInitializer]
    internal static void Install() => ToolGuard.Install();
#pragma warning restore CA2255
}

/// <summary>The tests change the aiflow home and the language of the process: not in parallel.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ServiceCollection
{
    public const string Name = "Service";
}

/// <summary>
/// A temporary aiflow home and project, Russian texts, a clock that stands still and seams that record the processes
/// the service would start and kill and the notifications it would show.
/// </summary>
[Collection(ServiceCollection.Name)]
public abstract class ServiceCase : IDisposable
{
    private readonly Dictionary<string, string?> _old = [];

    protected ServiceCase(string lang = "ru")
    {
        foreach (var name in new[] { "AIFLOW_LANG" })
        {
            _old[name] = Environment.GetEnvironmentVariable(name);
        }

        Environment.SetEnvironmentVariable("AIFLOW_LANG", lang);
        Lang.Forget();
        Env = new TempEnv();
        Project = new TempProject();
        Seams = new ServiceSeams
        {
            Clock = Clock,
            Sleep = _ => Clock.Now += TimeSpan.FromMilliseconds(200),
            Tick = _ => [],
            Sessions = root => Claude.With(root),
            Gh = _ => Gh,
            Start = (command, cwd, log, env) =>
            {
                Started.Add(command);
                OnStart?.Invoke();
                return Environment.ProcessId;
            },
            Kill = (pid, tree) =>
            {
                Killed.Add((pid, tree));
                return true;
            },
            Executable = Path.Combine(Project.Tmp, "aiflow.exe"),
            OwnVersion = "1.0.0",
            Log = LogText,
            ShowToasts = items => Shown.Add([.. items]),
            ClearToasts = tag => Cleared.Add(tag),
            OpenWindow = _ => "браузер",
            ClaudeConfigDir = () => Path.Combine(Project.Tmp, "claude-config"), // never the login of this machine
        };
    }

    protected TempEnv Env { get; }

    protected TempProject Project { get; }

    protected Store Store => Project.Store;

    protected string Root => Project.Root;

    protected FixedClock Clock { get; } = new(new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero));

    protected FakeClaude Claude { get; } = new();

    protected FakeGh Gh { get; } = new();

    protected ServiceSeams Seams { get; set; }

    protected List<string> Started { get; } = [];

    protected Action? OnStart { get; set; }

    protected List<(long Pid, bool Tree)> Killed { get; } = [];

    protected StringWriter LogText { get; } = new();

    protected List<List<ToastItem>> Shown { get; } = [];

    protected List<(string Tag, string Group)> Cleared { get; } = [];

    protected string Home => Env.AiflowHome;

    /// <summary>The fake running service of <see cref="FakeRunning"/> (null: none, or a service of 2.0.x).</summary>
    protected FakeService? Running { get; private set; }

    /// <summary>The addresses the running service was asked to <c>show</c>.</summary>
    protected List<string> ShownUrls { get; } = [];

    /// <summary>
    /// A running service of this process: <c>service.lock</c> and <c>service.json</c> in the home and, when
    /// <paramref name="piped"/>, its guard and channel (<see cref="FakeService"/>, replacing the previous one); without,
    /// a service of 2.0.x. The lock carries the real time: a lock older than the start of its process is the pid of
    /// another, finished process.
    /// </summary>
    protected void FakeRunning(string version = "1.0.0", int port = 8765, bool piped = true)
    {
        AiflowJson.Write(Path.Combine(Home, "service.lock"),
            new JsonObject { ["pid"] = Environment.ProcessId, ["at"] = Time.Iso(), ["version"] = version, ["build"] = version });
        AiflowJson.Write(Path.Combine(Home, "service.json"),
            new JsonObject { ["pid"] = Environment.ProcessId, ["version"] = version, ["build"] = version, ["port"] = port });
        Running?.Dispose();
        Running = piped ? new FakeService(Home, version, port, url => ShownUrls.Add(url)) : null;
    }

    /// <summary>The queued commands of a project, taken and confirmed as a queue pass does it.</summary>
    protected static List<JsonObject> Taken(Store store)
    {
        List<JsonObject> commands = [.. store.TakeCommands().OfType<JsonObject>()];
        Assert.All(commands, c => Assert.True(store.ConfirmCommand(c)));
        return commands;
    }

    /// <summary>The events of the project log (<c>events.jsonl</c>).</summary>
    protected List<JsonObject> LoggedEvents()
    {
        var path = Path.Combine(Store.Runs, "events.jsonl");
        return File.Exists(path)
            ? [.. File.ReadAllLines(path).Where(l => l.Length > 0).Select(l => (JsonObject)JsonNode.Parse(l)!)]
            : [];
    }

    public virtual void Dispose()
    {
        Running?.Dispose();
        Project.Dispose();
        Env.Dispose();
        LogText.Dispose();
        foreach (var (name, value) in _old)
        {
            Environment.SetEnvironmentVariable(name, value);
        }

        Lang.Forget();
        GC.SuppressFinalize(this);
    }
}
