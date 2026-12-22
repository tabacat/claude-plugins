using System.Text.Json.Nodes;
using Aiflow.Queue.Review;

namespace Aiflow.Queue.Tests.Review;

/// <summary><c>test_review.py</c> <c>Streak</c>: the count of equal outcomes and <c>ci_required</c>.</summary>
public sealed class StreakTests : IDisposable
{
    private readonly TempProject _p = new();

    public void Dispose() => _p.Dispose();

    [Fact]
    public void StreakCountsOnlyRepeats()
    {
        Directory.CreateDirectory(Path.Combine(_p.Root, ".aiflow", "a"));
        Assert.Equal(1, MergeHelpers.BumpStreak(_p.Root, "a", "ci_failed"));
        Assert.Equal(2, MergeHelpers.BumpStreak(_p.Root, "a", "ci_failed"));
        Assert.Equal(1, MergeHelpers.BumpStreak(_p.Root, "a", "human_input", "t1"));
        Assert.Equal(1, MergeHelpers.BumpStreak(_p.Root, "a", "human_input", "t2"));
        MergeHelpers.ClearStreak(_p.Root, "a");
        Assert.Equal(1, MergeHelpers.BumpStreak(_p.Root, "a", "human_input", "t2"));
    }

    [Fact]
    public void StreakFileIsIndentedJsonWithTheKeysInOrder()
    {
        MergeHelpers.BumpStreak(_p.Root, "a", "human_input", "t1");
        var text = File.ReadAllText(Path.Combine(_p.Root, ".aiflow", "a", "review_state.json"));
        Assert.Equal("{\n  \"status\": \"human_input\",\n  \"key\": \"t1\",\n  \"n\": 1\n}\n", text.Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    [Fact]
    public void RunnerRecordFileIsIndentedJsonAndABrokenOneIsEmpty()
    {
        // test_runner_record_file of test_review.py checks the same text: both engines keep one file
        var clock = new FixedUtc(new DateTimeOffset(2026, 12, 15, 10, 0, 0, TimeSpan.Zero));
        CiInfraRecord.Bump(_p.Root, ["analysis"], "https://x/runs/5", clock);
        Assert.Equal(["analysis"], CiInfraRecord.Tell(_p.Root, ["analysis"], clock));
        Assert.Empty(CiInfraRecord.Tell(_p.Root, ["analysis"], clock));
        var path = Path.Combine(_p.Root, ".aiflow", CiInfraRecord.FileName);
        Assert.Equal("{\n  \"analysis\": {\n    \"n\": 1,\n    \"at\": \"2026-12-15T10:00:00+00:00\",\n"
            + "    \"url\": \"https://x/runs/5\",\n    \"told\": \"2026-12-15T10:00:00+00:00\"\n  }\n}\n",
            File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal));
        File.WriteAllText(path, "не JSON");
        Assert.Empty(CiInfraRecord.Read(_p.Root));
        CiInfraRecord.Forget(_p.Root, ["analysis"]);
        CiInfraRecord.Bump(_p.Root, ["a", "b"], "u");
        Assert.Equal(["b"], CiInfraRecord.Exhausted(CiInfraRecord.Bump(_p.Root, ["b"], "u"), ["a", "b"], 2));
        CiInfraRecord.Forget(_p.Root, ["a", "b"]);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void CiRequired()
    {
        static JsonObject Cfg(JsonNode? value) => value is null ? [] : new JsonObject { ["require_ci"] = value };
        Assert.False(CiChecks.CiRequired(Cfg("auto"), _p.Root));
        Assert.True(CiChecks.CiRequired(Cfg(true), _p.Root));
        Directory.CreateDirectory(Path.Combine(_p.Root, ".github", "workflows"));
        File.WriteAllText(Path.Combine(_p.Root, ".github", "workflows", "ci.yaml"), "x");
        Assert.True(CiChecks.CiRequired(Cfg("auto"), _p.Root));
        Assert.True(CiChecks.CiRequired(Cfg(null), _p.Root));
        Assert.False(CiChecks.CiRequired(Cfg(false), _p.Root));
        Assert.False(CiChecks.CiRequired(Cfg("false"), _p.Root));
    }

    private sealed class FixedUtc(DateTimeOffset now) : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => now;
    }
}
