using System.Text.Json.Nodes;

namespace Aiflow.Tools.Tests;

/// <summary>Context share, cost and tokens of a Claude session for the console meta row.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class SessionMeterTests : IDisposable
{
    private readonly TempEnv _env = new();

    public SessionMeterTests() => Transcripts.ForgetCaches();

    public void Dispose() => _env.Dispose();

    private static SessionMeta Measure(string sid, string? model = null, long window = 0) =>
        SessionMeter.Measure(sid, model, window, Prices.Table(), Prices.Windows());

    private static string Msg(string id, string model, long input, long output, long read = 0, long write = 0) =>
        PyJson.Line(new JsonObject
        {
            ["type"] = "assistant",
            ["timestamp"] = "2026-12-14T10:00:00Z",
            ["message"] = new JsonObject
            {
                ["id"] = id,
                ["model"] = model,
                ["role"] = "assistant",
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "ok" }),
                ["usage"] = new JsonObject
                {
                    ["input_tokens"] = input,
                    ["output_tokens"] = output,
                    ["cache_read_input_tokens"] = read,
                    ["cache_creation_input_tokens"] = write,
                },
            },
        });

    [Fact]
    public void ContextIsTheLastAnswerOverTheWindow()
    {
        _env.Transcript("m1.jsonl", Msg("a", "claude-sonnet-5-5", 10, 5, 0, 0) + "\n"
            + Msg("b", "claude-sonnet-5-5", 20_000, 5, 60_000, 20_000) + "\n");
        Assert.Equal(50, Measure("m1").Context); // 100k of 200k
        Assert.Equal(10, Measure("m1", "claude-sonnet-5-5[1m]").Context); // 100k of 1M
        Assert.Equal(25, Measure("m1", "claude-sonnet-5-5", 400_000).Context); // the launch window wins over the table
    }

    [Fact]
    public void AnswerOverTheWindowMeansAMillion()
    {
        _env.Transcript("m2.jsonl", Msg("a", "claude-sonnet-5-5", 300_000, 5) + "\n");
        Assert.Equal(30, Measure("m2").Context);
    }

    [Fact]
    public void UnknownModelHasNoContextAndNoCost()
    {
        _env.Transcript("m3.jsonl", Msg("a", "mystery-1", 1000, 50) + "\n");
        var meta = Measure("m3");
        Assert.Null(meta.Context);
        Assert.Null(meta.Cost);
        Assert.Equal(1050, meta.Tokens);
        Assert.Equal(1, Measure("m3", "x", 100_000).Context); // a recorded window does not need the table
    }

    [Fact]
    public void CostAndTokensCoverTheSubagentsToo()
    {
        _env.Transcript("m4.jsonl", Msg("a", "claude-sonnet-5-5", 1_000_000, 0) + "\n");
        _env.Transcript("m4/subagents/agent-abcd.jsonl", Msg("b", "claude-sonnet-5-5", 0, 1_000_000, 500, 1_000) + "\n");
        var meta = Measure("m4");
        Assert.Equal(2.0 + 10.0 + (1_000 * 2.0 * 1.25 / 1_000_000) + (500 * 0.10 / 1_000_000), meta.Cost!.Value, 6);
        Assert.Equal(1_000_000 + 1_000_000 + 1_000, meta.Tokens); // input + output + cache write, no cache read
    }

    [Fact]
    public void NoDataGivesNothing()
    {
        Assert.Equal(new SessionMeta(null, null, null), Measure("nothing"));
        Transcripts.ForgetCaches(); // the file index is scanned once in a few seconds
        _env.Transcript("m5.jsonl", PyJson.Line(new JsonObject { ["type"] = "user", ["message"] = new JsonObject { ["content"] = "hi" } }) + "\n");
        Assert.Equal(new SessionMeta(null, null, null), Measure("m5"));
    }

    [Fact]
    public void ACachedSessionIsRecomputedOnlyWhenAFileChanges()
    {
        _env.Transcript("m6.jsonl", Msg("a", "claude-sonnet-5-5", 100, 0) + "\n");
        var sub = _env.Transcript("m6/subagents/agent-1.jsonl", Msg("b", "claude-sonnet-5-5", 10, 0) + "\n");
        Assert.Equal(110, Measure("m6").Tokens);
        // the file changes without a new write time and size: the cache answers
        var time = File.GetLastWriteTimeUtc(sub);
        File.WriteAllText(sub, Msg("b", "claude-sonnet-5-5", 99, 0) + "\n");
        File.SetLastWriteTimeUtc(sub, time);
        Assert.Equal(110, Measure("m6").Tokens);
        // an appended line changes size and time: recomputed
        File.AppendAllText(sub, Msg("c", "claude-sonnet-5-5", 1, 0) + "\n");
        File.SetLastWriteTimeUtc(sub, time.AddSeconds(5));
        Assert.Equal(100 + 99 + 1, Measure("m6").Tokens);
    }

    [Fact]
    public void OwnWindowsFromTheConfigWinByTheLongestPrefix()
    {
        PyJson.Write(Path.Combine(_env.AiflowHome, "config.json"), PyJson.Parse("""{"context_windows": {"claude-sonnet-5-5": 500000}}"""));
        _env.Transcript("m7.jsonl", Msg("a", "claude-sonnet-5-5", 100_000, 0) + "\n");
        Assert.Equal(20, Measure("m7").Context);
    }
}
