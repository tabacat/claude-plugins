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

    [Fact]
    public void Failing_user_command_leaves_an_empty_line()
    {
        Settings(Path.Combine(Config, "settings.json"), "my-line");
        using var stdin = new MemoryStream(Encoding.UTF8.GetBytes(PyJson.Line(Payload())));
        using var stdout = new StringWriter();

        var code = StatuslineHook.Run(stdin, stdout, Seams, (_, _, _) => throw new InvalidOperationException("boom"));

        Assert.Equal((0, string.Empty), (code, stdout.ToString()));
    }
}
