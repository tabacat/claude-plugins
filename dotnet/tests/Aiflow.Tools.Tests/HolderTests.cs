using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools.Holder;
using Aiflow.Tools.Sessions;

namespace Aiflow.Tools.Tests;

/// <summary>The copy of the holder program and the reader of the unified event log.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class HolderTests : IDisposable
{
    private readonly TempEnv _env = new();

    public void Dispose() => _env.Dispose();

    private string Program(string text)
    {
        var path = Path.Combine(_env.Dir, "app", HolderInstall.ExeName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void A_release_copies_the_holder_once_under_its_version()
    {
        var home = Path.Combine(_env.Dir, "home");
        var source = Program("v1");

        var (path, error) = HolderInstall.Ensure(home, source, "1.4.0");

        Assert.Null(error);
        Assert.Equal(Path.Combine(home, "holder", "1.4.0", HolderInstall.ExeName), path);
        Assert.Equal("v1", File.ReadAllText(path!));
        Assert.Equal((path, null), HolderInstall.Ensure(home, source, "1.4.0"));
    }

    [Fact]
    public void A_development_build_keys_the_copy_by_the_content()
    {
        var home = Path.Combine(_env.Dir, "home");
        var source = Program("build one");
        var first = HolderInstall.Ensure(home, source, BuildInfo.DevVersion).Path!;
        File.WriteAllText(source, "build two, longer");
        File.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddMinutes(1));

        var second = HolderInstall.Ensure(home, source, BuildInfo.DevVersion).Path!;

        Assert.NotEqual(first, second);
        Assert.StartsWith(BuildInfo.DevVersion + "-", Path.GetFileName(Path.GetDirectoryName(second)));
        Assert.Equal("build one", File.ReadAllText(first)); // a running holder keeps its copy
        Assert.Equal("build two, longer", File.ReadAllText(second));
    }

    [Fact]
    public void A_missing_holder_is_an_error_that_names_the_way_out()
    {
        var (path, error) = HolderInstall.Ensure(_env.Dir, Path.Combine(_env.Dir, "none"), "1.0.0");

        Assert.Null(path);
        Assert.Contains(HolderInstall.Variable, error);
    }

    private static JsonObject Row(long seq, int turn, string kind, JsonObject? fields = null)
    {
        var row = new JsonObject { ["v"] = 1, ["seq"] = seq, ["at"] = "2026-12-01T10:00:00Z", ["turn"] = turn, ["kind"] = kind };
        foreach (var (k, v) in fields ?? [])
        {
            row[k] = v?.DeepClone();
        }

        return row;
    }

    [Fact]
    public void The_unified_log_shows_the_last_state_of_each_part_and_counts_only_ended_turns()
    {
        var sid = "opencode-0000abcd";
        HostedSessions.Write(new JsonObject { ["sid"] = sid, ["tool"] = "opencode", ["format"] = HolderEvents.Format, ["status"] = "running" });
        var rows = new[]
        {
            Row(1, 1, "turn_start", new JsonObject { ["model"] = "m" }),
            Row(2, 1, "user", new JsonObject { ["id"] = "u1", ["text"] = "go", ["source"] = "queue" }),
            Row(3, 1, "tool", new JsonObject { ["id"] = "t1", ["name"] = "shell", ["input"] = new JsonObject { ["command"] = "ls" }, ["status"] = "running" }),
            Row(4, 1, "tool", new JsonObject { ["id"] = "t1", ["name"] = "shell", ["input"] = new JsonObject { ["command"] = "ls" }, ["status"] = "done" }),
            Row(5, 1, "usage", new JsonObject { ["id"] = "s1", ["input"] = 10, ["output"] = 2, ["reasoning"] = 1, ["cache_read"] = 4, ["cache_write"] = 0 }),
            Row(6, 1, "text", new JsonObject { ["id"] = "x1", ["text"] = "first answer" }),
            Row(7, 1, "turn_end", new JsonObject { ["reason"] = "stop" }),
            Row(8, 2, "turn_start", new JsonObject { ["model"] = "m" }),
            Row(9, 2, "ask", new JsonObject { ["id"] = "per_1", ["ask_kind"] = "permission", ["text"] = "Run rm?", ["options"] = new JsonArray("once", "reject") }),
            Row(10, 2, "usage", new JsonObject { ["id"] = "s2", ["input"] = 99, ["output"] = 0, ["reasoning"] = 0, ["cache_read"] = 0, ["cache_write"] = 0 }),
        };
        File.WriteAllText(HostedSessions.EventLog(sid), string.Concat(rows.Select(r => PyJson.Line(r) + "\n")));

        var shown = HostedSessions.Shown(sid);
        Assert.Single(HostedSessions.Lines(sid), l => l.Show?.Contains("$ ls", StringComparison.Ordinal) == true); // replaced by id
        Assert.Contains("> go", shown);
        Assert.Contains("? Run rm? [once / reject]", shown);
        Assert.Equal("Run rm?", HostedSessions.LastWords(sid)); // the question waits for the user

        // the running turn is not counted yet
        var usage = HostedSessions.TurnUsage(sid)!;
        Assert.Equal((10L, 3L, 4L), (usage["input"]!.GetValue<long>(), usage["output"]!.GetValue<long>(), usage["cache_read"]!.GetValue<long>()));
    }
}
