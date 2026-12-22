using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// One line of the conversation of a hosted session: who said it (<c>user</c>, <c>assistant</c>, <c>tool</c>,
/// <c>error</c>), the line for a person in a console (<see cref="Show"/>, null: not shown) and the text of the
/// conversation for reading (<see cref="Talk"/>, null: not in the conversation).
/// </summary>
public sealed record HostedLine(string Who, string? Show, string? Talk);

/// <summary>What one event of a CLI says about its turn: the thread id, the end of the turn, a failure.</summary>
public readonly record struct TurnSignal(string? Thread = null, bool Completed = false, string? Failure = null);

/// <summary>
/// The reader of the event log of one hosted CLI. A reader is fed the events in order (the aiflow line before each
/// turn included) and gives the lines they complete: a CLI that streams a message in chunks gives it as one line when
/// any other event closes it, and <see cref="Flush"/> gives what is still open at the end of the log. A reader keeps
/// that state: use one per pass over a log.
/// </summary>
public abstract class HostedEvents
{
    /// <summary>
    /// The reader of <paramref name="tool"/>; Codex for any other (the sessions of C1). A CLI the user added gets
    /// <paramref name="sessionRe"/>, the expression that finds its session id in a line of its output.
    /// </summary>
    public static HostedEvents For(string? tool, string? sessionRe = null) => tool switch
    {
        CliCatalog.Qwen => new QwenEvents(),
        CliCatalog.Antigravity => new AntigravityEvents(),
        CliCatalog.Opencode => new OpencodeEvents(),
        CliCatalog.Cursor => new CursorEvents(),
        _ when tool?.StartsWith(CliCatalog.CustomPrefix, StringComparison.Ordinal) == true => new CustomEvents(sessionRe),
        _ => new CodexEvents(),
    };

    /// <summary>The reader of the session of <paramref name="record"/>.</summary>
    public static HostedEvents For(JsonObject record)
    {
        var cli = For(JsonRead.AsString(record["tool"]), JsonRead.AsString(record["session_re"]));
        if (!HolderEvents.IsFormat(record))
        {
            return cli;
        }

        return JsonRead.Truthy(record[HolderCli.LegacyLog]) ? new MixedEvents(cli) : new HolderEvents();
    }

    /// <summary>The reader of the CLI of the hosted short id <paramref name="sid"/>.</summary>
    public static HostedEvents ForSid(string? sid) => For(HostedSessions.ToolOf(sid));

    /// <summary>
    /// The output of the CLI is plain text: each line is kept as an aiflow event <c>{"aiflow":"line","text"}</c> (the
    /// event log keeps only JSON objects) and a turn completes when the program ends with code 0.
    /// </summary>
    public virtual bool Plain => false;

    /// <summary>What <paramref name="e"/> says about the turn.</summary>
    public abstract TurnSignal Signal(JsonObject e);

    /// <summary>The usage of a finished turn in our kinds (input without the cached part), null for any other event.</summary>
    public abstract JsonObject? Usage(JsonObject e);

    /// <summary>A new turn starts in the event log: a reader that sums the usage of a turn starts again.</summary>
    public virtual void NewTurn()
    {
    }

    /// <summary>The lines <paramref name="e"/> completes.</summary>
    public IEnumerable<HostedLine> Feed(JsonObject e)
    {
        if (JsonRead.AsString(e["aiflow"]) != "turn")
        {
            return Read(e);
        }

        var prompt = JsonRead.AsString(e["prompt"]);
        return [.. Flush(), new HostedLine("user", prompt is null ? "── turn ──" : "── turn ──\n> " + Transcripts.Head(prompt, 600), prompt)];
    }

    /// <summary>The line still open at the end of the log (a message streamed in chunks).</summary>
    public virtual IEnumerable<HostedLine> Flush() => [];

    /// <summary>The lines of one event of the CLI.</summary>
    protected abstract IEnumerable<HostedLine> Read(JsonObject e);

    /// <summary>Every line of <paramref name="events"/>.</summary>
    public IEnumerable<HostedLine> Lines(IEnumerable<JsonObject> events)
    {
        foreach (var e in events)
        {
            foreach (var line in Feed(e))
            {
                yield return line;
            }
        }

        foreach (var line in Flush())
        {
            yield return line;
        }
    }

    /// <summary>An answer of the agent; nothing for an empty text.</summary>
    protected static IEnumerable<HostedLine> Said(string? text) =>
        string.IsNullOrWhiteSpace(text) ? [] : [new HostedLine("assistant", text, text)];

