using System.Text.Json.Nodes;
using Aiflow.Queue.Review;

namespace Aiflow.Queue.Tests.Review;

/// <summary>The events of a real opencode run and the helpers of the tests.</summary>
internal static class Probe
{
    /// <summary>An event of the given kind; <paramref name="part"/> is its part as JSON.</summary>
    public static JsonObject Ev(string kind, string part) => new()
    {
        ["type"] = kind,
        ["timestamp"] = 1,
        ["sessionID"] = "ses_test1",
        ["part"] = AiflowJson.Parse(part),
    };

    /// <summary>A text event.</summary>
    public static JsonObject Text(string text) => Ev("text", AiflowJson.Line(new JsonObject { ["type"] = "text", ["text"] = text }));

    /// <summary>A fresh copy of the events of the run: two steps, a read and the answer.</summary>
    public static List<JsonObject> Events() =>
    [
        Ev("step_start", """{"type": "step-start"}"""),
        Ev("tool_use", """{"type": "tool", "tool": "read", "state": {"status": "completed", "input": {"filePath": "C:\\repo\\src\\Import.cs"}}}"""),
        Ev("step_finish", """{"type": "step-finish", "reason": "tool-calls", "cost": 0.0014, "tokens": {"total": 10683, "input": 8757, "output": 99, "reasoning": 35, "cache": {"write": 0, "read": 1792}}}"""),
        Ev("step_start", """{"type": "step-start"}"""),
        Text("""{"summary": "ок", "comments": [], "threads": []}"""),
        Ev("step_finish", """{"type": "step-finish", "reason": "stop", "cost": 0.0006, "tokens": {"total": 900, "input": 700, "output": 60, "reasoning": 0, "cache": {"write": 5, "read": 100}}}"""),
    ];

    /// <summary>The events from <paramref name="from"/> up to, not including, <paramref name="to"/>.</summary>
    public static List<JsonObject> Slice(int from, int? to = null)
    {
        var all = Events();
        return all.GetRange(from, (to ?? all.Count) - from);
    }

    /// <summary>Saves a task of the test project with the given fields.</summary>
    public static JsonObject AddTask(Store store, string id, JsonObject? fields = null)
    {
        var t = new JsonObject
        {
            ["id"] = id,
            ["title"] = $"сделать {id}",
            ["text"] = $"сделать {id}",
            ["state"] = "queued",
            ["created_at"] = $"2026-12-01T10:00:0{store.Tasks().Count}+00:00",
        };
        foreach (var (key, value) in fields ?? [])
        {
            t[key] = value?.DeepClone();
        }

        store.SaveTask(t);
        return t;
    }
}

/// <summary>
/// Prepared opencode runs instead of opencode: each stream call gives the next reply. A reply is a list of events
/// (code 0), or <see cref="Before"/> answers the call itself.
/// </summary>
internal sealed class Scripted(params List<JsonObject>[] replies)
{
    public List<(IReadOnlyList<string> Cmd, string Input, string Cwd)> Calls { get; } = [];

    /// <summary>Answers a call before the replies (null: take the next reply); may throw.</summary>
    public Func<IReadOnlyList<string>, StreamResult?>? Before { get; set; }

    public StreamResult Stream(IReadOnlyList<string> cmd, IReadOnlyDictionary<string, string>? env, string cwd, string input,
        double timeout, double idle, Action<JsonObject>? onEvent, Func<bool>? cancel)
    {
        var index = Calls.Count;
        Calls.Add((cmd, input, cwd));
        if (Before?.Invoke(cmd) is { } answer)
        {
            return answer;
        }

        var events = replies[index];
        foreach (var e in events)
        {
            onEvent?.Invoke(e);
        }

        return new StreamResult(0, events, string.Empty, string.Empty);
    }
}
