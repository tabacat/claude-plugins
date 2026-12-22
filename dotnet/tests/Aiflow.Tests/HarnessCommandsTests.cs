using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Service;
using Aiflow.Service.Desktop;
using Aiflow.Testing;

namespace Aiflow.Tests;

/// <summary>
/// <c>aiflow plugin update</c>, <c>aiflow mcp install</c> and <c>aiflow update --harness</c>: the harness is named
/// explicitly, everything is checked before a step runs, <c>claude</c> is a recording fake and the Claude app config is a
/// temporary file.
/// </summary>
public sealed class HarnessCommandsTests : CliCase
{
    private const string ClaudeExe = "/usr/bin/claude";
    private string _plugins = """[{"id":"aiflow@local","scope":"user"},{"id":"other@local"},{"id":"aiflow@team","scope":"project"},{"id":"aiflow@local","scope":"project"}]""";
    private int _applied;
    private int _callsAtApply = -1;

    public HarnessCommandsTests()
    {
        Runner.Answer = call => call.Cmd.Skip(1).SequenceEqual(["plugin", "list", "--json"])
            ? RecordingRunner.Result(call, stdout: _plugins)
            : RecordingRunner.Result(call);
        ApplyUpdate = () =>
        {
            _applied++;
            _callsAtApply = Runner.Calls.Count;
            return "installing";
        };
    }

    private static string Line(IReadOnlyList<string> args) => string.Join(' ', args);

    [Theory]
    [InlineData("plugin", "update")]
    [InlineData("mcp", "install")]
    [InlineData("plugin", "update", "--harness", "cursor")]
    [InlineData("mcp", "install", "--harness", "cursor")]
    [InlineData("update", "--harness", "cursor")]
    public void A_missing_or_unknown_harness_is_an_error_that_lists_the_known_ones(params string[] args)
    {
        Tools["claude"] = ClaudeExe;

        var (code, stdout, stderr) = Run(args);

        Assert.Equal((1, string.Empty), (code, stdout));
        Assert.Contains("claude-code, claude-desktop", stderr);
        Assert.Empty(Runner.Calls);
        Assert.Equal(0, _applied);
    }

    [Theory]
    [InlineData("plugin", "update", "--harness", "claude-desktop")]
    [InlineData("update", "--harness", "claude-code", "--harness", "claude-desktop")]
    public void A_harness_without_a_plugin_is_refused_before_anything_runs(params string[] args)
    {
        Tools["claude"] = ClaudeExe;

        var (code, _, stderr) = Run(args);

        Assert.Equal(1, code);
        Assert.Contains("claude-desktop", stderr);
        Assert.Contains("plugin update", stderr);
        Assert.Empty(Runner.Calls);
        Assert.Equal(0, _applied);
    }

    [Fact]
    public void Plugin_update_updates_each_marketplace_the_plugin_came_from()
    {
        Tools["claude"] = ClaudeExe;

        var (code, stdout, stderr) = Run("plugin", "update", "--harness", "claude-code");

        Assert.Equal((0, string.Empty), (code, stderr));
        Assert.Equal(
            ["plugin list --json", "plugin marketplace update local", "plugin update aiflow@local", "plugin marketplace update team", "plugin update aiflow@team"],
            Runner.Args.Select(Line));
        Assert.All(Runner.Calls, c => Assert.Equal(ClaudeExe, c.Cmd[0]));
        Assert.StartsWith("claude-code: ", stdout, StringComparison.Ordinal);
        Assert.Contains("до перезапуска", stdout);
    }

    [Fact]
    public void Plugin_update_without_the_plugin_installed_names_the_install_commands()
    {
        Tools["claude"] = ClaudeExe;
        _plugins = """[{"id":"other@local"}]""";

        var (code, _, stderr) = Run("plugin", "update", "--harness", "claude-code");

        Assert.Equal(1, code);
        Assert.Contains("плагин aiflow не установлен", stderr);
        Assert.Contains("claude plugin install aiflow@<marketplace>", stderr);
        Assert.Single(Runner.Calls);
    }

    [Fact]
    public void Plugin_update_without_claude_names_the_manual_commands()
    {
        var (code, _, stderr) = Run("plugin", "update", "--harness", "claude-code");

        Assert.Equal(1, code);
        Assert.Contains("claude не найдена", stderr);
        Assert.Contains("claude plugin update aiflow@<marketplace>", stderr);
        Assert.Empty(Runner.Calls);
    }

