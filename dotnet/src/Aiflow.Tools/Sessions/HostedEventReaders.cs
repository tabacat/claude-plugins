using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// The events of <c>opencode run --format json</c>: <c>{type, sessionID, part}</c> lines — <c>text</c>
/// (<c>part.text</c>), <c>tool_use</c> (<c>part.tool</c>, <c>part.state</c> with the input, the status and the error),
/// <c>step_finish</c> (<c>part.reason</c>: <c>stop</c> ends the turn, <c>tool-calls</c> does not; <c>part.tokens</c>),
/// <c>error</c> (<c>error.data.message</c> on opencode 1, <c>error.message</c> on 2). The usage of a turn is the sum
/// of its steps, given at its last one.
/// </summary>
public sealed class OpencodeEvents : HostedEvents
{
    private long _input;
    private long _output;
    private long _cacheRead;
    private long _cacheWrite;

    public override TurnSignal Signal(JsonObject e)
    {
        var thread = Py.AsString(e["sessionID"]) is { Length: > 0 } s ? s : null;
        return Py.AsString(e["type"]) switch
        {
            "step_finish" when Py.AsString((e["part"] as JsonObject)?["reason"]) == "stop" => new TurnSignal(thread, Completed: true),
            "error" => new TurnSignal(thread, Failure: Failure(e)),
            _ => new TurnSignal(thread),
        };
    }

    // output = output + reasoning (paid as output); the input counted without the cached part (Row)
    public override JsonObject? Usage(JsonObject e)
    {
        if (Py.AsString(e["type"]) != "step_finish" || e["part"] is not JsonObject part || part["tokens"] is not JsonObject t)
        {
            return null;
        }

        long Int(JsonNode? n) => global::Aiflow.Tools.Usage.Int(n);
        var cache = t["cache"] as JsonObject;
        var input = Int(t["input"]);
        var cacheRead = Int(cache?["read"]);
        _input += input >= cacheRead ? input - cacheRead : input;
        _output += Int(t["output"]) + Int(t["reasoning"]);
        _cacheRead += cacheRead;
        _cacheWrite += Int(cache?["write"]);
        if (Py.AsString(part["reason"]) != "stop")
        {
            return null;
        }

        var row = new JsonObject { ["input"] = _input, ["output"] = _output, ["cache_read"] = _cacheRead, ["cache_write"] = _cacheWrite };
        NewTurn();
        return row;
    }

    public override void NewTurn() => _input = _output = _cacheRead = _cacheWrite = 0;

    protected override IEnumerable<HostedLine> Read(JsonObject e)
    {
        var part = e["part"] as JsonObject;
        switch (Py.AsString(e["type"]))
        {
            case "text":
                return Said(Py.AsString(part?["text"]));
            case "tool_use":
                var tool = Py.AsString(part?["tool"]) ?? "tool";
                var state = part?["state"] as JsonObject;
                var input = state?["input"] as JsonObject ?? [];
                var error = Py.AsString(state?["status"]) == "error" ? ErrorText(state?["error"]) ?? "error" : null;
                return [ToolCall(
                    tool == "bash" ? First(input, "command") ?? string.Empty : null,
                    tool is "write" or "edit" or "patch" or "multiedit" ? First(input, "filePath", "file_path", "path") : null,
                    tool, input, error)];
            case "error":
                return [new HostedLine("error", "! " + Failure(e), null)];
            default:
                return [];
        }
    }

    private static string Failure(JsonObject e)
    {
        var error = e["error"] as JsonObject;
        return Py.AsString((error?["data"] as JsonObject)?["message"]) ?? ErrorText(error) ?? Py.AsString(e["message"]) ?? "turn failed";
    }
}

/// <summary>
/// The events of <c>cursor-agent -p --output-format stream-json</c>: <c>system</c> (<c>init</c>: its
/// <c>session_id</c> is the chat), <c>assistant</c> (<c>message.content[].text</c>; an entry with
/// <c>model_call_id</c> or without <c>timestamp_ms</c> repeats a message and is skipped), <c>tool_call</c>
/// (<c>started</c>, <c>completed</c>: <c>tool_call.&lt;name&gt;ToolCall.args</c>), <c>result</c> at the end
/// (<c>is_error</c> or the subtype <c>error</c>: failed; <c>result</c> the last words). No usage.
/// </summary>
public sealed class CursorEvents : HostedEvents
{
    private string? _last;

