namespace Aiflow.Tools.Tests;

/// <summary>The cached messages with usage of the transcript files: what is read again, and what leaves the memory.</summary>
public sealed class TranscriptUsageCacheTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("aiflow-usage-cache-").FullName;
    private DateTime _written = new(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void AGrownFileIsReadFromItsOldEnd()
    {
        var cache = new TranscriptUsageCache(1000);
        var lines = Enumerable.Range(0, 30).Select(i => Line($"m{i:00}", input: 100 + i)).ToList();
        var path = Save("a", string.Concat(lines));
        var before = cache.Messages(path);
        Assert.Equal(30, before.Count);

        // a line far from both ends changes too: the old value in the answer shows that it was not read a second time
        lines[15] = Line("m15", input: 999);
        lines.Add(Line("m30", input: 7));
        Save("a", string.Concat(lines));
        var after = cache.Messages(path);

        Assert.Equal(31, after.Count);
        Assert.Equal((115, 7), (after["m15"].Input, after["m30"].Input));
        Assert.Equal(30, before.Count); // the answer given before stays as it was
    }

    [Fact]
    public void AnUnchangedFileIsNotReadAgain()
    {
        var cache = new TranscriptUsageCache(1000);
        var path = Save("a", Line("m1", input: 1));
        cache.Messages(path);
        File.WriteAllText(path, Line("m1", input: 2));
        File.SetLastWriteTimeUtc(path, _written); // the same time and length

        Assert.Equal(1, cache.Messages(path)["m1"].Input);
        cache.Clear();
        Assert.Equal(2, cache.Messages(path)["m1"].Input);
    }

    [Fact]
    public void AReplacedFileIsReadFromItsStart()
    {
        var cache = new TranscriptUsageCache(1000);
        var path = Save("a", Line("m1", input: 1) + Line("m2", input: 2));
        cache.Messages(path);

        Save("a", Line("m3", input: 3)); // shorter
        Assert.Equal(["m3"], cache.Messages(path).Keys);

        Save("a", Line("m4", input: 4) + Line("m5", input: 5) + Line("m6", input: 6)); // longer, another start
        Assert.Equal(["m4", "m5", "m6"], cache.Messages(path).Keys);
    }

    [Fact]
    public void ALineInWritingIsReadAgainWhenItIsComplete()
    {
        var cache = new TranscriptUsageCache(1000);
        var second = Line("m2", input: 2);
        var path = Save("a", Line("m1", input: 1) + second[..40]);
        Assert.Equal(["m1"], cache.Messages(path).Keys);

        Save("a", Line("m1", input: 1) + second.TrimEnd('\n')); // complete, only its end is missing
        Assert.Equal(["m1", "m2"], cache.Messages(path).Keys);

        Save("a", Line("m1", input: 1) + second + Line("m3", input: 3));
        Assert.Equal(["m1", "m2", "m3"], cache.Messages(path).Keys);
        Assert.Equal(6, cache.Messages(path).Values.Sum(m => m.Input));
    }

    [Fact]
    public void TheLastRecordOfAMessageWinsAlsoWhenItComesLater()
    {
        var cache = new TranscriptUsageCache(1000);
        var start = Line("m1", input: 1) + Line(string.Empty, input: 2);
        var path = Save("a", start);
        cache.Messages(path);

        Save("a", start + Line("m1", input: 5) + Line(string.Empty, input: 3));

        // a message without an id is named by its line, also in the part that was read later
        Assert.Equal([("m1", 5L), ($"{path}:1", 2L), ($"{path}:3", 3L)],
            cache.Messages(path).Select(m => (m.Key, m.Value.Input)));
    }

    [Fact]
    public void TheFilesUsedLongestAgoLeaveTheMemoryFirst()
    {
        var cache = new TranscriptUsageCache(5);
        var a = Save("a", Lines(3));
        var b = Save("b", Lines(2));
        cache.Messages(a);
        cache.Messages(b);
        cache.Messages(a);
        Assert.Equal([b, a], cache.Files);

        var c = Save("c", Lines(2));
        cache.Messages(c);
        Assert.Equal([a, c], cache.Files);

        var big = Save("big", Lines(9)); // over the limit alone: it is in use, so it stays until the next one
        Assert.Equal(9, cache.Messages(big).Count);
        Assert.Equal([big], cache.Files);
        Assert.Equal(2, cache.Messages(b).Count); // an evicted file is read again
        Assert.Equal([b], cache.Files);
    }

    [Fact]
    public void TokensOfAMessageBecomeItsUsage()
    {
        var cache = new TranscriptUsageCache(10);
        var path = Save("a", """
            {"timestamp": "t", "message": {"id": "m1", "model": "x", "usage": {"input_tokens": 1, "output_tokens": 2, "cache_read_input_tokens": 3, "cache_creation_input_tokens": 4, "cache_creation": {"ephemeral_1h_input_tokens": 5}}}}

            """ + """{"message": {"id": "m2", "model": "<synthetic>", "usage": {"input_tokens": 9}}}""" + "\n");

        var message = Assert.Single(cache.Messages(path)).Value;

        Assert.Equal(("x", "t"), (message.Model, message.At));
        Assert.Equal("""{"input": 1, "output": 2, "cache_read": 3, "cache_write": 4, "cache_write_1h": 5}""",
            AiflowJson.Line(message.Usage()));
    }

    private static string Line(string id, long input) =>
        TranscriptTests.Message(id, "2026-12-14T10:00:00Z", "m", input, 1) + "\n";

    private static string Lines(int count) => string.Concat(Enumerable.Range(0, count).Select(i => Line($"m{i}", i)));

    // each save is a minute later: two writes of a fast test must not share a time stamp
    private string Save(string name, string text)
    {
        var path = Path.Combine(_dir, name + ".jsonl");
        File.WriteAllText(path, text);
        _written = _written.AddMinutes(1);
        File.SetLastWriteTimeUtc(path, _written);
        return path;
    }
}