    /// <summary>
    /// A tool call: the shell as <c>$ command</c>, a file write as <c>✎ path</c>, any other as <c>⚙ name</c>; in the
    /// conversation the line of <see cref="Transcripts.ToolLine"/> with the name of Claude Code.
    /// </summary>
    protected static HostedLine ToolCall(string? shell, string? file, string name, JsonObject args, string? error)
    {
        var tail = error is { Length: > 0 } ? "  (" + Transcripts.Head(error, 160) + ")" : string.Empty;
        if (shell is not null)
        {
            return new HostedLine("tool", "$ " + shell + tail, Transcripts.ToolLine("Bash", new JsonObject { ["command"] = shell }));
        }

        if (file is not null)
        {
            var who = name.Contains("edit", StringComparison.OrdinalIgnoreCase) || name == "replace" ? "Edit" : "Write";
            return new HostedLine("tool", "✎ " + file + tail, Transcripts.ToolLine(who, new JsonObject { ["file_path"] = file }));
        }

        return new HostedLine("tool", "⚙ " + name + tail, Transcripts.ToolLine(name, args));
    }

    /// <summary>The first string of <paramref name="o"/> under one of <paramref name="keys"/>.</summary>
    protected static string? First(JsonObject? o, params string[] keys) =>
        o is null ? null : keys.Select(k => JsonRead.AsString(o[k])).FirstOrDefault(v => !string.IsNullOrEmpty(v));

    /// <summary>The message of an error that is a string or an object with <c>message</c>.</summary>
    protected static string? ErrorText(JsonNode? error) =>
        error is JsonObject o ? First(o, "message", "type") : JsonRead.AsString(error);

    /// <summary>A usage row of our kinds; a reported input that holds the cached part is counted without it.</summary>
    protected static JsonObject Row(long input, long output, long cacheRead, long cacheWrite) => new()
    {
        ["input"] = input >= cacheRead ? input - cacheRead : input,
        ["output"] = output,
        ["cache_read"] = cacheRead,
        ["cache_write"] = cacheWrite,
    };
}

/// <summary>
/// The log of a session that began in the format of its CLI and goes on in the holder (<see cref="HolderCli.LegacyLog"/>):
/// a line with <c>kind</c> is unified (<see cref="HolderEvents"/>), any other line goes to the reader of the CLI.
/// </summary>
public sealed class MixedEvents(HostedEvents cli) : HostedEvents
{
    private readonly HolderEvents _holder = new();

    /// <summary>The line is in the unified format.</summary>
    public static bool Unified(JsonObject e) => e["kind"] is not null;

    public override TurnSignal Signal(JsonObject e) => Unified(e) ? _holder.Signal(e) : cli.Signal(e);

    public override JsonObject? Usage(JsonObject e) => Unified(e) ? _holder.Usage(e) : cli.Usage(e);

    public override void NewTurn() => cli.NewTurn();

    public override IEnumerable<HostedLine> Flush() => cli.Flush();

    protected override IEnumerable<HostedLine> Read(JsonObject e) =>
        Unified(e) ? [.. cli.Flush(), .. _holder.Feed(e)] : cli.Feed(e);
}

/// <summary>
/// The events of <c>codex exec --json</c>: <c>thread.started</c>, <c>item.completed</c> (a message, a command, a patch,
/// an MCP call, a web search, an error), <c>turn.completed</c> with the usage, <c>turn.failed</c>, <c>error</c>. Only
/// the logs of older Codex sessions have them: Codex sessions now run in the holder (<see cref="HolderEvents"/>).
/// </summary>
public sealed class CodexEvents : HostedEvents
{
    public override TurnSignal Signal(JsonObject e) => JsonRead.AsString(e["type"]) switch
    {
        "thread.started" when JsonRead.AsString(e["thread_id"]) is { Length: > 0 } thread => new TurnSignal(Thread: thread),
        "turn.completed" => new TurnSignal(Completed: true),
        "turn.failed" => new TurnSignal(Failure: JsonRead.AsString((e["error"] as JsonObject)?["message"]) ?? "turn failed"),
        "error" => new TurnSignal(Failure: JsonRead.AsString(e["message"])),
        _ => default,
    };

    public override JsonObject? Usage(JsonObject e)
    {
        if (JsonRead.AsString(e["type"]) != "turn.completed" || e["usage"] is not JsonObject u)
        {
            return null;
        }

        var cached = global::Aiflow.Tools.Usage.Int(u["cached_input_tokens"]);
        return new JsonObject
        {
            ["input"] = Math.Max(0, global::Aiflow.Tools.Usage.Int(u["input_tokens"]) - cached),
            ["output"] = global::Aiflow.Tools.Usage.Int(u["output_tokens"]),
            ["cache_read"] = cached,
            ["cache_write"] = global::Aiflow.Tools.Usage.Int(u["cache_write_input_tokens"]),
        };
    }

