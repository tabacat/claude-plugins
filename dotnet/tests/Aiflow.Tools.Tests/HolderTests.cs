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

    private static long N(JsonNode? n) => n?.GetValue<long>() ?? 0;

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
            // what fills the context is no usage: it changes no figure below
            Row(8, 1, "context", new JsonObject { ["id"] = "context", ["used"] = 5000, ["window"] = 200000, ["categories"] = new JsonArray(new JsonObject { ["key"] = "messages", ["tokens"] = 5000 }) }),
            Row(9, 2, "turn_start", new JsonObject { ["model"] = "m" }),
            Row(10, 2, "ask", new JsonObject { ["id"] = "per_1", ["ask_kind"] = "permission", ["text"] = "Run rm?", ["options"] = new JsonArray("once", "reject") }),
            Row(11, 2, "usage", new JsonObject { ["id"] = "s2", ["input"] = 99, ["output"] = 0, ["reasoning"] = 0, ["cache_read"] = 0, ["cache_write"] = 0 }),
        };
        File.WriteAllText(HostedSessions.EventLog(sid), string.Concat(rows.Select(r => PyJson.Line(r) + "\n")));

        var shown = HostedSessions.Shown(sid);
        Assert.Single(HostedSessions.Lines(sid), l => l.Show?.Contains("$ ls", StringComparison.Ordinal) == true); // replaced by id
        Assert.Contains("> go", shown);
        Assert.Contains("? Run rm? [once / reject]", shown);
        Assert.Equal("Run rm?", HostedSessions.LastWords(sid)); // the question waits for the user

        // the running turn is not counted yet; the input is counted without its cached part, as in the old log
        var usage = HostedSessions.TurnUsage(sid)!;
        Assert.Equal((6L, 3L, 4L), (usage["input"]!.GetValue<long>(), usage["output"]!.GetValue<long>(), usage["cache_read"]!.GetValue<long>()));
        var totals = HostedSessions.Totals(sid)!;
        Assert.Equal((6L, 3L, 4L), (N(totals.Models["m"]!["input"]), N(totals.Models["m"]!["output"]), N(totals.Models["m"]!["cache_read"])));
        Assert.Equal(10L, totals.LastInput);

        var talk = HostedSessions.Conversation(sid);
        Assert.Contains(talk, m => Py.AsString(m["who"]) == "user" && Py.AsString(m["text"]) == "go");
        Assert.Contains(talk, m => Py.AsString(m["who"]) == "assistant" && Py.AsString(m["text"]) == "first answer");
        Assert.All(talk.Where(m => Py.AsString(m["who"]) == "user"), m => Assert.Equal("2026-12-01T10:00:00Z", Py.AsString(m["at"])));
    }

    [Fact]
    public void An_old_opencode_log_without_a_format_is_still_read_as_opencode_run_output()
    {
        var sid = "opencode-0000beef";
        HostedSessions.Write(new JsonObject { ["sid"] = sid, ["tool"] = "opencode", ["status"] = "idle" });
        JsonObject[] rows =
        [
            new() { ["aiflow"] = "turn", ["model"] = "m", ["prompt_at"] = "2026-11-01T10:00:00Z", ["prompt"] = "go" },
            new() { ["type"] = "step_start", ["sessionID"] = "ses_1", ["part"] = new JsonObject { ["type"] = "step-start" } },
            new() { ["type"] = "text", ["sessionID"] = "ses_1", ["part"] = new JsonObject { ["type"] = "text", ["text"] = "old answer" } },
            new()
            {
                ["type"] = "step_finish",
                ["sessionID"] = "ses_1",
                ["part"] = new JsonObject
                {
                    ["reason"] = "stop",
                    ["tokens"] = new JsonObject
                    {
                        ["input"] = 700, ["output"] = 100, ["reasoning"] = 50,
                        ["cache"] = new JsonObject { ["read"] = 200, ["write"] = 10 },
                    },
                },
            },
        ];
        File.WriteAllText(HostedSessions.EventLog(sid), string.Concat(rows.Select(r => PyJson.Line(r) + "\n")));

        Assert.False(HolderEvents.IsFormat(HostedSessions.Read(sid)));
        Assert.Contains(HostedSessions.Lines(sid), l => l.Talk == "old answer");
        var usage = HostedSessions.TurnUsage(sid)!;
        Assert.Equal((500L, 150L, 200L, 10L),
            (N(usage["input"]), N(usage["output"]), N(usage["cache_read"]), N(usage["cache_write"])));
        var totals = HostedSessions.Totals(sid)!;
        Assert.Equal(500L, N(totals.Models["m"]!["input"]));
        Assert.Equal(710L, totals.LastInput);
        Assert.Contains(HostedSessions.Conversation(sid), m => Py.AsString(m["who"]) == "assistant" && Py.AsString(m["text"]) == "old answer");
    }

    [Fact]
    public void The_version_of_opencode_is_asked_again_after_its_program_changes()
    {
        Opencode.ForgetMajors();
        var exe = Program("opencode");
        var version = "1.19.5";
        var asked = 0;
        ProcessResult Run(IReadOnlyList<string> cmd, string? cwd, int timeout, IReadOnlyDictionary<string, string>? env)
        {
            asked++;
            return new ProcessResult(cmd, 0, version + "\n", string.Empty);
        }

        try
        {
            Assert.Equal(1, Opencode.Major(exe, Run));
            Assert.Equal(1, Opencode.Major(exe, Run));
            Assert.Equal(1, asked); // cached while the program is the same

            version = "opencode v2.2.0";
            File.SetLastWriteTimeUtc(exe, File.GetLastWriteTimeUtc(exe).AddMinutes(5)); // updated in place

            Assert.Equal(2, Opencode.Major(exe, Run));
            Assert.Equal("2.2.0", Opencode.Version(exe, Run));
            Assert.Equal(2, asked);
        }
        finally
        {
            Opencode.ForgetMajors();
        }
    }
}
