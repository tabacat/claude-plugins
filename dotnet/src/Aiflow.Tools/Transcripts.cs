using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;
using IOPath = System.IO.Path;

namespace Aiflow.Tools;

/// <summary>One message with usage of a Claude transcript: the model, the API usage and the time stamp.</summary>
public sealed record SessionMessage(string Model, JsonObject Usage, string? At);

/// <summary>
/// Claude Code transcripts (<c>~/.claude/projects/*/&lt;session&gt;.jsonl</c> and the subagent logs next to them): usage,
/// the conversation for reading, background commands, the path and the age (<c>aiflow_usage.py</c>). The Claude folder
/// is <c>CLAUDE_CONFIG_DIR</c> or <c>~/.claude</c>, read at each call.
/// </summary>
public static partial class Transcripts
{
    /// <summary><c>MESSAGE_CHARS</c>: a longer message is cut (a task text can be huge, the panel shows the conversation).</summary>
    public const int MessageChars = 20_000;

    private static readonly TimeSpan IndexTtl = TimeSpan.FromSeconds(5);
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);
    private static readonly ConcurrentDictionary<string, (DateTime MTime, IReadOnlyDictionary<string, SessionMessage> Messages)> UsageCache = new();
    private static readonly ConcurrentDictionary<string, (long At, TimeProvider Clock, Dictionary<string, List<string>> Index)> Index = new();

    private static readonly string[] ToolLineKeys =
        ["description", "command", "file_path", "filePath", "path", "pattern", "url", "query", "prompt", "code"];

    /// <summary>Drops the usage cache by file and the transcript index (for tests).</summary>
    public static void ForgetCaches()
    {
        UsageCache.Clear();
        Index.Clear();
        SessionMeter.Forget();
    }

    /// <summary>
    /// <c>session_messages</c>: every message with usage of a Claude session and its subagents: id → message.
    /// <paramref name="since"/>: logs not changed since then are skipped, they hold no later messages.
    /// </summary>
    public static OrderedDictionary<string, SessionMessage> SessionMessages(string? sessionId, DateTimeOffset? since = null,
        TimeProvider? clock = null)
    {
        var output = new OrderedDictionary<string, SessionMessage>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(sessionId))
        {
            return output;
        }

        foreach (var path in SessionFiles(sessionId, clock))
        {
            try
            {
                if (since is { } s && MTime(path) < s.UtcDateTime)
                {
                    continue;
                }

                foreach (var (id, message) in FileMessages(path))
                {
                    output[id] = message;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }

        return output;
    }

    /// <summary>Every transcript file of a session: its main logs, then their subagent logs (from the cached index).</summary>
    internal static List<string> SessionFiles(string sessionId, TimeProvider? clock = null)
    {
        if (Sessions.HostedSessions.ToolOf(sessionId) is not null)
        {
            // a session aiflow hosts: its event log is the only file
            var log = Sessions.HostedSessions.EventLog(sessionId);
            return File.Exists(log) ? [log] : [];
        }

        var files = TranscriptFiles(sessionId, clock);
        foreach (var main in files.ToList())
        {
            var sub = IOPath.Combine(main[..^6], "subagents");
            try
            {
                files.AddRange(Directory.GetFileSystemEntries(sub)
                    .Where(p => IOPath.GetFileName(p).EndsWith(".jsonl", StringComparison.Ordinal))
                    .Order(StringComparer.Ordinal));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }

        return files;
    }

    /// <summary>The messages with usage of one transcript file, cached by its write time.</summary>
    internal static IReadOnlyDictionary<string, SessionMessage> MessagesOf(string path) => FileMessages(path);

    /// <summary><c>message_usage</c>: the usage of an API message → ours (input, output, cache_read, cache_write, cache_write_1h).</summary>
    public static JsonObject MessageUsage(JsonObject u) => new()
    {
        ["input"] = Tools.Usage.Int(u["input_tokens"]),
        ["output"] = Tools.Usage.Int(u["output_tokens"]),
        ["cache_read"] = Tools.Usage.Int(u["cache_read_input_tokens"]),
        ["cache_write"] = Tools.Usage.Int(u["cache_creation_input_tokens"]),
        ["cache_write_1h"] = Tools.Usage.Int((Py.Or(u["cache_creation"], null) as JsonObject)?["ephemeral_1h_input_tokens"]),
    };

    /// <summary><c>last_words</c>: the start of the session's last message: where it stopped and what it waits for.</summary>
    public static string LastWords(string? sessionId, int limit = 420)
    {
        if (Sessions.HostedSessions.ToolOf(sessionId) is not null)
        {
            return Sessions.HostedSessions.LastWords(sessionId!, limit);
        }

        if (string.IsNullOrEmpty(sessionId) || MainFiles(sessionId) is not [var file, ..] || Tail(file, 400_000) is not { } tail)
        {
            return string.Empty;
        }

        foreach (var line in Enumerable.Reverse(Py.SplitLines(tail)))
        {
            if (!PyJson.TryParse(line, out var node) || node is not JsonObject obj || obj["message"] is not JsonObject msg
                || Py.AsString(obj["type"]) != "assistant" || Py.Truthy(obj["isSidechain"]))
            {
                continue;
            }

            var parts = msg["content"] as JsonArray ?? [];
            var text = string.Join(" ", parts.OfType<JsonObject>()
                .Where(b => Py.AsString(b["type"]) == "text")
                .Select(b => Py.Truthy(b["text"]) ? Py.Str(b["text"]) : string.Empty));
            text = Spaces().Replace(text, " ").Trim();
            if (text.Length > 0)
            {
                return CodePoints(text) <= limit ? text : Head(text, limit - 1).TrimEnd() + "…";
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// <c>transcript_usage</c>: the session's usage by model, with its subagents. <paramref name="seen"/> holds ids of
    /// messages counted in other sessions of the task (a resumed session copies the history of the previous one).
    /// <c>cycles</c> are the model cycles of the session itself, <c>sub_cycles</c> of its subagents. With
    /// <paramref name="step"/> ("message time → board step") the answer has <c>steps</c>:
    /// <c>{step: {"cycles": of the session, "sub": of the subagents}}</c>.
    /// </summary>
    public static JsonObject? Usage(string sessionId, ISet<string>? seen = null, Func<string?, string?>? step = null)
    {
        if (Sessions.HostedSessions.ToolOf(sessionId) is not null)
        {
            return Sessions.HostedSessions.TurnUsage(sessionId, seen, step); // a hosted session: its event log
        }

        var files = MainFiles(sessionId);
        if (files.Count == 0)
        {
            return null;
        }

        files.AddRange(Glob(sessionId, "subagents", "*.jsonl"));
        var models = new JsonObject();
        var main = new JsonObject();
        var steps = new JsonObject();
        for (var i = 0; i < files.Count; i++)
        {
            IReadOnlyDictionary<string, SessionMessage> messages;
            try
            {
                messages = FileMessages(files[i]);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            var fu = new JsonObject();
            foreach (var (id, (model, u, at)) in messages)
            {
                if (seen is not null && !seen.Add(id))
                {
                    continue;
                }

                if (step?.Invoke(at) is { } key)
                {
                    var s = steps[key] as JsonObject;
                    if (s is null)
                    {
                        steps[key] = s = new JsonObject { ["cycles"] = 0L, ["sub"] = 0L };
                    }

                    var field = i == 0 ? "cycles" : "sub";
                    s[field] = Tools.Usage.Int(s[field]) + 1;
                }

                if (fu[model] is not JsonObject m)
                {
                    fu[model] = m = Tools.Usage.Zero();
                }

                foreach (var (kind, value) in MessageUsage(u))
                {
                    m[kind] = Tools.Usage.Int(m[kind]) + Tools.Usage.Int(value);
                }

                m["cycles"] = Tools.Usage.Int(m["cycles"]) + 1;
            }

            Tools.Usage.Add(models, fu);
            if (i == 0)
            {
                main = fu;
            }
        }

        var result = new JsonObject();
        foreach (var k in Tools.Usage.TokenKinds)
        {
            result[k] = models.Sum(p => Tools.Usage.Int((p.Value as JsonObject)?[k]));
        }

        var cycles = main.Sum(p => Tools.Usage.Int((p.Value as JsonObject)?["cycles"]));
        result["model"] = Tools.Usage.MaxBy(main, "output");
        result["models"] = models;
        result["cycles"] = cycles;
        result["sub_cycles"] = models.Sum(p => Tools.Usage.Int((p.Value as JsonObject)?["cycles"])) - cycles;
        if (step is not null)
        {
            result["steps"] = steps;
        }

        return result;
    }

    /// <summary><c>transcript_age_minutes</c>: minutes since the session last wrote its transcript; null without one.</summary>
    public static double? AgeMinutes(string? sessionId, TimeProvider? clock = null)
    {
        if (string.IsNullOrEmpty(sessionId))
        {
            return null;
        }

        var times = new List<DateTime>();
        var paths = Sessions.HostedSessions.ToolOf(sessionId) is null ? MainFiles(sessionId) : SessionFiles(sessionId);
        foreach (var path in paths)
        {
            try
            {
                times.Add(MTime(path));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }

        return times.Count > 0 ? (Time.Now(clock).UtcDateTime - times.Max()).TotalSeconds / 60 : null;
    }

    /// <summary><c>transcript_written_at</c>: when the session last wrote its transcript (ISO, UTC); null without one.</summary>
    public static string? WrittenAt(string? sessionId, TimeProvider? clock = null) =>
        AgeMinutes(sessionId, clock) is { } age ? Time.Iso(Time.Now(clock) - TimeSpan.FromMinutes(age)) : null;

    /// <summary><c>transcript_path</c>: the session's transcript; of several, the one written last.</summary>
    public static string? Path(string? sessionId)
    {
        if (string.IsNullOrEmpty(sessionId) || Sessions.HostedSessions.ToolOf(sessionId) is not null)
        {
            return null;
        }

        string? best = null;
        var latest = DateTime.MinValue;
        foreach (var path in MainFiles(sessionId))
        {
            var mtime = MTime(path);
            if (best is null || mtime > latest)
            {
                (best, latest) = (path, mtime);
            }
        }

        return best;
    }

    /// <summary>
    /// <c>pending_background</c>: the session's background Bash commands it was not yet told the end of:
    /// <c>[{id, output, command}]</c>. The session learns the end from a <c>&lt;task-notification&gt;</c>, a stopped
    /// one from the answer of <c>TaskStop</c>; both name the task id.
    /// </summary>
    public static List<JsonObject> PendingBackground(string? sessionId)
    {
        if (Path(sessionId) is not { } path)
        {
            return [];
        }

        var commands = new Dictionary<string, string>(StringComparer.Ordinal);
        var started = new OrderedDictionary<string, JsonObject>(StringComparer.Ordinal);
        var done = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            foreach (var line in ReadLines(path))
            {
                if (!line.Contains("tool_use", StringComparison.Ordinal) && !line.Contains("task-id", StringComparison.Ordinal)
                    && !line.Contains("TaskStop", StringComparison.Ordinal))
                {
                    continue;
                }

                if (!PyJson.TryParse(line, out var node) || node is not JsonObject row)
                {
                    continue;
                }

                var text = new StringBuilder(Py.AsString(row["type"]) == "queue-operation" ? line : string.Empty);
                var content = (Py.Or(row["message"], null) as JsonObject)?["content"];
                if (Py.AsString(content) is { } said)
                {
                    text.Append(said);
                }

                foreach (var c in (content as JsonArray ?? []).OfType<JsonObject>())
                {
                    var kind = Py.AsString(c["type"]);
                    if (kind == "tool_use")
                    {
                        var inp = Py.Or(c["input"], null) as JsonObject ?? [];
                        var name = Py.AsString(c["name"]);
                        if (name == "Bash")
                        {
                            commands[Py.Str(c["id"])] = Py.Truthy(inp["command"]) ? Py.Str(inp["command"]) : string.Empty;
                        }
                        else if (name == "TaskStop" && Py.Truthy(inp["task_id"]))
                        {
                            done.Add(Py.Str(inp["task_id"]));
                        }
                    }
                    else if (kind == "tool_result")
                    {
                        var body = c["content"] is JsonArray list
                            ? string.Join(" ", list.OfType<JsonObject>().Select(x => Py.Truthy(x["text"]) ? Py.Str(x["text"]) : string.Empty))
                            : Py.Truthy(c["content"]) ? Py.Str(c["content"]) : string.Empty;
                        var m = BackgroundStarted().Match(body);
                        if (m.Success)
                        {
                            started[m.Groups[1].Value] = new JsonObject
                            {
                                ["id"] = m.Groups[1].Value,
                                ["output"] = m.Groups[2].Value,
                                ["command"] = commands.GetValueOrDefault(Py.Str(c["tool_use_id"]), string.Empty),
                            };
                        }

                        text.Append(body);
                    }
                }

                foreach (Match m in BackgroundDone().Matches(text.ToString()))
                {
                    done.Add(m.Groups[1].Value);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        return started.Where(p => !done.Contains(p.Key)).Select(p => p.Value).ToList();
    }

    /// <summary>
    /// Whether the last turn of the session ended with an answer: its last message is a finished one of the model
    /// (<c>stop_reason</c>), not an API error, and no background command is awaited. An interrupted turn ends with a tool
    /// call, a tool result or the message nobody answered. Without a transcript: false.
    /// </summary>
    public static bool TurnFinished(string? sessionId)
    {
        if (Path(sessionId) is not { } path || Tail(path, 400_000) is not { } tail)
        {
            return false;
        }

        foreach (var line in Enumerable.Reverse(Py.SplitLines(tail)))
        {
            if (!PyJson.TryParse(line, out var node) || node is not JsonObject row || Py.Truthy(row["isSidechain"])
                || Py.Truthy(row["isMeta"]) || Py.AsString(row["type"]) is not ("user" or "assistant") || row["message"] is not JsonObject message)
            {
                continue;
            }

            if (Py.AsString(row["type"]) == "assistant")
            {
                return Py.AsString(message["stop_reason"]) is "end_turn" or "stop_sequence" && !Py.Truthy(row["isApiErrorMessage"])
                    && PendingBackground(sessionId).Count == 0;
            }

            if (Py.AsString(message["content"]) is not { } said || !LocalCommand().IsMatch(said))
            {
                return false;
            }
        }

        return false;
    }

    /// <summary><c>tool_line</c>: a tool call in one line: the name and the most telling argument.</summary>
    public static string ToolLine(string name, JsonObject args)
    {
        foreach (var key in ToolLineKeys)
        {
            if (Py.AsString(args[key]) is not { } v || string.IsNullOrWhiteSpace(v))
            {
                continue;
            }

            if (key is "file_path" or "path")
            {
                v = v.TrimEnd('\\', '/').Split('\\', '/')[^1];
            }

            var words = v.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            return $"{name}: " + Head(string.Join(" ", words), 160);
        }

        return name;
    }

    /// <summary>
    /// <c>subagent_files</c>: the subagent logs of the sessions: subagent id → path. A session the queue resumed is a
    /// new conversation with a copy of the old one's history: its agent calls lie in the old session's folder, so
    /// every session of the task is searched.
    /// </summary>
    public static Dictionary<string, string> SubagentFiles(IEnumerable<string?> sessionIds, TimeProvider? clock = null)
    {
        var output = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var sid in sessionIds)
        {
            if (string.IsNullOrEmpty(sid))
            {
                continue;
            }

            foreach (var main in TranscriptFiles(sid, clock))
            {
                foreach (var f in Matching(IOPath.Combine(main[..^6], "subagents"), "agent-", ".jsonl"))
                {
                    var name = IOPath.GetFileName(f);
                    output[name["agent-".Length..^".jsonl".Length]] = f;
                }
            }
        }

        return output;
    }

    /// <summary>
    /// <c>subagent_calls</c>: an Agent tool call → its subagent: <c>{tool_use_id: {"agent": id, "type": agent type}}</c>,
    /// from <c>agent-&lt;id&gt;.meta.json</c> next to the subagent log (<c>toolUseId</c>).
    /// </summary>
    public static Dictionary<string, JsonObject> SubagentCalls(IReadOnlyDictionary<string, string> files)
    {
        var output = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var (aid, path) in files)
        {
            var meta = PyJson.Read(path[..^".jsonl".Length] + ".meta.json") as JsonObject;
            if (meta is not null && Py.Truthy(meta["toolUseId"]))
            {
                output[Py.Str(meta["toolUseId"])] = new JsonObject { ["agent"] = aid, ["type"] = meta["agentType"]?.DeepClone() };
            }
        }

        return output;
    }

    /// <summary>
    /// <c>transcript_messages</c>: the conversation of a Claude session for reading: messages of the person and the
    /// queue, model answers, tool calls in one line, without thinking and tool output. <paramref name="related"/>: the
    /// other sessions of the task, whose folders hold subagent logs of the copied history. → (the last
    /// <paramref name="limit"/> messages, the total).
    /// </summary>
    public static (List<JsonObject> Messages, int Total) Messages(string? sessionId, int limit = 400,
        IEnumerable<string?>? related = null)
    {
        if (Sessions.HostedSessions.ToolOf(sessionId) is not null)
        {
            var hosted = Sessions.HostedSessions.Conversation(sessionId!);
            return (Py.Last(hosted, limit), hosted.Count);
        }

        if (Path(sessionId) is not { } path)
        {
            return ([], 0);
        }

        try
        {
            var output = TranscriptFile(path, SubagentCalls(SubagentFiles([sessionId, .. related ?? []])));
            return (Py.Last(output, limit), output.Count);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return ([], 0);
        }
    }

    /// <summary>
    /// <c>subagent_messages</c>: the conversation of a subagent of one of the task's sessions. → (the last
    /// <paramref name="limit"/> messages, the total, whether the log was found).
    /// </summary>
    public static (List<JsonObject> Messages, int Total, bool Found) SubagentMessages(string? agentId,
        IEnumerable<string?> sessionIds, int limit = 400)
    {
        if (!AgentId().IsMatch(agentId ?? string.Empty) || !SubagentFiles(sessionIds).TryGetValue(agentId!, out var path))
        {
            return ([], 0, false);
        }

        try
        {
            var output = TranscriptFile(path);
            return (Py.Last(output, limit), output.Count, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return ([], 0, false);
        }
    }

    /// <summary>The Claude folder: <c>CLAUDE_CONFIG_DIR</c>, else <c>~/.claude</c>.</summary>
    internal static string ClaudeDir()
    {
        var configured = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        return string.IsNullOrEmpty(configured)
            ? IOPath.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude")
            : configured;
    }

    /// <summary><c>glob("projects/*/&lt;id&gt;.jsonl")</c>: the main transcripts, ordinal order.</summary>
    internal static List<string> MainFiles(string sessionId) => Glob(sessionId + ".jsonl");

    /// <summary>The last <paramref name="bytes"/> bytes of the file as text (a cut UTF-8 sequence becomes U+FFFD); null on an error.</summary>
    internal static string? Tail(string path, int bytes)
    {
        try
        {
            using var stream = Open(path);
            stream.Seek(Math.Max(0, stream.Length - bytes), SeekOrigin.Begin);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return Utf8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary><c>text[:n]</c> by code points, as Python slices a <c>str</c>.</summary>
    internal static string Head(string text, int n)
    {
        if (n <= 0)
        {
            return string.Empty;
        }

        var count = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                i++;
            }

            if (++count == n)
            {
                return text[..(i + 1)];
            }
        }

        return text;
    }

    /// <summary><c>text[:MESSAGE_CHARS] + "\n…"</c> when the text is longer.</summary>
    internal static string Cut(string text) => CodePoints(text) > MessageChars ? Head(text, MessageChars) + "\n…" : text;

    // len(text) of a Python str
    private static int CodePoints(string text)
    {
        var n = text.Length;
        for (var i = 0; i + 1 < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && char.IsLowSurrogate(text[i + 1]))
            {
                n--;
                i++;
            }
        }

        return n;
    }

    // os.path.getmtime: a missing file raises
    private static DateTime MTime(string path)
    {
        var info = new FileInfo(path);
        return info.Exists || Directory.Exists(path)
            ? File.GetLastWriteTimeUtc(path)
            : throw new FileNotFoundException("no such file", path);
    }

    private static FileStream Open(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    // open(path, encoding="utf-8", errors="replace"), line by line (\n, \r and \r\n)
    private static IEnumerable<string> ReadLines(string path)
    {
        using var reader = new StreamReader(Open(path), Utf8, detectEncodingFromByteOrderMarks: false);
        while (reader.ReadLine() is { } line)
        {
            yield return line;
        }
    }

    // _file_msgs: {message id: (model, usage, time)} of one transcript, cached by mtime
    private static IReadOnlyDictionary<string, SessionMessage> FileMessages(string path)
    {
        var mtime = MTime(path);
        if (UsageCache.TryGetValue(path, out var cached) && cached.MTime == mtime)
        {
            return cached.Messages;
        }

        // streaming writes one message several times: the last record wins
        var perMessage = new OrderedDictionary<string, SessionMessage>(StringComparer.Ordinal);
        var i = -1;
        foreach (var line in ReadLines(path))
        {
            i++;
            if (!line.Contains("\"usage\"", StringComparison.Ordinal) || !PyJson.TryParse(line, out var node))
            {
                continue;  // without usage: not parsed, most lines are such
            }

            if (node is not JsonObject obj || obj["message"] is not JsonObject msg || msg["usage"] is not JsonObject usage)
            {
                continue;
            }

            var model = Py.Truthy(msg["model"]) ? Py.Str(msg["model"]) : "?";
            if (model == "<synthetic>")
            {
                continue;
            }

            var id = Py.Truthy(msg["id"]) ? Py.Str(msg["id"]) : $"{path}:{i}";
            perMessage[id] = new SessionMessage(model, usage, Py.AsString(obj["timestamp"]));
        }

        UsageCache[path] = (mtime, perMessage);
        return perMessage;
    }

    // _transcripts: the logs of the session in projects/*/<id>.jsonl. The folders are scanned once in a few seconds, not
    // globbed per session: a glob over hundreds of project folders per session made the daily stats take 10-20 s.
    private static List<string> TranscriptFiles(string sessionId, TimeProvider? clock)
    {
        clock ??= TimeProvider.System;
        var root = IOPath.Combine(ClaudeDir(), "projects");
        if (!Index.TryGetValue(root, out var got) || got.Clock.GetElapsedTime(got.At) > IndexTtl)
        {
            var index = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            try
            {
                foreach (var dir in Directory.GetDirectories(root).Order(StringComparer.Ordinal))
                {
                    try
                    {
                        foreach (var f in Directory.GetFiles(dir).Order(StringComparer.Ordinal))
                        {
                            var name = IOPath.GetFileName(f);
                            if (name.EndsWith(".jsonl", StringComparison.Ordinal))
                            {
                                var key = name[..^6];
                                if (!index.TryGetValue(key, out var list))
                                {
                                    index[key] = list = [];
                                }

                                list.Add(f);
                            }
                        }
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }

            got = (clock.GetTimestamp(), clock, index);
            Index[root] = got;
        }

        return got.Index.TryGetValue(sessionId, out var files) ? [.. files] : [];
    }

    // glob(projects/*/<parts>): the folders of projects/ that are not hidden, ordinal order; the last part is a file
    // name or "*.jsonl"
    private static List<string> Glob(params string[] parts)
    {
        var output = new List<string>();
        string[] dirs;
        try
        {
            dirs = Directory.GetDirectories(IOPath.Combine(ClaudeDir(), "projects"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return output;
        }

        foreach (var dir in dirs.Where(d => !IOPath.GetFileName(d).StartsWith('.')).Order(StringComparer.Ordinal))
        {
            var last = parts[^1];
            var folder = IOPath.Combine([dir, .. parts[..^1]]);
            if (last.StartsWith('*'))
            {
                output.AddRange(Matching(folder, string.Empty, last[1..]));
            }
            else if (File.Exists(IOPath.Combine(folder, last)))
            {
                output.Add(IOPath.Combine(folder, last));
            }
        }

        return output;
    }

    // glob(folder/<prefix>*<suffix>): files that are not hidden, ordinal order
    private static IEnumerable<string> Matching(string folder, string prefix, string suffix)
    {
        try
        {
            return Directory.GetFiles(folder)
                .Where(f => IOPath.GetFileName(f) is var n && !n.StartsWith('.') && n.StartsWith(prefix, StringComparison.Ordinal)
                    && n.EndsWith(suffix, StringComparison.Ordinal) && n.Length >= prefix.Length + suffix.Length)
                .Order(StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    // _transcript_file: the conversation of one Claude log. An agent call whose log is found (calls) carries its id: the
    // panel shows the subagent's conversation by a button.
    private static List<JsonObject> TranscriptFile(string path, IReadOnlyDictionary<string, JsonObject>? calls = null)
    {
        var output = new List<JsonObject>();
        foreach (var line in ReadLines(path))
        {
            if (!PyJson.TryParse(line, out var node) || node is not JsonObject obj)
            {
                continue;
            }

            var kind = Py.AsString(obj["type"]);
            if (kind is not ("user" or "assistant") || Py.Truthy(obj["isMeta"])
                || Py.Or(obj["message"], new JsonObject()) is not JsonObject msg)
            {
                continue;
            }

            var at = obj["timestamp"];
            var content = msg["content"];
            IEnumerable<JsonNode?> parts = Py.AsString(content) is { } said
                ? [new JsonObject { ["type"] = "text", ["text"] = said }]
                : content as JsonArray ?? [];
            foreach (var part in parts.OfType<JsonObject>())
            {
                var type = Py.AsString(part["type"]);
                if (type == "text" && Py.Truthy(part["text"]) && Py.Str(part["text"]).Trim().Length > 0)
                {
                    output.Add(new JsonObject
                    {
                        ["who"] = kind == "user" ? "user" : "assistant",
                        ["at"] = at?.DeepClone(),
                        ["text"] = Cut(Py.Str(part["text"]).Trim()),
                    });
                }
                else if (type == "tool_use" && kind == "assistant")
                {
                    var args = part["input"] as JsonObject ?? [];
                    var name = Py.Truthy(part["name"]) ? Py.Str(part["name"]) : "?";
                    if (name == "SubagentHandback" && Py.Truthy(args["message"]) && Py.Str(args["message"]).Trim().Length > 0)
                    {
                        // the subagent's answer to the main session is in the argument of the call, not in a text
                        output.Add(new JsonObject { ["who"] = "assistant", ["at"] = at?.DeepClone(), ["text"] = Cut(Py.Str(args["message"]).Trim()) });
                        continue;
                    }

                    JsonObject? sub = null;
                    calls?.TryGetValue(Py.Truthy(part["id"]) ? Py.Str(part["id"]) : string.Empty, out sub);
                    if (name is "Agent" or "Task" && (sub is not null || Py.Truthy(args["subagent_type"])))
                    {
                        name = $"{name} {Py.Str(Py.Or(sub?["type"], args["subagent_type"]))}";
                    }

                    var m = new JsonObject { ["who"] = "tool", ["at"] = at?.DeepClone(), ["text"] = ToolLine(name, args) };
                    if (sub is not null)
                    {
                        m["agent"] = sub["agent"]?.DeepClone();
                    }

                    output.Add(m);
                }
            }
        }

        return output;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"(?:\(ID: |with ID: )(\w+)\)?[^\n]*?Output is being written to: (\S+?\.output)")]
    private static partial Regex BackgroundStarted();

    [GeneratedRegex(@"<task-id>(\w+)</task-id>")]
    private static partial Regex BackgroundDone();

    // a command of Claude Code itself (/model, /exit) and its output: no turn of the model
    [GeneratedRegex(@"^\s*<(command-name|local-command-)")]
    private static partial Regex LocalCommand();

    [GeneratedRegex(@"^[0-9A-Za-z_-]{4,64}$")]
    private static partial Regex AgentId();
}
