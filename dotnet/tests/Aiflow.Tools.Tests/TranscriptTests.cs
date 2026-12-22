using System.Text.Json.Nodes;

namespace Aiflow.Tools.Tests;

/// <summary><c>test_transcript.Transcript</c>: the conversation of a session for reading, and the session's usage.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class TranscriptTests : IDisposable
{
    private const string Sid = "11111111-2222-3333-4444-555555555555";
    private readonly TempEnv _env = new();

    public TranscriptTests()
    {
        _env.Transcript(Sid + ".jsonl", string.Join("\n",
            Line("user", "aiflow task a: сделай вход"),
            Line("user", "<system-reminder>служебное</system-reminder>", ("isMeta", true)),
            Line("assistant", AiflowJson.Parse("""
                [{"type": "thinking", "thinking": "секрет"},
                 {"type": "tool_use", "name": "Read", "input": {"file_path": "C:\\repo\\src\\app.py"}},
                 {"type": "tool_use", "name": "Bash", "input": {"command": "git status", "description": "Статус"}}]
                """)),
            Line("user", AiflowJson.Parse("""[{"type": "tool_result", "content": "вывод команды"}]""")),
            Line("assistant", AiflowJson.Parse("""[{"type": "text", "text": "Вопрос: какой провайдер?"}]""")),
            "не json",
            Line("user", "Authelia")) + "\n");
    }

    public void Dispose() => _env.Dispose();

    /// <summary>A transcript line of an assistant message with usage.</summary>
    internal static string Message(string id, string at, string model, long input, long output, string? extra = null) =>
        AiflowJson.Line(new JsonObject
        {
            ["type"] = "assistant",
            ["timestamp"] = at,
            ["message"] = new JsonObject
            {
                ["id"] = id,
                ["model"] = model,
                ["role"] = "assistant",
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = extra ?? "ok" }),
                ["usage"] = new JsonObject { ["input_tokens"] = input, ["output_tokens"] = output },
            },
        });

    [Fact]
    public void MessagesWithoutThinkingAndToolOutput()
    {
        var (messages, total) = Transcripts.Messages(Sid);
        Assert.Equal(
            [
                ("user", "aiflow task a: сделай вход"),
                ("tool", "Read: app.py"),
                ("tool", "Bash: Статус"),
                ("assistant", "Вопрос: какой провайдер?"),
                ("user", "Authelia"),
            ],
            messages.Select(m => ((string)m["who"]!, (string)m["text"]!)));
        Assert.Equal(5, total);
        Assert.Equal("Вопрос: какой провайдер?", (string)Transcripts.Messages(Sid, limit: 2).Messages[0]["text"]!);
        var (none, zero) = Transcripts.Messages("нет-такой");
        Assert.Empty(none);
        Assert.Equal(0, zero);
    }

    [Fact]
    public void PathIsTheTranscriptOfTheSession()
    {
        Assert.True(File.Exists(Transcripts.Path(Sid)));
        Assert.Null(Transcripts.Path("нет-такой"));
    }

    [Fact]
    public void UsageCountsEachMessageOnceWithItsSubagents()
    {
        _env.Transcript("s1.jsonl", string.Join("\n",
            Message("m1", "2026-12-14T10:00:00Z", "claude-opus-5-5", 10, 1),
            Message("m1", "2026-12-14T10:00:00Z", "claude-opus-5-5", 10, 5),  // streaming: the last record wins
            Message("m2", "2026-12-14T10:05:00Z", "claude-sonnet-5-5", 3, 2)) + "\n");
        _env.Transcript("s1/subagents/agent-abcd.jsonl", Message("m3", "2026-12-14T10:06:00Z", "claude-sonnet-5-5", 7, 9) + "\n");

        var seen = new HashSet<string> { "m2" };  // counted in another session of the task
        var u = Transcripts.Usage("s1", seen, at => at?.StartsWith("2026-12-14T10:0", StringComparison.Ordinal) == true ? "3" : null)!;
        Assert.Equal(
            """{"input": 17, "output": 14, "cache_read": 0, "cache_write": 0, "cache_write_1h": 0, "model": "claude-opus-5-5", "models": {"claude-opus-5-5": {"input": 10, "output": 5, "cache_read": 0, "cache_write": 0, "cache_write_1h": 0, "cycles": 1}, "claude-sonnet-5-5": {"input": 7, "output": 9, "cache_read": 0, "cache_write": 0, "cache_write_1h": 0, "cycles": 1}}, "cycles": 1, "sub_cycles": 1, "steps": {"3": {"cycles": 1, "sub": 1}}}""",
            AiflowJson.Line(u));
        Assert.Contains("m3", seen);
        Assert.Equal(["m1", "m2", "m3"], Transcripts.SessionMessages("s1").Keys);
        Assert.Null(Transcripts.Usage("none"));
    }

    [Fact]
    public void LastWordsAreTheStartOfTheLastAnswer()
    {
        _env.Transcript("s2.jsonl", string.Join("\n",
            Message("m1", "2026-12-14T10:00:00Z", "m", 1, 1, "first"),
            Message("m2", "2026-12-14T10:01:00Z", "m", 1, 1, "Жду   ответа\nна вопрос")) + "\n");
        Assert.Equal("Жду ответа на вопрос", Transcripts.LastWords("s2"));
        Assert.Equal("Жду…", Transcripts.LastWords("s2", 4));
        Assert.Equal(string.Empty, Transcripts.LastWords("none"));
    }

    [Fact]
    public void AgeIsTheMinutesSinceTheLastWrite()
    {
        var path = Transcripts.Path(Sid)!;
        var now = new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
        File.SetLastWriteTimeUtc(path, now.UtcDateTime.AddMinutes(-30));
        var clock = new FixedClock(now);
        Assert.Equal(30.0, Transcripts.AgeMinutes(Sid, clock)!.Value, 6);
        Assert.Equal("2026-12-14T11:30:00+00:00", Transcripts.WrittenAt(Sid, clock));
        Assert.Null(Transcripts.AgeMinutes("none", clock));
    }

    [Fact]
    public void ToolLineTakesTheMostTellingArgument()
    {
        // the keys go by their order of importance, not by their order in the call: path comes before pattern
        Assert.Equal("Grep: src", Transcripts.ToolLine("Grep", new JsonObject { ["pattern"] = "SendAsync", ["path"] = "src" }));
        Assert.Equal("Edit: a.cs", Transcripts.ToolLine("Edit", new JsonObject { ["file_path"] = "/repo/src/a.cs/" }));
        Assert.Equal("Bash: echo a b", Transcripts.ToolLine("Bash", new JsonObject { ["command"] = "echo  a\n b", ["description"] = " " }));
        Assert.Equal("Todo", Transcripts.ToolLine("Todo", new JsonObject { ["todos"] = new JsonArray() }));
        Assert.Equal(160 + "Bash: ".Length, Transcripts.ToolLine("Bash", new JsonObject { ["command"] = new string('x', 300) }).Length);
    }

    private static string Line(string kind, JsonNode? content, params (string Key, JsonNode? Value)[] extra)
    {
        var o = new JsonObject
        {
            ["type"] = kind,
            ["timestamp"] = "2026-12-07T10:00:00Z",
            ["message"] = new JsonObject { ["role"] = kind, ["content"] = content },
        };
        foreach (var (key, value) in extra)
        {
            o[key] = value;
        }

        return AiflowJson.Line(o);
    }
}
