using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// The sessions of the agent CLIs, which aiflow hosts. One record per session,
/// <c>&lt;home&gt;/sessions/hosted/&lt;sid&gt;.json</c>: <c>{ sid, tool, thread_id, name, root, cwd, pid, status, error,
/// started_at, turn_at, … }</c>, <c>status</c> one of <c>running</c>, <c>idle</c>, <c>failed</c>, <c>stopped</c>. The
/// short id is <c>&lt;tool&gt;-&lt;8 hex&gt;</c>: the prefix names the owner. An id without a prefix is a background session
/// of Claude Code that an older aiflow started.
/// Beside the record: the event log <c>&lt;sid&gt;.jsonl</c> (the JSON events of the CLI, and before each turn a line
/// <c>{"aiflow":"turn", …}</c> of aiflow) and the job folder <c>&lt;sid&gt;.job</c>.
/// </summary>
public static partial class HostedSessions
{
    public const string Running = "running";

    public const string Idle = "idle";

    public const string Failed = "failed";

    public const string Stopped = "stopped";

    /// <summary>A session of a holder waits for an answer (a permission or a question): <c>waiting_for</c> says what.</summary>
    public const string Waiting = "waiting";

    /// <summary>
    /// The mark of a <see cref="Failed"/> record whose process died in a turn: the queue resumes the session. Without it the
    /// CLI or the holder told an error, and the session waits for a human.
    /// </summary>
    public const string CrashedMark = "crashed";

    /// <summary>The folder of the records.</summary>
    public static string Dir(string? home = null) => Path.Combine(home ?? AiflowPaths.Home(), "sessions", "hosted");

    /// <summary>
    /// The tool of a hosted short id (<c>codex-1a2b3c4d</c> → <c>codex</c>, <c>custom-mycli-1a2b3c4d</c> →
    /// <c>custom-mycli</c>); null for any other id.
    /// </summary>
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
            return AiflowJson.Read(RecordPath(sid, home)) as JsonObject;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public static void Write(JsonObject record, string? home = null)
    {
        Directory.CreateDirectory(Dir(home));
        AiflowJson.Write(RecordPath(JsonRead.Str(record["sid"]), home), record);
    }

    /// <summary>How long a change waits for the lock of the record.</summary>
    public const double LockWaitSeconds = 15;

    /// <summary>
    /// Changes the record under a lock between processes (the host, the holder, the queue and the commands write it); null
    /// when there is no record. An <see cref="AiflowError"/>: the record stayed busy, nothing is written.
    /// </summary>
    public static JsonObject? Update(string sid, Action<JsonObject> change, string? home = null, double waitSeconds = LockWaitSeconds) =>
        UpdateIf(sid, r =>
        {
            change(r);
            return true;
        }, home, waitSeconds);

    /// <summary><see cref="Update"/> that writes only when <paramref name="change"/> returns true; the record in both cases.</summary>
    public static JsonObject? UpdateIf(string sid, Func<JsonObject, bool> change, string? home = null, double waitSeconds = LockWaitSeconds)
    {
        if (ToolOf(sid) is null)
        {
            return null;
        }

        var path = RecordPath(sid, home);
        var gate = new FileLock(path + ".lock");
        try
        {
            if (!gate.Acquire(waitSeconds))
            {
                throw Busy(sid, null);
            }

            if (Read(sid, home) is not { } record)
            {
                return File.Exists(path) ? throw Busy(sid, null) : null;
            }

            if (change(record))
            {
                Write(record, home);
            }

            return record;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw Busy(sid, e.Message);
        }
        finally
        {
            Release(gate);
        }
    }

    /// <summary><see cref="Update"/> that a caller can skip: null also when the record is busy.</summary>
    public static JsonObject? TryUpdate(string sid, Action<JsonObject> change, string? home = null, double waitSeconds = LockWaitSeconds)
    {
        try
        {
            return Update(sid, change, home, waitSeconds);
        }
        catch (AiflowError)
        {
            return null;
        }
    }

    private static AiflowError Busy(string sid, string? why) => new(
        Lang.L($"запись сессии {sid} занята другим процессом", $"another process keeps the record of session {sid} busy")
        + (why is null ? string.Empty : ": " + why));

    private static void Release(FileLock gate)
    {
        try
        {
            gate.Release();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // the change is written, and the lock is free again when this process ends
        }
    }

    // the parsed records of each folder by full path, with the write time and the length that the file had before the
    // read. A pass builds a new map and publishes it whole, so a map that another thread reads never changes
    private static readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, Parsed>> Cache = new(StringComparer.Ordinal);

