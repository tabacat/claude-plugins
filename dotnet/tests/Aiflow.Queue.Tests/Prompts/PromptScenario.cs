using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static Aiflow.Core.Deps;
using static Aiflow.Queue.Prompts.Prompts;

namespace Aiflow.Queue.Tests.Prompts;

/// <summary>
/// The projects and the cases of <c>prompt_cases.json</c>, built and run in C# as <c>prompt_goldens.py</c> does in
/// Python: the same folders under a temporary folder, the same calls, the same replacement of the folders in the text.
/// </summary>
public sealed partial class PromptScenario : IDisposable
{
    public PromptScenario()
    {
        Tmp = Path.Combine(Path.GetTempPath(), "aiflow-prompts-" + Guid.NewGuid().ToString("N"));
        Build();
    }

    /// <summary><c>prompt_cases.json</c> next to the tests.</summary>
    public static JsonObject Data => PyJson.Read(Path.Combine(AppContext.BaseDirectory, "Prompts", "prompt_cases.json"))!.AsObject();

    public string Tmp { get; }

    /// <summary>The case of the given name.</summary>
    public static JsonObject Case(string name) =>
        Data["cases"]!.AsArray().OfType<JsonObject>().Single(c => Py.Str(c["name"]) == name);

    /// <summary>Runs the case with the aiflow home of the case and gives its text with the folders replaced.</summary>
    public string Run(JsonObject c)
    {
        var home = Path.Combine(Tmp, Py.Truthy(c["no_neighbours"]) ? "home-empty" : "home");
        Environment.SetEnvironmentVariable("AIFLOW_HOME", home);
        return Normalize(Call(c));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Tmp, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static JsonNode? Field(JsonNode? value)
    {
        if (value is JsonObject o && o.ContainsKey("repeat"))
        {
            var times = (int)Py.Int(o["times"])!;
            return string.Concat(Enumerable.Repeat(Py.Str(o["repeat"]), times)) + (o.ContainsKey("tail") ? Py.Str(o["tail"]) : string.Empty);
        }

        return value?.DeepClone();
    }

    private void Build()
    {
        var data = Data;
        foreach (var (name, node) in data["projects"]!.AsObject())
        {
            var project = node!.AsObject();
            var root = Path.Combine(Tmp, name);
            var runs = Path.Combine(root, ".aiflow");
            Directory.CreateDirectory(runs);
            PyJson.Write(Path.Combine(runs, "config.json"), project["config"]!.DeepClone());
            var store = new Store(root);
            foreach (var t in project["tasks"]!.AsArray().OfType<JsonObject>())
            {
                var task = new JsonObject();
                foreach (var (key, value) in t)
                {
                    task[key] = Field(value);
                }

                Directory.CreateDirectory(Path.Combine(runs, Py.Str(task["id"])));
                store.SaveTask(task);
            }

            foreach (var (tid, report) in project["reports"]!.AsObject())
            {
                Directory.CreateDirectory(Path.Combine(runs, tid));
                PyJson.Write(Path.Combine(runs, tid, "report.json"), report!.DeepClone());
            }

            foreach (var (rel, text) in project["files"]!.AsObject())
            {
                var path = Path.Combine(runs, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, Py.Str(text));
            }
        }

        Directory.CreateDirectory(Path.Combine(Tmp, "bare"));
        Directory.CreateDirectory(Path.Combine(Tmp, "home"));
        Directory.CreateDirectory(Path.Combine(Tmp, "home-empty"));
        var registered = data["registered"]!.AsArray()
            .Select(r => (JsonNode)new JsonObject { ["root"] = PyPath.Pure(Path.Combine(Tmp, Py.Str(r))) });
        PyJson.Write(Path.Combine(Tmp, "home", "projects.json"), new JsonObject { ["projects"] = new JsonArray([.. registered]) });
    }

    private Store StoreOf(string name) => new(PyPath.Pure(Path.Combine(Tmp, name)));

    private string Call(JsonObject c)
    {
        var store = StoreOf(c.ContainsKey("project") ? Py.Str(c["project"]) : "repo");
        var cfg = store.Config();
        foreach (var (key, value) in c["cfg"] as JsonObject ?? [])
        {
            cfg[key] = value?.DeepClone();
        }

        var t = c.ContainsKey("task") ? store.Task(Py.Str(c["task"])) : null;
        foreach (var (key, value) in c["set"] as JsonObject ?? [])
        {
            t![key] = value?.DeepClone();
        }

        var call = Py.Str(c["call"]);
        try
        {
            return call switch
            {
                "search_rule" => SearchRule(cfg),
                "test_rule" => TestRule(cfg),
                "with_search_rule" => WithSearchRule(Py.Str(c["prompt"]), cfg),
                "task_text" => TaskText(store, t!),
                "protected_note" => ProtectedNote(t!, cfg),
                "planner_prompt" => PlannerPrompt(store, t!, cfg),
                "goal_prompt" => GoalPrompt(store, t!, cfg),
                "goal_round_prompt" => GoalRoundPrompt(store, t!, cfg, [.. Strings(c["children"]).Select(id => store.Task(id)!)]),
                "goal_note" => GoalNote(store, t!, cfg, Py.Str(c["role"])),
                "amend_prompt" => AmendPrompt(t!, Py.Str(c["role"]), Py.Str(c["state"]),
                    Amendments.Active(store.Task(Py.Str(c.ContainsKey("items_from") ? c["items_from"] : c["task"]))!),
                    Py.Truthy(c["live"])),
                "launch_amendments" => LaunchAmendments(t!),
                "plan_check_prompt" => PlanCheckPrompt(t!, c["result"]!.AsObject(), Py.Truthy(c["again"])),
                "revise_prompt" => RevisePrompt(t!, c["comments"]!.AsArray().OfType<JsonObject>()),
                "worker_prompt" => WorkerPrompt(store, t!, cfg, Py.Truthy(c["retry"])),
                "base_fix_text" => BaseFixText(Py.Str(c["base"]), c["run"]!.AsObject(), Py.Str(c["log"]),
                    Strings(c["recent"]).Select(id => store.Task(id)!), Py.Int(c["reruns"]) ?? 0),
                "direct_prompt" => DirectPrompt(store, t!, cfg),
                "serve_note" => ServeNote(t!, cfg),
                "interactive_note" => InteractiveNote(t!, cfg),
                "session_prompt" => SessionPrompt(store, t!, cfg),
                "discuss_prompt" => DiscussPrompt(store, t!, cfg),
                "ask_prompt" => AskPrompt(store, t!, cfg),
                "review_prompt" => ReviewPrompt(t!, cfg),
                "review_result_prompt" => ReviewResultPrompt(store, t!, cfg, Py.Str(c["status"])),
                "ci_fix_prompt" => CiFixPrompt(t!, [.. Strings(c["failed"])]),
                "resume_prompt" => ResumePrompt(t!, Py.Str(c["state"]), Py.Str(c["why"]), Py.Str(c["base"])),
                "waiting_deps" => string.Join("\n", WaitingDeps(store, t!, store.Tasks().ToDictionary(x => Py.Str(x["id"])))),
                "deps_note" => DepsNote(store, t!),
                "neighbours_note" => NeighboursNote(store, Py.Str(t!["id"])),
                "split_note" => SplitNote(store, t!),
                "neighbours" => string.Join("\n", Py.Sorted(Neighbours(store.Root).Keys)
                    .Select(name => $"{name}={Neighbours(store.Root)[name]}")),
                "task_ref" => TaskRefText(store, Py.Str(c["ref"])),
                "set_after" => PyJson.Line(SetAfter(store, Py.Str(c["task"]), Py.Str(c["dep"]), Py.Truthy(c["remove"]))["depends_on"]),
                "dep_from" => string.Join("\n", c["deps"]!.AsArray().Select(d =>
                {
                    var (h, th, dep) = (Py.Str(d![0]), Py.Str(d[1]), Py.Str(d[2]));
                    return $"{h} {th} {dep} -> {DepFrom(StoreOf(h), StoreOf(th), dep)}";
                })),
                "split_dep" => string.Join("\n", Strings(c["deps"]).Select(d =>
                {
                    var (project, id) = SplitDep(d);
                    return $"{d} -> {project ?? "None"}|{id}";
                })),
                _ => throw new InvalidOperationException("unknown call " + call),
            };
        }
        catch (AiflowError e)
        {
            return $"AiflowError: {e.Message}";
        }
    }

    private static string TaskRefText(Store store, string reference)
    {
        var (other, tid) = TaskRef(store, reference);
        return $"{other.Root}|{tid}";
    }

    private static IEnumerable<string> Strings(JsonNode? node) => (node as JsonArray ?? []).Select(Py.Str);

    private string Normalize(string text)
    {
        (string Path, string Mark)[] marks =
        [
            (AiflowPaths.PluginRoot()!, "<PLUGIN>"),
            (Path.Combine(Tmp, "repo"), "<ROOT>"),
            (Path.Combine(Tmp, "other"), "<OTHER>"),
            (Path.Combine(Tmp, "home"), "<HOME>"),
            (Tmp, "<TMP>"),
        ];
        foreach (var (path, mark) in marks)
        {
            text = text.Replace(PyPath.Pure(path), mark, StringComparison.Ordinal);
        }

        return PathTail().Replace(text, m => m.Value.Replace('\\', '/'));
    }

    [GeneratedRegex(@"<(?:PLUGIN|ROOT|OTHER|HOME|TMP)>[^\s;,()]*", RegexOptions.CultureInvariant)]
    private static partial Regex PathTail();
}
