using System.Text.Json.Nodes;

namespace Aiflow.Tools.Tests;

/// <summary>
/// <c>test_session_list.SubagentTranscript</c>: an Agent call in the conversation links to the subagent's log, also when
/// the log lies in the folder of an earlier session of the task.
/// </summary>
[Collection(ProcessStateCollection.Name)]
public sealed class SubagentTranscriptTests : IDisposable
{
    private readonly TempEnv _env = new();

    public SubagentTranscriptTests()
    {
        var call = AiflowJson.Line(new JsonObject
        {
            ["type"] = "assistant",
            ["timestamp"] = "2026-12-08T16:17:00Z",
            ["message"] = new JsonObject
            {
                ["role"] = "assistant",
                ["content"] = new JsonArray(new JsonObject
                {
                    ["type"] = "tool_use",
                    ["id"] = "toolu_1",
                    ["name"] = "Agent",
                    ["input"] = new JsonObject { ["description"] = "Find the HTTP path", ["subagent_type"] = "Explore" },
                }),
            },
        }) + "\n";
        // the queue resumed s-old as s-new: the new log has a copy of the old history, the subagent log is in the old folder
        _env.Transcript("s-old.jsonl", call);
        _env.Transcript("s-new.jsonl", call);
        _env.Transcript("s-old/subagents/agent-a1b2c3d4.jsonl", string.Join("\n",
            Said("user", "where is the HTTP path"),
            AiflowJson.Line(new JsonObject
            {
                ["type"] = "assistant",
                ["timestamp"] = "2026-12-08T16:17:05Z",
                ["isSidechain"] = true,
                ["message"] = new JsonObject
                {
                    ["role"] = "assistant",
                    ["content"] = new JsonArray(new JsonObject
                    {
                        ["type"] = "tool_use",
                        ["name"] = "Grep",
                        ["input"] = new JsonObject { ["pattern"] = "SendAsync" },
                    }),
                },
            }),
            Said("assistant", "src/Http.cs:12"),
            Said("assistant", "Found: Http.cs")) + "\n");
        _env.Transcript("s-old/subagents/agent-a1b2c3d4.meta.json", """{"agentType": "Explore", "toolUseId": "toolu_1"}""");
    }

    public void Dispose() => _env.Dispose();

    [Fact]
    public void AgentCallLinksToTheSubagentLog()
    {
        var (messages, _) = Transcripts.Messages("s-new", related: ["s-old", "s-new"]);
        Assert.Equal(
            ["""{"who": "tool", "at": "2026-12-08T16:17:00Z", "text": "Agent Explore: Find the HTTP path", "agent": "a1b2c3d4"}"""],
            messages.Select(m => AiflowJson.Line(m)));

        var (sub, total, found) = Transcripts.SubagentMessages("a1b2c3d4", ["s-old"]);
        Assert.True(found);
        Assert.Equal(4, total);
        Assert.Equal(["where is the HTTP path", "Grep: SendAsync", "src/Http.cs:12", "Found: Http.cs"],
            sub.Select(m => (string)m["text"]!));
        Assert.Equal("assistant", (string)sub[^1]["who"]!);

        var (none, zero, missing) = Transcripts.SubagentMessages("../etc", ["s-old"]);
        Assert.Empty(none);
        Assert.Equal(0, zero);
        Assert.False(missing);
    }

    [Fact]
    public void WithoutTheOldSessionTheCallHasNoLink()
    {
        var (messages, _) = Transcripts.Messages("s-new");
        Assert.False(messages[0].ContainsKey("agent"));
        Assert.Equal("Agent Explore: Find the HTTP path", (string)messages[0]["text"]!);
    }

    private static string Said(string who, string text) => AiflowJson.Line(new JsonObject
    {
        ["type"] = who,
        ["timestamp"] = "2026-12-08T16:17:01Z",
        ["isSidechain"] = true,
        ["message"] = new JsonObject { ["role"] = who, ["content"] = text },
    });
}
