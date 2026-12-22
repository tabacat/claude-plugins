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
        AiflowJson.Line(new JsonObject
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
        Assert.Equal(45, Measure("m1", "claude-sonnet-5-5[1m]", 220_000).Context); // ... and over [1m]
        Assert.Equal(100, Measure("m1", "claude-sonnet-5-5[1m]", 80_000).Context); // over the launch window: all of it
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
        _env.Transcript("m5.jsonl", AiflowJson.Line(new JsonObject { ["type"] = "user", ["message"] = new JsonObject { ["content"] = "hi" } }) + "\n");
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

    private static MeterReading Read(string sid) => SessionMeter.Read(sid, null, 0, Prices.Table(), Prices.Windows());

    private sealed class NoQueue : IMeterQueue
    {
        public void Enqueue(string sessionId, bool active)
        {
        }
    }

    [Fact]
    public void DeferredReadNeverParsesAndTheBackgroundComputeFillsIt()
    {
        SessionMeter.Defer(new NoQueue());
        var path = _env.Transcript("d1.jsonl", Msg("a", "claude-sonnet-5-5", 100_000, 0) + "\n");

        // a cold cache: unknown and stale, nothing parsed (the background compute still has the key to do)
        Assert.Equal(new MeterReading(new SessionMeta(null, null, null), true), Read("d1"));
        var row = SessionMeter.Refresh("d1");
        Assert.Equal(100_000, row!.Totals!.Tokens);
        Assert.Null(SessionMeter.Refresh("d1")); // the same key is parsed once
        Assert.Equal(new MeterReading(new SessionMeta(50, 0.2, 100_000), false), Read("d1"));

        // the file grows: the old value stays shown, stale, until the next compute
        File.AppendAllText(path, Msg("b", "claude-sonnet-5-5", 150_000, 0) + "\n");
        File.SetLastWriteTimeUtc(path, File.GetLastWriteTimeUtc(path).AddSeconds(5));
        Assert.Equal(new MeterReading(new SessionMeta(50, 0.2, 100_000), true), Read("d1"));
        Assert.Equal(250_000, SessionMeter.Refresh("d1")!.Totals!.Tokens);
        Assert.Equal((75, false), (Read("d1").Meta.Context, Read("d1").Stale));
    }

    [Fact]
    public void DeferredColdReadOfALargeTranscriptReadsNoContent()
    {
        // about 8 MB of answers: a synchronous read would parse all of it
        var text = new System.Text.StringBuilder();
        for (var i = 0; text.Length < 8_000_000; i++)
        {
            text.Append(Msg($"m{i}", "claude-sonnet-5-5", 100_000, 0)).Append('\n');
        }

        var path = _env.Transcript("big.jsonl", text.ToString());
        SessionMeter.Defer(new NoQueue());

        // the file is held open without sharing: the deferred read only stats it, so it still answers at once
        MeterReading reading;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            reading = Read("big");
        }

        watch.Stop();
        Assert.Equal(new MeterReading(new SessionMeta(null, null, null), true), reading);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), $"{watch.Elapsed}");

        // the background compute reads it all
        Assert.True(SessionMeter.Refresh("big")!.Totals!.Tokens > 100_000 * 10);
    }

    [Fact]
    public void ASeededRowStandsWhileItsKeyMatches()
    {
        _env.Transcript("d2.jsonl", Msg("a", "claude-sonnet-5-5", 100_000, 0) + "\n");
        var row = SessionMeter.Refresh("d2")!;
        Transcripts.ForgetCaches(); // a restarted service: the memory is empty, the store has the row
        SessionMeter.Defer(new NoQueue());

        SessionMeter.Seed("d2", row.Key, row.Totals);
        Assert.Equal(new MeterReading(new SessionMeta(50, 0.2, 100_000), false), Read("d2"));

        // a row of other files: shown as the old value, stale
        Transcripts.ForgetCaches();
        SessionMeter.Defer(new NoQueue());
        SessionMeter.Seed("d2", "other-key", row.Totals);
        Assert.Equal((50, true), (Read("d2").Meta.Context, Read("d2").Stale));
    }

    [Fact]
    public void ASessionWithoutFilesIsUnknownAndNotStale()
    {
        SessionMeter.Defer(new NoQueue());
        Assert.Equal(new MeterReading(new SessionMeta(null, null, null), false), Read("gone"));
        Assert.Null(SessionMeter.Refresh("gone"));
    }

    [Fact]
    public void OwnWindowsFromTheConfigWinByTheLongestPrefix()
    {
        AiflowJson.Write(Path.Combine(_env.AiflowHome, "config.json"), AiflowJson.Parse("""{"context_windows": {"claude-sonnet-5-5": 500000}}"""));
        _env.Transcript("m7.jsonl", Msg("a", "claude-sonnet-5-5", 100_000, 0) + "\n");
        Assert.Equal(20, Measure("m7").Context);
    }
}
