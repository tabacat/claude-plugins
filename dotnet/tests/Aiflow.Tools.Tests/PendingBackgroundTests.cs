using System.Text.Json.Nodes;

namespace Aiflow.Tools.Tests;

/// <summary>The background Bash commands of a session that it was not yet told the end of.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class PendingBackgroundTests : IDisposable
{
    private readonly TempEnv _env = new();

    public void Dispose() => _env.Dispose();

    [Fact]
    public void StartedCommandsWithoutANotificationOrStopArePending()
    {
        _env.Transcript("s1.jsonl", string.Join("\n",
            Call("t1", "Bash", new JsonObject { ["command"] = "npm test", ["run_in_background"] = true }),
            Result("t1", "Command running in background with ID: b1. Output is being written to: C:\\tmp\\b1.output"),
            Call("t2", "Bash", new JsonObject { ["command"] = "npm run build" }),
            Result("t2", "Command running in background with ID: b2. Output is being written to: /tmp/b2.output"),
            Call("t3", "Bash", new JsonObject { ["command"] = "sleep 100" }),
            Result("t3", "Command running in background with ID: b3. Output is being written to: /tmp/b3.output"),
            // b1 ended and the session was told; b3 was stopped
            AiflowJson.Line(new JsonObject
            {
                ["type"] = "queue-operation",
                ["content"] = "<task-notification><task-id>b1</task-id><status>completed</status></task-notification>",
            }),
            Call("t4", "TaskStop", new JsonObject { ["task_id"] = "b3" })) + "\n");

        Assert.Equal(["""{"id": "b2", "output": "/tmp/b2.output", "command": "npm run build"}"""],
            Transcripts.PendingBackground("s1").Select(p => AiflowJson.Line(p)));
        Assert.Empty(Transcripts.PendingBackground("none"));
    }

    private static string Call(string id, string name, JsonObject input) => AiflowJson.Line(new JsonObject
    {
        ["type"] = "assistant",
        ["message"] = new JsonObject
        {
            ["role"] = "assistant",
            ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["id"] = id, ["name"] = name, ["input"] = input }),
        },
    });

    private static string Result(string id, string text) => AiflowJson.Line(new JsonObject
    {
        ["type"] = "user",
        ["message"] = new JsonObject
        {
            ["role"] = "user",
            ["content"] = new JsonArray(new JsonObject
            {
                ["type"] = "tool_result",
                ["tool_use_id"] = id,
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
            }),
        },
    });
}