    protected override IEnumerable<HostedLine> Read(JsonObject e)
    {
        switch (JsonRead.AsString(e["type"]))
        {
            case "item.completed":
                var item = e["item"] as JsonObject;
                switch (JsonRead.AsString(item?["type"]))
                {
                    case "agent_message":
                        var text = JsonRead.AsString(item?["text"]);
                        return [new HostedLine("assistant", text, text)];
                    case "command_execution":
                        return [new HostedLine("tool",
                            "$ " + JsonRead.AsString(item?["command"]) + (JsonRead.Int(item?["exit_code"]) is { } code and not 0 ? $"  (exit {code})" : string.Empty),
                            Transcripts.ToolLine("Bash", new JsonObject { ["command"] = item?["command"]?.DeepClone() }))];
                    case "file_change":
                        var changes = (item?["changes"] as JsonArray ?? []).OfType<JsonObject>().ToList();
                        return [new HostedLine("tool",
                            "✎ " + string.Join(", ", changes.Select(c => JsonRead.AsString(c["path"]))),
                            "Edit: " + string.Join(", ", changes.Select(c => JsonRead.Str(c["path"]).TrimEnd('\\', '/').Split('\\', '/')[^1])))];
                    case "mcp_tool_call":
                        var call = $"{JsonRead.AsString(item?["server"])}.{JsonRead.AsString(item?["tool"])}";
                        return [new HostedLine("tool", "⚙ " + call, call)];
                    case "web_search":
                        return [new HostedLine("tool", "🔎 " + JsonRead.AsString(item?["query"]),
                            Transcripts.ToolLine("WebSearch", new JsonObject { ["query"] = item?["query"]?.DeepClone() }))];
                    case "error":
                        return [new HostedLine("error", "! " + JsonRead.AsString(item?["message"]), null)];
                    default:
                        return [];
                }

            case "turn.failed":
                return [new HostedLine("error", "! " + (JsonRead.AsString((e["error"] as JsonObject)?["message"]) ?? "turn failed"), null)];
            case "error":
                return [new HostedLine("error", "! " + JsonRead.AsString(e["message"]), null)];
            default:
                return [];
        }
    }
}

/// <summary>
/// The events of <c>qwen -p … --output-format stream-json</c>, in the shape of Claude Code's: <c>system</c> (its
/// <c>session_id</c> is the thread), <c>assistant</c> whose <c>message.content</c> holds the text and the
/// <c>tool_use</c> blocks, <c>result</c> (<c>is_error</c>, <c>usage</c>) at the end of the turn.
/// </summary>
public sealed class QwenEvents : HostedEvents
{
    public override TurnSignal Signal(JsonObject e)
    {
        var thread = JsonRead.AsString(e["session_id"]) is { Length: > 0 } s ? s : null;
        return JsonRead.AsString(e["type"]) switch
        {
            "result" when JsonRead.Truthy(e["is_error"]) => new TurnSignal(thread, Failure: Failure(e)),
            "result" => new TurnSignal(thread, Completed: true),
            "error" => new TurnSignal(thread, Failure: ErrorText(e["error"]) ?? JsonRead.AsString(e["message"])),
            _ => new TurnSignal(thread),
        };
    }

    public override JsonObject? Usage(JsonObject e)
    {
        if (JsonRead.AsString(e["type"]) != "result" || e["usage"] is not JsonObject u)
        {
            return null;
        }

        long Int(params string[] keys) => keys.Select(k => global::Aiflow.Tools.Usage.Int(u[k])).FirstOrDefault(v => v > 0);
        return Row(Int("input_tokens", "prompt_tokens"), Int("output_tokens", "completion_tokens"),
            Int("cache_read_input_tokens", "cached_input_tokens", "cached_tokens"), Int("cache_creation_input_tokens"));
    }

    protected override IEnumerable<HostedLine> Read(JsonObject e)
    {
        switch (JsonRead.AsString(e["type"]))
        {
            case "assistant":
                var lines = new List<HostedLine>();
                foreach (var block in ((e["message"] as JsonObject)?["content"] as JsonArray ?? []).OfType<JsonObject>())
                {
                    switch (JsonRead.AsString(block["type"]))
                    {
                        case "text":
                            lines.AddRange(Said(JsonRead.AsString(block["text"])));
                            break;
                        case "tool_use":
                            var name = JsonRead.AsString(block["name"]) ?? "tool";
                            var input = block["input"] as JsonObject ?? [];
                            lines.Add(ToolCall(
                                name is "run_shell_command" or "shell" ? First(input, "command") ?? string.Empty : null,
                                name is "write_file" or "edit" or "replace" ? First(input, "file_path", "absolute_path", "path") : null,
                                name, input, null));
                            break;
                    }
                }

                return lines;
            case "result" when JsonRead.Truthy(e["is_error"]):
                return [new HostedLine("error", "! " + Failure(e), null)];
            case "error":
                return [new HostedLine("error", "! " + (ErrorText(e["error"]) ?? JsonRead.AsString(e["message"])), null)];
            default:
                return [];
        }
    }