    [Fact]
    public void A_failed_claude_command_gives_the_rest_to_run_by_hand()
    {
        Tools["claude"] = ClaudeExe;
        _plugins = """[{"id":"aiflow@local"}]""";
        var answer = Runner.Answer;
        Runner.Answer = call => call.Cmd.Contains("marketplace")
            ? RecordingRunner.Result(call, 1, stderr: "network is down")
            : answer(call);

        var (code, stdout, stderr) = Run("plugin", "update", "--harness", "claude-code");

        Assert.Equal((1, string.Empty), (code, stdout));
        Assert.Contains("network is down", stderr);
        Assert.Contains("Выполните вручную:\n  claude plugin marketplace update local\n  claude plugin update aiflow@local", stderr);
        Assert.Equal(2, Runner.Calls.Count);
    }

    [Fact]
    public void Update_applies_the_app_then_updates_the_plugin()
    {
        Tools["claude"] = ClaudeExe;
        CheckUpdate = () => AppUpdate.Compare("1.0.4", "1.0.9");

        var (code, stdout, stderr) = Run("update", "--harness", "claude-code", "--harness", "claude-code");

        Assert.Equal((0, string.Empty), (code, stderr));
        Assert.Equal((1, 0), (_applied, _callsAtApply));
        Assert.Equal(5, Runner.Calls.Count);
        Assert.True(stdout.IndexOf("installing", StringComparison.Ordinal) < stdout.IndexOf("claude-code:", StringComparison.Ordinal));
    }

    [Fact]
    public void Update_of_the_latest_app_still_updates_the_plugin()
    {
        Tools["claude"] = ClaudeExe;
        CheckUpdate = () => AppUpdate.Compare("1.0.9", "1.0.9");

        var (code, stdout, _) = Run("update", "--harness", "claude-code");

        Assert.Equal(0, code);
        Assert.StartsWith("aiflow 1.0.9 — последняя версия\n", stdout, StringComparison.Ordinal);
        Assert.Equal(0, _applied);
        Assert.Equal(5, Runner.Calls.Count);
    }

    [Fact]
    public void A_failed_app_step_runs_no_plugin_step()
    {
        Tools["claude"] = ClaudeExe;
        CheckUpdate = () => throw new AiflowError("GitHub did not answer");

        Assert.Equal((1, string.Empty, "aiflow: GitHub did not answer\n"), Run("update", "--harness", "claude-code"));
        Assert.Empty(Runner.Calls);
    }

    [Fact]
    public void A_failed_plugin_step_keeps_the_app_update_and_exits_1()
    {
        CheckUpdate = () => AppUpdate.Compare("1.0.4", "1.0.9");

        var (code, stdout, stderr) = Run("update", "--harness", "claude-code");

        Assert.Equal(1, code);
        Assert.Equal(1, _applied);
        Assert.EndsWith("installing\n", stdout, StringComparison.Ordinal);
        Assert.Contains("claude plugin update aiflow@<marketplace>", stderr);
    }

    [Fact]
    public void Update_check_runs_no_plugin_step()
    {
        Tools["claude"] = ClaudeExe;
        CheckUpdate = () => AppUpdate.Compare("1.0.4", "1.0.9");

        Assert.Equal(0, Run("update", "--check", "--harness", "claude-code").Code);
        Assert.Equal(0, _applied);
        Assert.Empty(Runner.Calls);
    }

    [Fact]
    public void Mcp_install_in_claude_code_with_the_plugin_changes_nothing()
    {
        Tools["claude"] = ClaudeExe;

        var (code, stdout, _) = Run("mcp", "install", "--harness", "claude-code");

        Assert.Equal(0, code);
        Assert.Contains("объявлен плагином", stdout);
        Assert.Equal(["plugin list --json"], Runner.Args.Select(Line));
    }

    [Fact]
    public void Mcp_install_in_claude_code_without_the_plugin_adds_it_at_user_scope()
    {
        Tools["claude"] = ClaudeExe;
        _plugins = "[]";
        var answer = Runner.Answer;
        Runner.Answer = call => call.Cmd.Contains("get") ? RecordingRunner.Result(call, 1) : answer(call);
        var exe = JsonRead.Str(Autostart.DesktopEntry(Desktop)["command"]);

        var (code, _, stderr) = Run("mcp", "install", "--harness", "claude-code");

        Assert.Equal((0, string.Empty), (code, stderr));
        Assert.Equal(["plugin list --json", "mcp get aiflow", $"mcp add --transport stdio --scope user aiflow -- {exe} mcp"],
            Runner.Args.Select(Line));
    }