    private sealed record Parsed(DateTime Written, long Length, JsonObject Record);

    /// <summary>
    /// Every record. A file is parsed again only when its write time or length changed: a record is written whole (a
    /// temporary file, then a rename), so both come from the listing of the folder. The objects are shared between the
    /// calls and the threads: a caller reads them and must not change them (<see cref="Update"/> reads its own copy).
    /// </summary>
    public static List<JsonObject> All(string? home = null)
    {
        var dir = Path.GetFullPath(Dir(home));
        var folder = new DirectoryInfo(dir);
        if (!folder.Exists)
        {
            Cache.TryRemove(dir, out _);
            return [];
        }

        var known = Cache.GetValueOrDefault(dir);
        var next = new Dictionary<string, Parsed>(StringComparer.Ordinal);
        var list = new List<JsonObject>();
        foreach (var file in folder.EnumerateFiles("*.json"))
        {
            // the time and the length from before the read: a write after them changes the key of the next pass
            var (path, written, length) = (file.FullName, file.LastWriteTimeUtc, file.Length);
            if (known?.GetValueOrDefault(path) is not { } parsed || parsed.Written != written || parsed.Length != length)
            {
                if (Read(Path.GetFileNameWithoutExtension(file.Name), home) is not { } record)
                {
                    continue;
                }

                parsed = new Parsed(written, length, record);
            }

            next[path] = parsed;
            list.Add(parsed.Record);
        }

        Cache[dir] = next;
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
    /// The entry of the session map: <c>id</c> the short id, <c>sessionId</c> the thread of the CLI, <c>pid</c> the host,
    /// <c>status</c> and <c>state</c> (<c>working</c>, <c>blocked</c>, <c>done</c>, <c>stopped</c>, <c>failed</c>) by the record.
    /// </summary>
    public static JsonObject Entry(JsonObject record)
    {
        var status = JsonRead.AsString(record["status"]) ?? Idle;
        var crashed = JsonRead.Truthy(record[CrashedMark]);
        var entry = new JsonObject
        {
            ["id"] = record["sid"]?.DeepClone(),
            ["name"] = record["name"]?.DeepClone(),
            ["sessionId"] = record["thread_id"]?.DeepClone(),
            ["cwd"] = record["cwd"]?.DeepClone(),
            ["tool"] = record["tool"]?.DeepClone(),
            // the last change: the end of the last turn, else its start
            ["updatedAt"] = (status == Running ? null : record["ended_at"])?.DeepClone()
                ?? record["turn_at"]?.DeepClone() ?? record["started_at"]?.DeepClone(),
            ["turnAt"] = record["turn_at"]?.DeepClone(), // the start of the last turn, also of the one that runs
            ["status"] = status == Running ? "busy" : "idle",
            ["state"] = status switch
            {
                Running => "working",
                Failed when crashed => "failed",
                Failed or Waiting => "blocked",
                Stopped => "stopped",
                _ => "done",
            },
        };
        if (status is Running or Waiting && JsonRead.Int(record["pid"]) is { } pid)
        {
            entry["pid"] = pid;
        }
        else if (status is Idle or Failed && !crashed && JsonRead.Int(record["pid"]) is { } last)
        {
            entry["pid"] = last; // a live session for the queue: it waits for its next turn
        }

        if (status == Waiting && record["waiting_for"] is JsonObject waiting)
        {
            // what the session asks, as Claude Code's `waitingFor`
            var options = (waiting["options"] as JsonArray ?? []).Select(o => JsonRead.Str(o)).Where(o => o.Length > 0).ToList();
            entry["waitingFor"] = JsonRead.Str(waiting["text"]) + (options.Count > 0 ? " [" + string.Join(" / ", options) + "]" : string.Empty);
            if (JsonRead.AsString(waiting["kind"]) == "question")
            {
                entry["question"] = JsonRead.Str(waiting["text"]); // the card of the chat: only the user answers it
            }
        }

        if (status == Failed && JsonRead.Truthy(record["error"]))
        {
            entry["error"] = record["error"]!.DeepClone();
        }

        if (JsonRead.Truthy(record["model"]))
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

    /// <summary>The lines of the conversation of the session, read by the reader of its CLI.</summary>
    public static IEnumerable<HostedLine> Lines(string sid, string? home = null) =>
        Reader(sid, home).Lines(Logged(sid, home));

    /// <summary>The reader of the log of the session: by the format of its record, else by its CLI.</summary>
    public static HostedEvents Reader(string sid, string? home = null) =>
        Read(sid, home) is { } record ? HostedEvents.For(record) : HostedEvents.ForSid(sid);

    /// <summary>The log in the unified format (<see cref="HolderEvents"/>) of the session.</summary>
    public static bool Unified(string sid, string? home = null) => HolderEvents.IsFormat(Read(sid, home));

    /// <summary>
    /// Whether the panel shows the session as a chat: a hosted session whose record has the log in the unified format
    /// (a session in the holder); any other id (Claude Code, an agent-host CLI) is false.
    /// </summary>
    public static bool Chat(string? sid, string? home = null) => ToolOf(sid) is not null && Unified(sid!, home);

    /// <summary>
    /// The <c>previous</c> of a session that replaces <paramref name="sid"/>: that one, or without a message in it, the
    /// one that it has replaced itself.
    /// </summary>
    public static string? Past(string sid, string? home = null) =>
        Events(sid, home).Any(e => JsonRead.AsString(e["kind"]) == "user") ? sid : JsonRead.AsString(Read(sid, home)?["previous"]);

    // the events to read: a unified log keeps each id only at its last line
    private static IEnumerable<JsonObject> Logged(string sid, string? home) =>
        Unified(sid, home) ? HolderEvents.Latest(Events(sid, home)) : Events(sid, home);

    /// <summary>The lines of the session for a person (<see cref="HostedLine.Show"/>).</summary>
    public static IEnumerable<string> Shown(string sid, string? home = null) => Lines(sid, home).Select(l => l.Show).OfType<string>();

    /// <summary>The last message of the agent, cut to <paramref name="limit"/> characters (<c>LastWords</c>).</summary>
    public static string LastWords(string sid, int limit = 420)
    {
        var last = Lines(sid).LastOrDefault(l => l.Who == "assistant" && l.Talk is { Length: > 0 })?.Talk;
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
        string? lastModel = null;
        long lastInput = 0;
        long tokens = 0;
        foreach (var (_, model, _, u) in TurnUsages(sid))
        {
            var row = models[model] as JsonObject ?? new JsonObject { ["input"] = 0L, ["output"] = 0L, ["cache_read"] = 0L, ["cache_write"] = 0L };
            foreach (var (kind, value) in u)
            {
                row[kind] = Usage.Int(row[kind]) + Usage.Int(value);
            }

            models[model] = row;
            var (input, output, cached, write) =
                (Usage.Int(u["input"]), Usage.Int(u["output"]), Usage.Int(u["cache_read"]), Usage.Int(u["cache_write"]));
            tokens += input + output + write;
            lastModel = model;
            lastInput = input + cached + write;
        }

        return models.Count == 0 ? null : new MeterTotals(models, lastModel, lastInput, tokens);
    }

    /// <summary>
    /// The usage of the session for the task line (<c>Transcripts.Usage</c>): the token kinds, <c>model</c>,
    /// <c>models</c> (each with <c>cycles</c>), <c>cycles</c> (one per finished turn), <c>sub_cycles</c> 0 and, with
    /// <paramref name="step"/>, <c>steps</c>. A turn counts once: its id <c>&lt;sid&gt;:turn&lt;n&gt;</c> goes into
    /// <paramref name="seen"/>. Null without an event log.
    /// </summary>
    public static JsonObject? TurnUsage(string sid, ISet<string>? seen = null, Func<string?, string?>? step = null)
    {
        if (!File.Exists(EventLog(sid)))
        {
            return null;
        }

        var models = new JsonObject();
        var steps = new JsonObject();
        foreach (var (n, model, at, u) in TurnUsages(sid))
        {
            if (seen is not null && !seen.Add($"{sid}:turn{n}"))
            {
                continue;
            }

            if (step?.Invoke(at) is { } key)
            {
                if (steps[key] is not JsonObject s)
                {
                    steps[key] = s = new JsonObject { ["cycles"] = 0L, ["sub"] = 0L };
                }

                s["cycles"] = Usage.Int(s["cycles"]) + 1;
            }

            if (models[model] is not JsonObject m)
            {
                models[model] = m = Usage.Zero();
            }

            foreach (var (kind, value) in u)
            {
                m[kind] = Usage.Int(m[kind]) + Usage.Int(value);
            }

            m["cycles"] = Usage.Int(m["cycles"]) + 1;
        }

        var result = new JsonObject();
        foreach (var k in Usage.TokenKinds)
        {
            result[k] = models.Sum(p => Usage.Int((p.Value as JsonObject)?[k]));
        }

        result["model"] = Usage.MaxBy(models, "output");
        result["models"] = models;
        result["cycles"] = models.Sum(p => Usage.Int((p.Value as JsonObject)?["cycles"]));
        result["sub_cycles"] = 0L;
        if (step is not null)
        {
            result["steps"] = steps;
        }

        return result;
    }

    // the finished turns with usage: the number of the turn (its aiflow line), the model, the start of the turn and the
    // usage in our kinds (input without the cached part)
    private static IEnumerable<(int N, string Model, string? At, JsonObject Usage)> TurnUsages(string sid)
    {
        var model = JsonRead.AsString(Read(sid)?["model"]) ?? "default";
        var reader = Reader(sid);
        var unified = Unified(sid);
        string? at = null;
        var n = 0;
        JsonObject? steps = null; // a unified log: the usage of the steps of the open turn, given at its end
        foreach (var e in Logged(sid, null))
        {
            // a unified log can begin with the lines of the CLI of an older session (MixedEvents): those are read below
            if (unified && MixedEvents.Unified(e))
            {
                switch (JsonRead.AsString(e["kind"]))
                {
                    case "turn_start":
                        n = (int)(JsonRead.Int(e["turn"]) ?? n + 1);
                        at = JsonRead.AsString(e["at"]);
                        steps = null;
                        if (JsonRead.AsString(e["model"]) is { Length: > 0 } m)
                        {
                            model = m;
                        }

                        break;
                    case "turn_end" when steps is not null:
                        yield return (n, model, at, steps);
                        steps = null;
                        break;
                    default:
                        if (reader.Usage(e) is { } step)
                        {
                            steps ??= new JsonObject { ["input"] = 0L, ["output"] = 0L, ["cache_read"] = 0L, ["cache_write"] = 0L };
                            foreach (var (kind, value) in step)
                            {
                                steps[kind] = Usage.Int(steps[kind]) + Usage.Int(value);
                            }
                        }

                        break;
                }

                continue;
            }

            if (JsonRead.AsString(e["aiflow"]) == "turn")
            {
                n++;
                reader.NewTurn(); // a turn that ended without its last step leaves no usage to the next one
                at = JsonRead.AsString(e["prompt_at"]);
                if (JsonRead.AsString(e["model"]) is { Length: > 0 } m)
                {
                    model = m;
                }

                continue;
            }

            if (reader.Usage(e) is { } usage)
            {
                yield return (n, model, at, usage);
            }
        }
    }

    /// <summary>
    /// The conversation of the session for reading, in the shape of <c>Transcripts.Messages</c>: the prompt of each
    /// turn (<c>user</c>), the messages of the agent (<c>assistant</c>), the commands, patches, MCP calls and web
    /// searches in one line (<c>tool</c>). The time of a message is the start of its turn.
    /// </summary>
    public static List<JsonObject> Conversation(string sid)
    {
        var output = new List<JsonObject>();
        JsonNode? at = null;
        void Add(string who, string? text)
        {
            if (text is { } t && t.Trim().Length > 0)
            {
                output.Add(new JsonObject { ["who"] = who, ["at"] = at?.DeepClone(), ["text"] = Transcripts.Cut(t.Trim()) });
            }
        }

        var reader = Reader(sid);
        void Take(IEnumerable<HostedLine> lines, JsonObject? turn)
        {
            foreach (var line in lines)
            {
                if (line.Who == "user" && turn is not null)
                {
                    // the lines still open before it keep the time of their turn
                    at = (MixedEvents.Unified(turn) ? turn["at"] : turn["prompt_at"])?.DeepClone();
                }

                if (line.Who != "error")
                {
                    Add(line.Who, line.Talk);
                }
            }
        }

        foreach (var e in Logged(sid, null))
        {
            // a unified log can begin with the lines of the CLI of an older session (MixedEvents)
            var turn = MixedEvents.Unified(e) ? JsonRead.AsString(e["kind"]) == "turn_start" : JsonRead.AsString(e["aiflow"]) == "turn";
            Take(reader.Feed(e), turn ? e : null);
        }

        Take(reader.Flush(), null);
        return output;
    }

    // the tool may have dashes (a CLI the user added: custom-mycli-1a2b3c4d → custom-mycli)
    [GeneratedRegex(@"^([a-z][a-z0-9]{1,30}(?:-[a-z0-9]+)*)-([0-9a-f]{8})$")]
    private static partial Regex SidRegex();
}
