using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// The sessions aiflow hosts for the agent CLIs without background sessions of their own. One record per session,
/// <c>&lt;home&gt;/sessions/hosted/&lt;sid&gt;.json</c>: <c>{ sid, tool, thread_id, name, root, cwd, pid, status, error,
/// started_at, turn_at, … }</c>, <c>status</c> one of <c>running</c>, <c>idle</c>, <c>failed</c>, <c>stopped</c>. The
/// short id is <c>&lt;tool&gt;-&lt;8 hex&gt;</c>: a Claude Code short id has no dash, so the prefix names the owner.
/// Beside the record: the event log <c>&lt;sid&gt;.jsonl</c> (the JSON events of the CLI, and before each turn a line
/// <c>{"aiflow":"turn", …}</c> of aiflow) and the job folder <c>&lt;sid&gt;.job</c>.
/// </summary>
public static partial class HostedSessions
{
    public const string Running = "running";

    public const string Idle = "idle";

    public const string Failed = "failed";

    public const string Stopped = "stopped";

    /// <summary>The folder of the records.</summary>
    public static string Dir(string? home = null) => Path.Combine(home ?? AiflowPaths.Home(), "sessions", "hosted");

    /// <summary>The tool of a hosted short id (<c>codex-1a2b3c4d</c> → <c>codex</c>); null for any other id.</summary>
    public static string? ToolOf(string? sid) =>
        sid is not null && SidRegex().Match(sid) is { Success: true } m ? m.Groups[1].Value : null;

    /// <summary>A new short id of <paramref name="tool"/>.</summary>
    public static string NewSid(string tool) => $"{tool}-{Guid.NewGuid():N}"[..(tool.Length + 9)];

    public static string RecordPath(string sid, string? home = null) => Path.Combine(Dir(home), sid + ".json");

    public static string EventLog(string sid, string? home = null) => Path.Combine(Dir(home), sid + ".jsonl");

    /// <summary>The job folder of the session: its temporary files (<c>CLAUDE_JOB_DIR</c> of a Claude session).</summary>
    public static string JobDir(string sid, string? home = null) => Path.Combine(Dir(home), sid + ".job");

    /// <summary>The marker of a console that shows the session: <c>{"pid"}</c> of <c>aiflow session-view</c>.</summary>
    public static string ViewMarker(string sid, string? home = null) => Path.Combine(Dir(home), sid + ".view");

