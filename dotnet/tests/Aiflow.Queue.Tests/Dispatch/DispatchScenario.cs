using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Queue.Dispatch;
using Aiflow.Tools;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>
/// One case of <c>dispatch_cases.json</c>, run in C# as <c>dispatcher_goldens.py</c> runs it in Python: the same
/// folders (<c>&lt;case&gt;/repo</c>, <c>home</c>, <c>claude</c>), the same steps, the same record of the passes and
/// the same replacement of the folders in the text. The caller restores <c>AIFLOW_HOME</c> and
/// <c>CLAUDE_CONFIG_DIR</c>.
/// </summary>
public sealed partial class DispatchScenario : IDisposable
{
    private static readonly HashSet<string> Normalized = ["depends_on", "kind", "complexity"];
    private readonly string _base;
    private readonly string _root;
    private readonly Store _store;
    private readonly FakeClaude _claude = new();
    private readonly FakeGh _gh = new();
    private readonly StringBuilder _out = new();
    private int _passes;
    private long? _spawnPid = Environment.ProcessId; // the pid of the plan check; null: it did not start

    public DispatchScenario(JsonObject config)
    {
        _base = Path.Combine(Path.GetTempPath(), "aiflow-dispatch-" + Guid.NewGuid().ToString("N"));
        _root = Path.Combine(_base, "repo");
        foreach (var (name, folder) in new[] { ("AIFLOW_HOME", "home"), ("CLAUDE_CONFIG_DIR", "claude") })
        {
            Directory.CreateDirectory(Path.Combine(_base, folder));
            Environment.SetEnvironmentVariable(name, Path.Combine(_base, folder));
        }

        Transcripts.ForgetCaches();
        Directory.CreateDirectory(Path.Combine(_root, ".aiflow"));
        PyJson.Write(Path.Combine(_root, ".aiflow", "config.json"), config);
        _store = new Store(_root);
        Dispatcher.SeeBase(_store.Root, "master", true, DateTimeOffset.UtcNow); // no git ls-remote in a pass
    }

    /// <summary><c>dispatch_cases.json</c> next to the tests.</summary>
    public static JsonObject Data =>
        PyJson.Read(Path.Combine(AppContext.BaseDirectory, "Dispatch", "dispatch_cases.json"))!.AsObject();

    /// <summary>The case of the given name.</summary>
    public static JsonObject Case(string name) =>
        Data["cases"]!.AsArray().OfType<JsonObject>().Single(c => Py.Str(c["name"]) == name);

    /// <summary>Runs the steps of the case and gives the record of the passes with the folders replaced.</summary>
    public static string Run(string name)
    {
        var config = Data["config"]!.AsObject();
        var c = Case(name);
        foreach (var (key, value) in c["config"] as JsonObject ?? [])
        {
            config[key] = value?.DeepClone();
        }

        using var run = new DispatchScenario(config);
        foreach (var step in c["steps"]!.AsArray().OfType<JsonObject>())
        {
            run.Step(step);
        }

        return run.Finish();
    }

