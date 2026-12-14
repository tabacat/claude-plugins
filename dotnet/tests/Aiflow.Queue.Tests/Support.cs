using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Aiflow.Queue.Review;

namespace Aiflow.Queue.Tests;

/// <summary>The real-tool guard is on before the first test of this assembly.</summary>
internal static class Guard
{
#pragma warning disable CA2255 // a test assembly sets the process-wide guard once
    [ModuleInitializer]
    internal static void Install() => ToolGuard.Install();
#pragma warning restore CA2255
}

/// <summary>Tests that change the process language or environment: not run in parallel with each other.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessStateCollection
{
    public const string Name = "Process state";
}

/// <summary>
/// A test of the session texts, as <c>ProjectCase</c> of the Python tests: a temporary project and aiflow home, Russian
/// texts (<c>AIFLOW_LANG=ru</c>) and the plugin root of this repository (<c>AIFLOW_PLUGIN_ROOT</c>), where the
/// instruction files that the prompts name are. The old values come back on dispose.
/// </summary>
[Collection(ProcessStateCollection.Name)]
public abstract class PromptTests : IDisposable
{
    private static readonly string[] Names = ["AIFLOW_LANG", BuildInfo.PluginRootVariable];
    private readonly Dictionary<string, string?> _old = [];

    protected PromptTests()
    {
        foreach (var name in Names)
        {
            _old[name] = Environment.GetEnvironmentVariable(name);
        }

        Environment.SetEnvironmentVariable("AIFLOW_LANG", "ru");
        Environment.SetEnvironmentVariable(BuildInfo.PluginRootVariable, PluginRoot);
        Lang.Forget();
        Env = new TempEnv();
        Project = new TempProject();
    }

    /// <summary><c>plugins/aiflow</c> of this repository.</summary>
    public static string PluginRoot => Path.Combine(RepoPaths.Root, "plugins", "aiflow");

    protected TempEnv Env { get; }

    protected TempProject Project { get; }

    protected Store Store => Project.Store;

    /// <summary><c>add</c> of the Python tests: a normalized task "сделать &lt;id&gt;" saved in the project.</summary>
    protected JsonObject Add(string tid, JsonObject? extra = null)
    {
        var raw = new JsonObject { ["id"] = tid, ["text"] = $"сделать {tid}" };
        foreach (var (key, value) in extra ?? [])
        {
            raw[key] = value?.DeepClone();
        }

        var t = TaskIntake.NormalizeTask(raw);
        Store.SaveTask(t);
        return t;
    }

    /// <summary>Writes the project config, as <c>write_json(root/.aiflow/config.json)</c> of the Python tests.</summary>
    protected JsonObject Config(JsonObject? cfg = null)
    {
        PyJson.Write(Path.Combine(Project.Root, ".aiflow", "config.json"), cfg ?? []);
        return Store.Config();
    }

    public virtual void Dispose()
    {
        Project.Dispose();
        Env.Dispose();
        foreach (var (name, value) in _old)
        {
            Environment.SetEnvironmentVariable(name, value);
        }

        Lang.Forget();
        GC.SuppressFinalize(this);
    }
}

/// <summary>Russian texts for the test, as <c>tests/helpers.py</c> sets <c>AIFLOW_LANG=ru</c>.</summary>
public abstract class RussianTests : IDisposable
{
    private readonly string? _lang = Environment.GetEnvironmentVariable("AIFLOW_LANG");

    protected RussianTests()
    {
        Environment.SetEnvironmentVariable("AIFLOW_LANG", "ru");
        Lang.Forget();
    }

    public virtual void Dispose()
    {
        Environment.SetEnvironmentVariable("AIFLOW_LANG", _lang);
        Lang.Forget();
        GC.SuppressFinalize(this);
    }
}

/// <summary>The fake opencode (<c>Aiflow.FakeOpencode</c>) and its scripts.</summary>
internal static class FakeOpencode
{
    /// <summary>The program in the output folder of the tests.</summary>
    public static string Exe { get; } = Path.Combine(AppContext.BaseDirectory,
        OperatingSystem.IsWindows() ? "Aiflow.FakeOpencode.exe" : "Aiflow.FakeOpencode");

    /// <summary>The plugin templates of this repository.</summary>
    public static string Templates { get; } = Path.Combine(RepoPaths.Root, "plugins", "aiflow", "templates");

    /// <summary>Writes a script to <paramref name="dir"/> and returns the command that plays it.</summary>
    public static string[] Command(string dir, params string[] lines)
    {
        var path = Path.Combine(dir, $"script-{Guid.NewGuid():N}.txt");
        File.WriteAllLines(path, lines);
        return [Exe, path];
    }

    /// <summary>"out" lines of events.</summary>
    public static IEnumerable<string> Out(IEnumerable<JsonObject> events) => events.Select(e => "out " + PyJson.Line(e));
}

/// <summary>A runner without processes: the tests answer <see cref="Run"/> themselves.</summary>
internal sealed class FakeRunner(string cwd, Func<IReadOnlyList<string>, ProcessResult>? run = null) : IReviewRunner
{
    public string Gh => "gh";

    public string Opencode { get; init; } = "opencode";

    public string Cwd => cwd;

    public IReadOnlyDictionary<string, string> GhEnv { get; init; } = new Dictionary<string, string>();

    public IReadOnlyDictionary<string, string> PlainEnv { get; init; } = GhAccount.CurrentEnvironment();

    public IReadOnlyList<string> Private { get; init; } = [];

    public string Repo => "acme/webshop";

    public List<IReadOnlyList<string>> Calls { get; } = [];

    public ProcessResult Run(IReadOnlyList<string> cmd, IReadOnlyDictionary<string, string>? env, bool check = true,
        double timeout = 180, string? input = null)
    {
        Calls.Add(cmd);
        return run?.Invoke(cmd) ?? new ProcessResult(cmd, 0, string.Empty, string.Empty);
    }

    public ProcessResult GhRun(IReadOnlyList<string> args, bool check = true, double timeout = 180) => Run([Gh, .. args], GhEnv, check, timeout);

    public JsonNode? GhJson(params string[] args)
    {
        var stdout = GhRun(args).Stdout;
        return PyJson.Parse(stdout.Length > 0 ? stdout : "null");
    }
}
