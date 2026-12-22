using System.Text.Json.Nodes;

namespace Aiflow.Tools.Tests;

/// <summary>Whether the last turn of a Claude session ended with an answer, by its transcript.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class TurnFinishedTests : IDisposable
{
    private readonly TempEnv _env = new();

    public void Dispose() => _env.Dispose();

    private static JsonObject Answer(string stop = "end_turn") => new()
    {
        ["type"] = "assistant",
        ["message"] = new JsonObject
        {
            ["stop_reason"] = stop,
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "Ready." }),
        },
    };

    private static JsonObject User(JsonNode content) => new() { ["type"] = "user", ["message"] = new JsonObject { ["content"] = content } };

    private static JsonObject With(JsonObject row, string key)
    {
        row[key] = true;
        return row;
    }

    private bool Finished(params JsonObject[] rows)
    {
        _env.Transcript("u1.jsonl", string.Concat(rows.Select(r => r.ToJsonString() + "\n")));
        return Transcripts.TurnFinished("u1");
    }

    [Fact]
    public void An_answer_at_the_end_is_a_finished_turn()
    {
        Assert.True(Finished(User("go"), Answer()));
        // what comes after the answer and is no turn of the model
        Assert.True(Finished(User("go"), Answer(), new JsonObject { ["type"] = "system" }, With(User("note"), "isMeta"),
            User("<command-name>/model</command-name>"), User("<local-command-stdout>ok</local-command-stdout>")));
        Assert.True(Finished(User("go"), Answer(), With(Answer("tool_use"), "isSidechain")));
    }

    [Fact]
    public void An_interrupted_turn_is_not_finished()
    {
        Assert.False(Finished(User("go")));
        Assert.False(Finished(User("go"), Answer("tool_use")));
        Assert.False(Finished(User("go"), Answer("tool_use"), User(new JsonArray(new JsonObject { ["type"] = "tool_result" }))));
        Assert.False(Finished(User("go"), With(Answer("stop_sequence"), "isApiErrorMessage")));
        Assert.False(Finished(User("go"), Answer("tool_use"), With(Answer(), "isSidechain")));
        Assert.False(Transcripts.TurnFinished("no-such-session"));
        Assert.False(Transcripts.TurnFinished(null));
    }

    [Fact]
    public void A_turn_that_waits_for_a_background_command_is_not_finished()
    {
        var started = User(new JsonArray(new JsonObject
        {
            ["type"] = "tool_result",
            ["tool_use_id"] = "t1",
            ["content"] = "Command running in background with ID: bg1. Output is being written to: /tmp/bg1.output",
        }));

        Assert.False(Finished(started, Answer()));
        Assert.True(Finished((JsonObject)started.DeepClone(), User("<task-notification><task-id>bg1</task-id></task-notification>"), Answer()));
    }
}