    public static JsonObject? Read(string sid, string? home = null)
    {
        if (ToolOf(sid) is null)
        {
            return null;
        }

        try
        {
            return PyJson.Read(RecordPath(sid, home)) as JsonObject;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static void Write(JsonObject record, string? home = null)
    {
        Directory.CreateDirectory(Dir(home));
        PyJson.Write(RecordPath(Py.Str(record["sid"]), home), record);
    }

    /// <summary>
    /// Changes the record under a lock between processes (the host, the queue and the commands write it); null when
    /// there is no record.
    /// </summary>
    public static JsonObject? Update(string sid, Action<JsonObject> change, string? home = null)
    {
        var gate = new FileLock(RecordPath(sid, home) + ".lock");
        var held = gate.Acquire(5);
        try
        {
            var record = Read(sid, home);
            if (record is null)
            {
                return null;
            }

            change(record);
            Write(record, home);
            return record;
        }
        finally
        {
            if (held)
            {
                gate.Release();
            }
        }
    }

    /// <summary>Every record.</summary>
    public static List<JsonObject> All(string? home = null)
    {
        var dir = Dir(home);
        if (!Directory.Exists(dir))
        {
            return [];
        }

        var list = new List<JsonObject>();
        foreach (var path in Directory.EnumerateFiles(dir, "*.json"))
        {
            if (Read(Path.GetFileNameWithoutExtension(path), home) is { } record)
            {
                list.Add(record);
            }
        }

        return list;
    }

    /// <summary>Removes the record, its event log, job folder and markers.</summary>
    public static bool Remove(string sid, string? home = null)
    {
        if (ToolOf(sid) is null)
        {
            return false;
        }

        var gone = false;
        foreach (var path in new[] { RecordPath(sid, home), EventLog(sid, home), ViewMarker(sid, home), RecordPath(sid, home) + ".lock" })
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                    gone = true;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }

        try
        {
            if (Directory.Exists(JobDir(sid, home)))
            {
                Directory.Delete(JobDir(sid, home), recursive: true);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }

        return gone;
    }

    /// <summary>
    /// The entry of the session map (the shape of <c>claude agents --json</c>): <c>id</c> the short id,
    /// <c>sessionId</c> the thread of the CLI, <c>pid</c> the host, <c>status</c> and <c>state</c> by the record.
    /// </summary>
    public static JsonObject Entry(JsonObject record)
    {
        var status = Py.AsString(record["status"]) ?? Idle;
        var entry = new JsonObject
        {
            ["id"] = record["sid"]?.DeepClone(),
            ["name"] = record["name"]?.DeepClone(),
            ["sessionId"] = record["thread_id"]?.DeepClone(),
            ["cwd"] = record["cwd"]?.DeepClone(),
            ["tool"] = record["tool"]?.DeepClone(),
            // the last change, as in `claude agents`: the end of the last turn, else its start
            ["updatedAt"] = (status == Running ? null : record["ended_at"])?.DeepClone()
                ?? record["turn_at"]?.DeepClone() ?? record["started_at"]?.DeepClone(),
            ["status"] = status == Running ? "busy" : "idle",
            ["state"] = status switch
            {
                Running => "working",
                Failed => "blocked",
                Stopped => "stopped",
                _ => "done",
            },
        };
        if (status == Running && Py.Int(record["pid"]) is { } pid)
        {
            entry["pid"] = pid;
        }
        else if (status is Idle or Failed && Py.Int(record["pid"]) is { } last)
        {
            entry["pid"] = last; // a live session for the queue: it waits for its next turn
        }

        if (status == Failed && Py.Truthy(record["error"]))
        {
            entry["error"] = record["error"]!.DeepClone();
        }

        if (Py.Truthy(record["model"]))
        {
            entry["model"] = record["model"]!.DeepClone();
        }

        return entry;
    }

    /// <summary>Appends one line to the event log.</summary>
    public static void Append(string sid, string line, string? home = null)
    {
        Directory.CreateDirectory(Dir(home));
        using var stream = new FileStream(EventLog(sid, home), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        var bytes = Encoding.UTF8.GetBytes(line.TrimEnd('\r', '\n') + "\n");
        stream.Write(bytes);
    }

    /// <summary>The JSON lines of the event log (lines that are not JSON are left out).</summary>
    public static IEnumerable<JsonObject> Events(string sid, string? home = null)
    {
        var path = EventLog(sid, home);
        if (!File.Exists(path))
        {
            yield break;
        }

        List<string> lines;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            lines = [];
            while (reader.ReadLine() is { } line)
            {
                lines.Add(line);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var line in lines)
        {
            if (Parse(line) is { } o)
            {
                yield return o;
            }
        }
    }

    /// <summary>A line of the event log as a JSON object, or null.</summary>
    public static JsonObject? Parse(string line)
    {
        if (!line.StartsWith('{'))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(line) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>One event of the log as a line for a person (null: nothing to show).</summary>
    public static string? Render(JsonObject e)
    {
        if (Py.AsString(e["aiflow"]) == "turn")
        {
            var prompt = Py.AsString(e["prompt"]);
            return prompt is null ? "── turn ──" : "── turn ──\n> " + Transcripts.Head(prompt, 600);
        }

        var item = e["item"] as JsonObject;
        return Py.AsString(e["type"]) switch
        {
            "item.completed" => Py.AsString(item?["type"]) switch
            {
                "agent_message" => Py.AsString(item?["text"]),
                "command_execution" => "$ " + Py.AsString(item?["command"]) + (Py.Int(item?["exit_code"]) is { } code and not 0 ? $"  (exit {code})" : string.Empty),
                "file_change" => "✎ " + string.Join(", ", (item?["changes"] as JsonArray ?? []).OfType<JsonObject>().Select(c => Py.AsString(c["path"]))),
                "mcp_tool_call" => $"⚙ {Py.AsString(item?["server"])}.{Py.AsString(item?["tool"])}",
                "web_search" => "🔎 " + Py.AsString(item?["query"]),
                "error" => "! " + Py.AsString(item?["message"]),
                _ => null,
            },
            "turn.failed" => "! " + (Py.AsString((e["error"] as JsonObject)?["message"]) ?? "turn failed"),
            "error" => "! " + Py.AsString(e["message"]),
            _ => null,
        };
    }

    /// <summary>The last message of the agent, cut to <paramref name="limit"/> characters (<c>LastWords</c>).</summary>
    public static string LastWords(string sid, int limit = 420)
    {
        string? last = null;
        foreach (var e in Events(sid))
        {
            if (Py.AsString(e["type"]) == "item.completed" && e["item"] is JsonObject item
                && Py.AsString(item["type"]) == "agent_message" && Py.AsString(item["text"]) is { Length: > 0 } text)
            {
                last = text;
            }
        }

        return last is null ? string.Empty : Transcripts.Head(last.Trim(), limit);
    }

    /// <summary>
    /// The usage of the session from its event log (<c>turn.completed.usage</c>), in the shape of
    /// <c>Transcripts.Usage</c>: <c>models</c> → model → <c>input</c>, <c>output</c>, <c>cache_read</c>,
    /// <c>cache_write</c>. The model of a turn is the one of the aiflow line before it.
    /// </summary>
    public static MeterTotals? Totals(string sid)
    {
        var models = new JsonObject();
        string model = Py.AsString(Read(sid)?["model"]) ?? "default";
        string? lastModel = null;
        long lastInput = 0;
        long tokens = 0;
        foreach (var e in Events(sid))
        {
            if (Py.AsString(e["aiflow"]) == "turn" && Py.AsString(e["model"]) is { Length: > 0 } m)
            {
                model = m;
            }

            if (Py.AsString(e["type"]) != "turn.completed" || e["usage"] is not JsonObject u)
            {
                continue;
            }

            var cached = Usage.Int(u["cached_input_tokens"]);
            var input = Math.Max(0, Usage.Int(u["input_tokens"]) - cached);
            var output = Usage.Int(u["output_tokens"]);
            var write = Usage.Int(u["cache_write_input_tokens"]);
            var row = models[model] as JsonObject ?? new JsonObject { ["input"] = 0L, ["output"] = 0L, ["cache_read"] = 0L, ["cache_write"] = 0L };
            row["input"] = Usage.Int(row["input"]) + input;
            row["output"] = Usage.Int(row["output"]) + output;
            row["cache_read"] = Usage.Int(row["cache_read"]) + cached;
            row["cache_write"] = Usage.Int(row["cache_write"]) + write;
            models[model] = row;
            tokens += input + output + write;
            lastModel = model;
            lastInput = input + cached + write;
        }

        return models.Count == 0 ? null : new MeterTotals(models, lastModel, lastInput, tokens);
    }

    [GeneratedRegex(@"^([a-z][a-z0-9]{1,30})-([0-9a-f]{8})$")]
    private static partial Regex SidRegex();
}
