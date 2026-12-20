using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Hooks;

namespace Aiflow.Tests.Hooks;

/// <summary><c>aiflow hook statusline</c>: the Claude limits snapshot, then the user's own statusLine command.</summary>
public sealed class StatuslineHookTests : HookCase
{
    public StatuslineHookTests()
    {
        // never the statusLine of this machine's user
        Config = Path.Combine(Tmp, "claude-config");
        Directory.CreateDirectory(Config);
        Variables["CLAUDE_CONFIG_DIR"] = Config;
    }

    private string Config { get; }

    private string SnapshotPath => Path.Combine(Home, "limits", "claude.json");

    private static JsonObject Limits(double used) => new()
    {
        ["five_hour"] = new JsonObject { ["used_percentage"] = used, ["resets_at"] = 1772366400 },
    };

    private JsonObject Payload(JsonObject? limits = null, double apiMs = 1200) => new()
    {
        ["session_id"] = SessionId,
        ["cwd"] = Tmp,
        ["workspace"] = new JsonObject { ["current_dir"] = Tmp },
        ["cost"] = new JsonObject { ["total_api_duration_ms"] = apiMs },
        ["rate_limits"] = limits,
    };

    private static void Settings(string path, string command) =>
        PyJson.Write(path, new JsonObject { ["statusLine"] = new JsonObject { ["type"] = "command", ["command"] = command } });

    [Fact]
    public void Hook_writes_the_snapshot_and_prints_nothing_without_a_statusline_of_the_user()
    {
        var output = HookText("statusline", PyJson.Line(Payload(Limits(41))));

        Assert.Equal(string.Empty, output);
        var snapshot = (JsonObject)PyJson.Read(SnapshotPath)!;
        Assert.Equal(41, (double)snapshot["rate_limits"]!["five_hour"]!["used_percentage"]!);
        Assert.NotNull(Time.ParseIso(Py.AsString(snapshot["captured_at"])));
    }

    [Fact]
    public void Hook_survives_input_that_is_not_json()
    {
        Assert.Equal(string.Empty, HookText("statusline", "not json"));
        Assert.False(File.Exists(SnapshotPath));
    }

    [Fact]
    public void Marker_only_after_an_answer_and_never_over_real_data()
    {
        StatuslineHook.Record(Payload(apiMs: 0), Home, TimeProvider.System);
        Assert.False(File.Exists(SnapshotPath)); // no answer yet: nothing is known

        StatuslineHook.Record(Payload(), Home, TimeProvider.System);
        Assert.True(((JsonObject)PyJson.Read(SnapshotPath)!).ContainsKey("rate_limits"));
        Assert.Null(PyJson.Read(SnapshotPath)!["rate_limits"]);

        StatuslineHook.Record(Payload(Limits(12)), Home, TimeProvider.System);
        StatuslineHook.Record(Payload(), Home, TimeProvider.System);
        Assert.Equal(12, (double)PyJson.Read(SnapshotPath)!["rate_limits"]!["five_hour"]!["used_percentage"]!);
    }

    [Fact]
    public void User_command_comes_from_the_nearest_settings_and_skips_this_hook()
    {
        var project = Path.Combine(Tmp, "proj");
        Settings(Path.Combine(project, ".claude", "settings.local.json"), "aiflow hook statusline");
        Settings(Path.Combine(project, ".claude", "settings.json"), "bash ~/.claude/line.sh");
        Settings(Path.Combine(Config, "settings.json"), "npx ccline");

        Assert.Equal("bash ~/.claude/line.sh", StatuslineHook.UserCommand(project, Variables.GetValueOrDefault));

        File.Delete(Path.Combine(project, ".claude", "settings.json"));
        Assert.Equal("npx ccline", StatuslineHook.UserCommand(project, Variables.GetValueOrDefault));

        Settings(Path.Combine(Config, "settings.json"), "\"C:/tools/aiflow.exe\" hook statusline");
        Assert.Null(StatuslineHook.UserCommand(project, Variables.GetValueOrDefault));
    }

    [Fact]
    public void User_command_gets_the_same_input_in_the_session_folder_and_its_output_is_the_line()
    {
        Settings(Path.Combine(Config, "settings.json"), "my-line");
        var text = PyJson.Line(Payload(Limits(7)));
        var calls = new List<(string Command, string Cwd, string Input)>();
        using var stdin = new MemoryStream(Encoding.UTF8.GetBytes(text));
        using var stdout = new StringWriter();

        var code = StatuslineHook.Run(stdin, stdout, Seams, (command, cwd, input) =>
        {
            calls.Add((command, cwd, input));
            return "Opus · 7%";
        });

        Assert.Equal((0, "Opus · 7%"), (code, stdout.ToString()));
        Assert.Equal(("my-line", Tmp, text), Assert.Single(calls));
        Assert.True(File.Exists(SnapshotPath));
    }