    public void Dispose()
    {
        Transcripts.ForgetCaches();
        try
        {
            Directory.Delete(_base, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static string Ago(double minutes) => Time.Iso(DateTimeOffset.UtcNow - TimeSpan.FromMinutes(minutes));

    private static string Text(JsonNode? value) => value is null ? "None" : Py.Str(value);

    private static void Back(string path, double minutes) =>
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow - TimeSpan.FromMinutes(minutes));

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static JsonObject Row(string type, JsonNode content) =>
        new() { ["type"] = type, ["message"] = new JsonObject { ["content"] = content } };

    private string Sid(string tid, string role) =>
        Py.Str(((JsonArray)_store.Task(tid)!["sessions"]![role]!)[^1]!["id"]);

    private string TranscriptPath(string tid, string role) =>
        Path.Combine(_base, "claude", "projects", "p", $"{Py.Str(_claude.Sessions[Sid(tid, role)]["sessionId"])}.jsonl");

    private void Line(string text) => _out.Append(text).Append('\n');

    private void Tick()
    {
        _passes++;
        var (launched, resumed) = (_claude.Launched.Count, _claude.Resumed.Count);
        var pid = Environment.ProcessId;
        var spawners = new DispatchSpawners
        {
            SpawnReview = (_, _, _) => pid,
            SpawnPlanCheck = (_, _, _) => _spawnPid,
            SpawnSetup = (_, _, _) => pid,
            SpawnDrop = (_, _, _) => pid,
            OpenTab = (_, _, _) => { },
            SpawnAfterMerge = (_, _) => pid,
        };
        var events = new Dispatcher(_store, _claude, _gh, spawners).Tick();
        Line($"== pass {_passes}");
        foreach (var e in events)
        {
            Line($"event {Py.Str(e["kind"])}: {Py.Str(e["text"])}");
        }

        foreach (var x in _claude.Launched.Skip(launched))
        {
            Line($"launch {Py.Str(x["sid"])} {Py.Str(x["name"])} ({Py.Str(x["agent"])}, {Text(x["model"])}, {Text(x["effort"])})");
        }

        foreach (var x in _claude.Resumed.Skip(resumed))
        {
            Line($"resume {Py.Str(x["sid"])} ({Text(x["model"])}, {Text(x["effort"])}):\n{Py.Str(x["prompt"])}");
        }
    }

    private void Step(JsonObject s)
    {
        var id = Py.AsString(s["id"]) ?? string.Empty;
        var role = Py.AsString(s["role"]);
        switch (Py.Str(s["do"]))
        {
            case "tick":
                Tick();
                break;
            case "add":
                Add(id, s["fields"] as JsonObject ?? []);
                break;
            case "report":
                Reports.WriteReport(_root, id, role!, Py.Str(s["status"]), Py.Int(s["pr"]),
                    Py.AsString(s["summary"]) ?? string.Empty, Py.AsString(s["details"]) ?? string.Empty,
                    Py.AsString(s["complexity"]));
                break;
            case "pr":
                _gh.AddPr((int)Py.Int(s["n"])!, id, body: Py.AsString(s["body"]) ?? FakeGh.Plan,
                    draft: Py.Truthy(s["draft"]), state: Py.AsString(s["state"]) ?? "OPEN", branch: Py.AsString(s["branch"]));
                break;
            case "finish":
                _claude.FinishTurn(Sid(id, role!), Py.AsString(s["state"]) ?? "done", (double)(Py.Int(s["minutes"]) ?? 0));
                break;
            case "age":
                Age(id, (double)Py.Int(s["minutes"])!, role, Py.Truthy(s["started"]));
                break;
            case "session":
                var sid = Sid(id, role!);
                if (Py.Truthy(s["drop"]))
                {
                    _claude.Sessions.Remove(sid);
                }
                else
                {
                    foreach (var (key, value) in s["set"] as JsonObject ?? [])
                    {
                        _claude.Sessions[sid][key] = value?.DeepClone();
                    }
                }

                break;
            case "gh":
                _gh.Down = Py.Truthy(s["down"]);
                break;
            case "claude":
                _claude.FailLaunch = Py.Truthy(s["fail_launch"]);
                _claude.FailResume = Py.Truthy(s["fail_resume"]);
                break;
            case "says":
                Write(TranscriptPath(id, role!), Row("assistant", new JsonArray(new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = Py.Str(s["text"]),
                })).ToJsonString() + "\n");
                Transcripts.ForgetCaches();
                break;
            case "command":
                _store.Command(s["cmd"]!.AsObject().DeepClone().AsObject());
                break;
            case "pause":
                var q = _store.Queue();
                var pauses = q["pauses"] as JsonObject ?? [];
                q["pauses"] = pauses;
                pauses[Py.Str(s["reason"])] = new JsonObject
                {
                    ["at"] = Ago(5),
                    ["until"] = s.ContainsKey("until") ? Ago((double)Py.Int(s["until"])!) : null,
                    ["note"] = "",
                };
                _store.SaveQueue(q);
                if (Py.Str(s["reason"]) == "base_missing")
                {
                    // the branch is not on origin: check_base keeps the pause, as the seed of dispatcher_goldens.py
                    Dispatcher.SeeBase(_store.Root, "master", false, DateTimeOffset.UtcNow);
                }

                break;
            case "limit":
                Limit(id, role!, Py.Truthy(s["api"]), (double)(Py.Int(s["minutes"]) ?? 1), Py.AsString(s["state"]) ?? "done");
                break;
            case "deps":
                var t = _store.Task(id)!;
                if (s.ContainsKey("depends_on"))
                {
                    t["depends_on"] = s["depends_on"]?.DeepClone();
                }

                if (s.ContainsKey("state"))
                {
                    t["state"] = s["state"]?.DeepClone(); // the other task ended: it is cleaned up and no longer moves
                    t["cleaned"] = true;
                }

                _store.SaveTask(t);
                break;
            case "hung":
                Hung(id, role!, (double)Py.Int(s["minutes"])!, (double)Py.Int(s["output_age"])!);
                break;
            case "label":
                _gh.AddLabel((int)Py.Int(s["n"])!, Py.Str(s["label"]));
                break;
            case "comment":
                ((JsonArray)_gh.Prs[(int)Py.Int(s["n"])!]["comments"]!).Add(new JsonObject
                {
                    ["body"] = Py.Str(s["body"]),
                    ["createdAt"] = Ago(-1), // a minute ahead: after every "seen" mark of the passes before
                    ["author"] = new JsonObject { ["login"] = Py.AsString(s["author"]) ?? "someone" },
                });
                break;
            case "plan_review":
                var result = new JsonObject { ["at"] = Time.Iso(TimeProvider.System), ["pr"] = s["pr"]?.DeepClone() };
                foreach (var (key, value) in (JsonObject)s["result"]!)
                {
                    result[key] = value?.DeepClone();
                }

                PyJson.Write(_store.PlanReviewPath(id), result);
                break;
            case "review": // the result of `aiflow review`, a few seconds after the start of the review
                var review = new JsonObject { ["at"] = Ago(-0.05), ["pr"] = s["pr"]?.DeepClone() };
                foreach (var (key, value) in (JsonObject)s["result"]!)
                {
                    review[key] = value?.DeepClone();
                }

                PyJson.Write(Path.Combine(_root, ".aiflow", id, "review.json"), review);
                break;
            case "spawn_pid":
                _spawnPid = Py.Int(s["pid"]);
                break;
            case "patch":
                Patch(id, t =>
                {
                    foreach (var (key, value) in (JsonObject)s["set"]!)
                    {
                        t[key] = value?.DeepClone();
                    }
                });
                break;
            case "amend":
                Patch(id, t =>
                {
                    var am = t["amendments"] as JsonArray ?? [];
                    t["amendments"] = am;
                    am.Add(new JsonObject
                    {
                        ["n"] = am.Count + 1,
                        ["at"] = Time.Iso(TimeProvider.System),
                        ["text"] = Py.Str(s["text"]),
                        ["source"] = "cli",
                        ["author"] = null,
                        ["delivered_at"] = null,
                    });
                });
                break;
            case "deliver":
                Patch(id, t =>
                {
                    foreach (var a in (t["amendments"] as JsonArray ?? []).OfType<JsonObject>()
                        .Where(a => !Py.Truthy(a["delivered_at"])))
                    {
                        a["delivered_at"] = Time.Iso(TimeProvider.System);
                        a["via"] = "hook";
                    }
                });
                break;
            case "sleep":
                Thread.Sleep(TimeSpan.FromSeconds(s["seconds"]!.GetValue<double>())); // report times are to the second
                break;
            default:
                throw new InvalidOperationException("unknown step " + Py.Str(s["do"]));
        }
    }

    private void Add(string tid, JsonObject fields)
    {
        var raw = new JsonObject { ["id"] = tid, ["text"] = $"сделать {tid}" };
        foreach (var (key, value) in fields.Where(f => Normalized.Contains(f.Key)))
        {
            raw[key] = value?.DeepClone();
        }

        var t = TaskIntake.NormalizeTask(raw);
        foreach (var (key, value) in fields.Where(f => !Normalized.Contains(f.Key)))
        {
            t[key] = value?.DeepClone();
        }

        _store.SaveTask(t);
    }

    private void Patch(string tid, Action<JsonObject> change)
    {
        var t = _store.Task(tid)!;
        change(t);
        _store.SaveTask(t);
    }

    private void Age(string tid, double minutes, string? role, bool started)
    {
        var t = _store.Task(tid)!;
        t["state_at"] = Ago(minutes);
        foreach (var (_, list) in t["sessions"] as JsonObject ?? [])
        {
            foreach (var e in list as JsonArray ?? [])
            {
                if (e is not JsonObject entry)
                {
                    continue;
                }

                if (Py.Truthy(entry["resumed_at"]))
                {
                    entry["resumed_at"] = Ago(minutes);
                }

                if (started)
                {
                    entry["started_at"] = Ago(minutes); // the session entry itself is old too (for `lost`)
                }
            }
        }

        _store.SaveTask(t);
        if (role is not null)
        {
            _claude.Sessions[Sid(tid, role)]["updatedAt"] = Ago(minutes);
        }
    }

    /// <summary>The last turn of the session ended with a usage-limit error without a reset time, or an API failure.</summary>
    private void Limit(string tid, string role, bool api, double minutes, string state)
    {
        var at = DateTimeOffset.UtcNow - TimeSpan.FromMinutes(minutes);
        var error = api
            ? new JsonObject { ["error"] = "server_error" }
            : new JsonObject { ["error"] = "rate_limit", ["apiErrorStatus"] = 429 };
        var text = api ? "API Error: No response from API." : "You've hit your usage limit";
        var last = new JsonObject { ["type"] = "assistant", ["timestamp"] = Time.Iso(at), ["isApiErrorMessage"] = true };
        foreach (var (key, value) in error)
        {
            last[key] = value?.DeepClone();
        }

        last["message"] = new JsonObject
        {
            ["model"] = "<synthetic>",
            ["role"] = "assistant",
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        };
        JsonObject[] rows =
        [
            new()
            {
                ["type"] = "user",
                ["timestamp"] = Time.Iso(at - TimeSpan.FromMinutes(5)),
                ["message"] = new JsonObject { ["role"] = "user", ["content"] = "go" },
            },
            last,
        ];
        Write(TranscriptPath(tid, role), string.Concat(rows.Select(r => r.ToJsonString() + "\n")));
        Transcripts.ForgetCaches();
        _claude.FinishTurn(Sid(tid, role), state, minutes);
    }

    private void Hung(string tid, string role, double minutes, double outputAge)
    {
        var output = Path.Combine(_base, "tasks", "bg1.output");
        Write(output, string.Empty);
        JsonObject[] rows =
        [
            Row("assistant", new JsonArray(new JsonObject
            {
                ["type"] = "tool_use",
                ["id"] = "toolu_1",
                ["name"] = "Bash",
                ["input"] = new JsonObject { ["command"] = "bash tools/check.sh" },
            })),
            Row("user", new JsonArray(new JsonObject
            {
                ["type"] = "tool_result",
                ["tool_use_id"] = "toolu_1",
                ["content"] = "Command did not complete within its 120s timeout and was moved to the background "
                    + $"(ID: bg1). Output is being written to: {output}. You will be notified when it completes.",
            })),
            Row("assistant", new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "The check runs in the background." })),
        ];
        var path = TranscriptPath(tid, role);
        Write(path, string.Concat(rows.Select(r => r.ToJsonString() + "\n")));
        Back(path, minutes);
        Back(output, outputAge);
        Transcripts.ForgetCaches();
    }

    private string Finish()
    {
        foreach (var t in _store.Tasks().OrderBy(x => Py.Str(x["id"]), StringComparer.Ordinal))
        {
            Line($"task {Py.Str(t["id"])}: {Py.Str(t["state"])}, pr {Text(t["pr"])}");
            foreach (var key in new[] { "human_reason", "human_action", "human_code" })
            {
                if (Py.Truthy(t[key]))
                {
                    Line($"  {key}: {Py.Str(t[key])}");
                }
            }
        }

        return Normalize(_out.ToString());
    }

    private string Normalize(string text)
    {
        (string Path, string Mark)[] marks =
        [
            (AiflowPaths.PluginRoot()!, "<PLUGIN>"),
            (Path.Combine(_base, "repo"), "<ROOT>"),
            (Path.Combine(_base, "claude"), "<CLAUDE>"),
            (Path.Combine(_base, "home"), "<HOME>"),
            (_base, "<TMP>"),
        ];
        foreach (var (path, mark) in marks)
        {
            text = text.Replace(PyPath.Pure(path), mark, StringComparison.Ordinal);
        }

        return TimeMark().Replace(PathTail().Replace(text, m => m.Value.Replace('\\', '/')), "<TIME>");
    }

    [GeneratedRegex("""<(?:PLUGIN|ROOT|CLAUDE|HOME|TMP)>[^\s;,()`'"]*""", RegexOptions.CultureInvariant)]
    private static partial Regex PathTail();

    // the times of the comments and the amendments
    [GeneratedRegex(@"\d{4}-\d\d-\d\d[T ]\d\d:\d\d(?::\d\d(?:\.\d+)?)?(?:Z|[+-]\d\d:\d\d)?", RegexOptions.CultureInvariant)]
    private static partial Regex TimeMark();
}