    public override TurnSignal Signal(JsonObject e)
    {
        var thread = Py.AsString(e["session_id"]) is { Length: > 0 } s ? s : null;
        if (Py.AsString(e["type"]) != "result")
        {
            return new TurnSignal(thread);
        }

        return Failed(e) ? new TurnSignal(thread, Failure: Failure(e)) : new TurnSignal(thread, Completed: true);
    }

    public override JsonObject? Usage(JsonObject e) => null;

    protected override IEnumerable<HostedLine> Read(JsonObject e)
    {
        switch (Py.AsString(e["type"]))
        {
            case "assistant" when e["model_call_id"] is null && e["timestamp_ms"] is not null:
                var text = string.Concat(((e["message"] as JsonObject)?["content"] as JsonArray ?? []).OfType<JsonObject>()
                    .Where(b => Py.AsString(b["type"]) is null or "text").Select(b => Py.AsString(b["text"]) ?? string.Empty));
                if (string.IsNullOrWhiteSpace(text))
                {
                    return [];
                }

                _last = text;
                return Said(text);
            case "tool_call" when Py.AsString(e["subtype"]) == "completed" && e["tool_call"] is JsonObject call:
                var (key, node) = call.FirstOrDefault();
                var body = node as JsonObject;
                var args = body?["args"] as JsonObject ?? [];
                var name = key is { Length: > 0 } ? key.Replace("ToolCall", string.Empty, StringComparison.Ordinal) : "tool";
                var result = body?["result"] as JsonObject;
                return [ToolCall(
                    name == "shell" ? First(args, "command") ?? string.Empty : null,
                    name is "write" or "edit" or "delete" ? First(args, "path", "filePath", "file_path") : null,
                    name, args, ErrorText((result?["error"] ?? result?["failure"]) as JsonNode))];
            case "result" when Failed(e):
                return [new HostedLine("error", "! " + Failure(e), null)];
            case "result":
                // the last words: the result, unless the last message already said it
                var words = Py.AsString(e["result"]);
                var said = _last;
                _last = null;
                return string.IsNullOrWhiteSpace(words) || words.Trim() == said?.Trim() ? [] : [new HostedLine("assistant", null, words)];
            default:
                return [];
        }
    }

    private static bool Failed(JsonObject e) => Py.Truthy(e["is_error"]) || Py.AsString(e["subtype"]) == "error";

    private static string Failure(JsonObject e) =>
        ErrorText(e["error"]) ?? (Py.AsString(e["result"]) is { Length: > 0 } r ? r : "turn failed");
}

/// <summary>
/// The output of a CLI the user added: plain lines, kept as aiflow events <c>{"aiflow":"line","text"}</c>. Each line
/// is shown as it is; the conversation gets the last lines of a turn as the answer. The session id is the first group of
/// the expression of the CLI that matches a line. No usage.
/// </summary>
public sealed class CustomEvents(string? sessionRe = null) : HostedEvents
{
    /// <summary>The last lines of a turn that make its answer.</summary>
    public const int AnswerLines = 20;

    private readonly Regex? _session = Compile(sessionRe);
    private readonly List<string> _lines = [];

    public override bool Plain => true;

    public override TurnSignal Signal(JsonObject e)
    {
        if (_session is null || Py.AsString(e["aiflow"]) != "line" || Py.AsString(e["text"]) is not { Length: > 0 } text)
        {
            return default;
        }

        try
        {
            var m = _session.Match(text);
            var id = m.Success ? m.Groups.Cast<Group>().Skip(1).Select(g => g.Value.Trim()).FirstOrDefault(v => v.Length > 0) : null;
            return new TurnSignal(Thread: id);
        }
        catch (RegexMatchTimeoutException)
        {
            return default;
        }
    }

    public override JsonObject? Usage(JsonObject e) => null;

    public override IEnumerable<HostedLine> Flush()
    {
        var answer = string.Join("\n", _lines.Where(l => l.Trim().Length > 0).TakeLast(AnswerLines));
        _lines.Clear();
        return answer.Length == 0 ? [] : [new HostedLine("assistant", null, answer)];
    }

    protected override IEnumerable<HostedLine> Read(JsonObject e)
    {
        if (Py.AsString(e["aiflow"]) != "line")
        {
            return [];
        }

        var text = Py.Str(Py.Or(e["text"], JsonValue.Create(string.Empty)));
        _lines.Add(text);
        return [new HostedLine("assistant", text, null)];
    }

    private static Regex? Compile(string? pattern)
    {
        if (pattern is not { Length: > 0 })
        {
            return null;
        }

        try
        {
            return new Regex(pattern, RegexOptions.None, TimeSpan.FromSeconds(1));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