    private static JsonObject Window(long size, long input, long write, long read) => new()
    {
        ["total_input_tokens"] = 9_999_999, // cumulative: never the context
        ["context_window_size"] = size,
        ["used_percentage"] = 99, // relative to the auto-compact limit: never shown
        ["current_usage"] = new JsonObject
        {
            ["input_tokens"] = input,
            ["output_tokens"] = 500,
            ["cache_creation_input_tokens"] = write,
            ["cache_read_input_tokens"] = read,
        },
    };

    private string Line(JsonObject payload, StatuslineHook.RunCommand? run = null)
    {
        using var stdin = new MemoryStream(Encoding.UTF8.GetBytes(PyJson.Line(payload)));
        using var stdout = new StringWriter();
        Assert.Equal(0, StatuslineHook.Run(stdin, stdout, Seams, run));
        return stdout.ToString();
    }

    [Fact]
    public void Context_is_the_input_of_the_last_answer_over_the_window()
    {
        var payload = Payload();
        payload["context_window"] = Window(200_000, 2_000, 12_000, 70_000);
        Assert.Equal("84k / 200k", Line(payload));

        payload["context_window"] = Window(1_000_000, 100, 0, 1_234_000 - 100);
        Assert.Equal("1.2M / 1.0M", Line(payload));

        payload["context_window"] = Window(200_000, 300, 0, 0);
        Assert.Equal("300 / 200k", Line(payload));
    }

    [Fact]
    public void Context_part_takes_the_smaller_of_the_model_window_and_the_launch_window()
    {
        var built = Payload();
        built["context_window"] = Window(1_000_000, 84_000, 0, 0);
        var payload = (JsonObject)JsonNode.Parse(built.ToJsonString())!; // as the hook reads it from stdin
        Assert.Equal("84k / 400k", StatuslineHook.ContextPart(payload, 400_000));
        Assert.Equal("84k / 1.0M", StatuslineHook.ContextPart(payload, 0));
        Assert.Equal("84k / 1.0M", StatuslineHook.ContextPart(payload, 2_000_000));
        Assert.Equal("84k / 1.0M", StatuslineHook.ContextPart(payload));
    }

    private void WriteGuard(string name, string text)
    {
        Directory.CreateDirectory(Path.Combine(Home, "guard"));
        File.WriteAllText(Path.Combine(Home, "guard", name), text);
    }

    [Fact]
    public void The_guard_window_of_the_session_is_the_limit_of_the_line()
    {
        const string sid = "1a24845c-704c-4d4d-b326-19b4e636e3d2";
        var payload = Payload();
        payload["session_id"] = sid;
        payload["context_window"] = Window(1_000_000, 84_000, 0, 0);
        Assert.Equal("84k / 1.0M", Line(payload)); // no guard file

        WriteGuard($"{sid}.json", """{"project": "p", "window": 220000}""");
        Assert.Equal("84k / 220k", Line(payload));

        WriteGuard($"{sid}.json", """{"project": "p"}""");
        Assert.Equal("84k / 1.0M", Line(payload));
        WriteGuard($"{sid}.json", "not json");
        Assert.Equal("84k / 1.0M", Line(payload));
        WriteGuard($"{sid}.json", "[220000]");
        Assert.Equal("84k / 1.0M", Line(payload));
        WriteGuard($"{sid}.json", """{"window": "big"}""");
        Assert.Equal("84k / 1.0M", Line(payload));
    }

    [Fact]
    public void A_session_id_that_climbs_out_of_the_guard_folder_reads_nothing()
    {
        File.WriteAllText(Path.Combine(Home, "config.json"), """{"window": 220000}""");
        var payload = Payload();
        payload["session_id"] = "../config";
        payload["context_window"] = Window(1_000_000, 84_000, 0, 0);
        Assert.Equal("84k / 1.0M", Line(payload));
        Assert.Equal(0, StatuslineHook.GuardWindow(payload, Home));
    }

    [Fact]
    public void Without_context_data_nothing_is_printed()
    {
        var payload = Payload();
        Assert.Equal(string.Empty, Line(payload));
        payload["context_window"] = new JsonObject { ["context_window_size"] = 200_000, ["current_usage"] = null };
        Assert.Equal(string.Empty, Line(payload));
    }