    [Fact]
    public void Mcp_install_in_claude_code_skips_an_entry_that_is_there()
    {
        Tools["claude"] = ClaudeExe;
        _plugins = "[]";

        Assert.Equal(0, Run("mcp", "install", "--harness", "claude-code").Code);
        Assert.Equal(["plugin list --json", "mcp get aiflow"], Runner.Args.Select(Line));
    }

    [Fact]
    public void Mcp_install_in_claude_desktop_keeps_the_rest_and_a_second_run_changes_no_byte()
    {
        var file = Path.Combine(Tmp, "user", ".config", "Claude", "claude_desktop_config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, """{"theme":"dark","mcpServers":{"other":{"command":"x"}},"zoom":2}""" + "\n");

        var (code, stdout, stderr) = Run("mcp", "install", "--harness", "claude-desktop");

        Assert.Equal((0, string.Empty), (code, stderr));
        Assert.Contains("mcpServers.aiflow добавлен", stdout);
        Assert.Contains("Перезапустите приложение Claude", stdout);
        var config = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        Assert.Equal(["theme", "mcpServers", "zoom"], config.Select(p => p.Key));
        Assert.Equal(["other", "aiflow"], config["mcpServers"]!.AsObject().Select(p => p.Key));
        Assert.True(JsonNode.DeepEquals(Autostart.DesktopEntry(Desktop), config["mcpServers"]!["aiflow"]));

        var bytes = File.ReadAllBytes(file);
        var written = File.GetLastWriteTimeUtc(file);
        var again = Run("mcp", "install", "--harness", "claude-desktop");
        Assert.Equal(0, again.Code);
        Assert.Contains("уже такой", again.Out);
        Assert.Equal(bytes, File.ReadAllBytes(file));
        Assert.Equal(written, File.GetLastWriteTimeUtc(file));
        Assert.Empty(Runner.Calls);
    }

    [Fact]
    public void Mcp_install_in_claude_desktop_updates_the_regular_and_the_store_config_and_replaces_an_old_entry()
    {
        var roaming = Path.Combine(Tmp, "roaming");
        var local = Path.Combine(Tmp, "local");
        Variables["APPDATA"] = roaming;
        Variables["LOCALAPPDATA"] = local;
        HarnessEnv = HarnessEnv with { Platform = "windows" };
        var regular = Path.Combine(roaming, "Claude", "claude_desktop_config.json");
        var store = Path.Combine(local, "Packages", "Claude_abc123", "LocalCache", "Roaming", "Claude", "claude_desktop_config.json");
        Directory.CreateDirectory(Path.Combine(local, "Packages", "Microsoft.Other_1"));
        foreach (var file in new[] { regular, store })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, """{"mcpServers":{"aiflow":{"command":"/old/aiflow","args":["mcp"]}}}""");
        }

        var (code, stdout, _) = Run("mcp", "install", "--harness", "claude-desktop");

        Assert.Equal(0, code);
        Assert.Equal(2, stdout.Split("mcpServers.aiflow заменён").Length - 1);
        foreach (var file in new[] { regular, store })
        {
            Assert.True(JsonNode.DeepEquals(Autostart.DesktopEntry(Desktop), JsonNode.Parse(File.ReadAllText(file))!["mcpServers"]!["aiflow"]));
        }
    }

    [Fact]
    public void Mcp_install_in_claude_desktop_without_a_config_lists_every_searched_path()
    {
        Variables["APPDATA"] = Path.Combine(Tmp, "roaming");
        Variables["LOCALAPPDATA"] = Path.Combine(Tmp, "local");
        HarnessEnv = HarnessEnv with { Platform = "windows" };

        var (code, _, stderr) = Run("mcp", "install", "--harness", "claude-desktop");

        Assert.Equal(1, code);
        Assert.Contains(Path.Combine(Tmp, "roaming", "Claude", "claude_desktop_config.json"), stderr);
        Assert.Contains(Path.Combine(Tmp, "local", "Packages"), stderr);
    }

    [Fact]
    public void Mcp_install_leaves_an_invalid_config_untouched()
    {
        var file = Path.Combine(Tmp, "user", ".config", "Claude", "claude_desktop_config.json");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "{ not json");

        var (code, _, stderr) = Run("mcp", "install", "--harness", "claude-desktop");

        Assert.Equal(1, code);
        Assert.Contains("не изменён", stderr);
        Assert.Equal("{ not json", File.ReadAllText(file));
    }
}