    private static string Failure(JsonObject e) =>
        ErrorText(e["error"]) ?? JsonRead.AsString(e["result"]) ?? JsonRead.AsString(e["subtype"]) ?? "turn failed";
}

/// <summary>
/// The events of <c>agy -p … --output-format stream-json</c> in the logs of the sessions of an older aiflow (a session
/// of agy runs in the holder now and its log is <see cref="HolderEvents"/>). The name of an event is in <c>event</c>, its
/// data in the object of the same name: <c>init</c> (its <c>conversation_id</c> is beside that object, the other events
/// have it inside), <c>step_update</c> (a <c>text_delta</c> chunk of the message of its step, a <c>tool_info</c> with the
/// name, the parameters and the error of a tool), <c>result</c> (<c>status</c> <c>SUCCESS</c> or a failure with
/// <c>error</c>, <c>usage</c>). The chunks of one step are one message, closed by any other event.
/// </summary>
public sealed class AntigravityEvents : HostedEvents
{
    private readonly StringBuilder _text = new();
    private string? _step;

    public override TurnSignal Signal(JsonObject e)
    {
        var (name, data) = Open(e);
        var thread = First(e, "conversation_id") ?? First(data, "conversation_id");
        if (name != "result")
        {
            return new TurnSignal(thread);
        }

        return JsonRead.AsString(data["status"]) == "SUCCESS" ? new TurnSignal(thread, Completed: true) : new TurnSignal(thread, Failure: Failure(data));
    }

    public override JsonObject? Usage(JsonObject e)
    {
        var (name, data) = Open(e);
        if (name != "result" || data["usage"] is not JsonObject u)
        {
            return null;
        }

        long Int(string key) => global::Aiflow.Tools.Usage.Int(u[key]);
        return Row(Int("input_tokens"), Int("output_tokens") + Int("thinking_tokens"), Int("cache_read_tokens"), 0);
    }

    public override IEnumerable<HostedLine> Flush()
    {
        var text = _text.ToString();
        _text.Clear();
        _step = null;
        return Said(text);
    }

    protected override IEnumerable<HostedLine> Read(JsonObject e)
    {
        var (type, data) = Open(e);
        var step = JsonRead.Str(JsonRead.Or(data["step_index"], JsonValue.Create(string.Empty)));
        if (type == "step_update" && JsonRead.AsString(data["text_delta"]) is { Length: > 0 } delta && (_step is null || _step == step))
        {
            _step = step;
            _text.Append(delta);
            return [];
        }

        var lines = Flush().ToList();
        if (type == "step_update" && JsonRead.AsString(data["text_delta"]) is { Length: > 0 } next)
        {
            _step = step; // a chunk of another step: the message before it is closed
            _text.Append(next);
        }

        if (type == "step_update" && data["tool_info"] is JsonObject tool && JsonRead.AsString(data["state"]) is null or "DONE")
        {
            var name = First(tool, "name") ?? JsonRead.AsString(data["tool_name"]) ?? "tool";
            var args = tool["parameters"] as JsonObject ?? [];
            lines.Add(ToolCall(
                name is "run_command" ? First(args, "CommandLine", "command_line", "command") ?? string.Empty : null,
                name is "write_file" or "edit_file" ? First(args, "Path", "path", "file_path", "TargetFile") : null,
                name, args, ErrorText(tool["error"])));
        }

        if (type == "result" && JsonRead.AsString(data["status"]) != "SUCCESS")
        {
            lines.Add(new HostedLine("error", "! " + Failure(data), null));
        }

        return lines;
    }

    // the name of the event and its data
    private static (string? Name, JsonObject Data) Open(JsonObject e)
    {
        var name = JsonRead.AsString(e["event"]);
        return (name, name is null ? [] : e[name] as JsonObject ?? []);
    }

    private static string Failure(JsonObject result) =>
        ErrorText(result["error"]) ?? (JsonRead.AsString(result["status"]) is { Length: > 0 } s ? "turn " + s.ToLowerInvariant() : "turn failed");
}