    [Fact]
    public void User_line_comes_first_then_the_context_on_the_same_line()
    {
        Settings(Path.Combine(Config, "settings.json"), "my-line");
        var payload = Payload();
        payload["context_window"] = Window(200_000, 84_000, 0, 0);

        Assert.Equal("Opus · 7% · 84k / 200k", Line(payload, (_, _, _) => "Opus · 7%\r\n"));
        Assert.Equal("84k / 200k", Line(payload, (_, _, _) => "\n"));
        Assert.Equal("84k / 200k", Line(payload, (_, _, _) => throw new InvalidOperationException("boom")));
        payload.Remove("context_window");
        Assert.Equal("Opus\n", Line(payload, (_, _, _) => "Opus\n")); // no context: the user's output as it was
    }

    [Theory]
    [InlineData(0, "0")]
    [InlineData(999, "999")]
    [InlineData(1_000, "1k")]
    [InlineData(84_499, "84k")]
    [InlineData(84_500, "85k")]
    [InlineData(1_000_000, "1.0M")]
    [InlineData(1_250_000, "1.3M")]
    public void Tokens_have_the_format_of_the_panel(long n, string text) => Assert.Equal(text, StatuslineHook.Tokens(n));

    [Fact]
    public void Failing_user_command_leaves_an_empty_line()
    {
        Settings(Path.Combine(Config, "settings.json"), "my-line");
        using var stdin = new MemoryStream(Encoding.UTF8.GetBytes(PyJson.Line(Payload())));
        using var stdout = new StringWriter();

        var code = StatuslineHook.Run(stdin, stdout, Seams, (_, _, _) => throw new InvalidOperationException("boom"));

        Assert.Equal((0, string.Empty), (code, stdout.ToString()));
    }

    private static JsonObject Window(double used, long resetsAt) => new() { ["used_percentage"] = used, ["resets_at"] = resetsAt };

    private double Stored(string key) =>
        (double)((JsonObject)PyJson.Read(SnapshotPath)!)["rate_limits"]![key]!["used_percentage"]!;

    [Fact]
    public void Older_session_never_lowers_the_use_of_the_same_window()
    {
        StatuslineHook.Record(Payload(Limits(40)), Home, TimeProvider.System);
        StatuslineHook.Record(Payload(Limits(30)), Home, TimeProvider.System); // a session that had not seen the 40

        Assert.Equal(40, Stored("five_hour"));

        StatuslineHook.Record(Payload(Limits(45)), Home, TimeProvider.System);
        Assert.Equal(45, Stored("five_hour"));
    }

    [Fact]
    public void Later_reset_replaces_an_earlier_one_is_ignored_window_by_window()
    {
        var stored = new JsonObject { ["five_hour"] = Window(80, 1000), ["seven_day"] = Window(50, 9000) };

        var newWindow = StatuslineHook.Merge(stored, new JsonObject { ["five_hour"] = Window(3, 19000), ["seven_day"] = Window(40, 9000) });
        var stale = StatuslineHook.Merge(stored, new JsonObject { ["five_hour"] = Window(10, 500), ["seven_day"] = Window(60, 9030) });
        var partial = StatuslineHook.Merge(stored, new JsonObject { ["five_hour"] = Window(85, 1000) });

        Assert.Equal((3.0, 19000L), ((double)newWindow["five_hour"]!["used_percentage"]!, (long)newWindow["five_hour"]!["resets_at"]!));
        Assert.Equal(50, (double)newWindow["seven_day"]!["used_percentage"]!); // same window: never lower
        Assert.Equal((80.0, 1000L), ((double)stale["five_hour"]!["used_percentage"]!, (long)stale["five_hour"]!["resets_at"]!));
        Assert.Equal(60, (double)stale["seven_day"]!["used_percentage"]!); // the same window within a minute, higher
        Assert.Equal(85, (double)partial["five_hour"]!["used_percentage"]!);
        Assert.Equal(50, (double)partial["seven_day"]!["used_percentage"]!); // a window the session did not send stays
    }

    [Fact]
    public void Damaged_snapshot_is_replaced_and_the_hook_does_not_throw()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SnapshotPath)!);
        File.WriteAllText(SnapshotPath, "{not json");

        StatuslineHook.Record(Payload(Limits(12)), Home, TimeProvider.System);

        Assert.Equal(12, Stored("five_hour"));
    }
}
