using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Service.Desktop;
using Aiflow.Service.Harness;
using Aiflow.Testing;

namespace Aiflow.Tests;

/// <summary>
/// <c>aiflow plugin install|update</c> and <c>aiflow mcp install</c> for Codex, Gemini CLI, Qwen Code and opencode: the
/// app writes the plugin into its home folder and the CLI (a recording fake) installs it from there.
/// </summary>
public sealed class PluginHarnessTests : CliCase
{
    private const string Version = "1.2.3";

    public PluginHarnessTests()
    {
        HarnessEnv = HarnessEnv with { AppVersion = Version };
    }

    private static string Line(IReadOnlyList<string> args) => string.Join(' ', args);

    private string Staged(string tool) => PluginStage.PluginFolder(Env.AiflowHome, tool);

    private string Binary => JsonRead.Str(Autostart.DesktopEntry(Desktop)["command"]);

    private static JsonObject Json(string path) => JsonNode.Parse(File.ReadAllText(path))!.AsObject();

    [Theory]
    [InlineData("codex")]
    [InlineData("gemini")]
    [InlineData("qwen")]
    public void Mcp_install_of_a_cli_with_a_plugin_names_the_plugin_install(string tool)
    {
        Tools[tool] = "/usr/bin/" + tool;

        var (code, stdout, stderr) = Run("mcp", "install", "--harness", tool);

        Assert.Equal((1, string.Empty), (code, stdout));
        Assert.Contains($"aiflow plugin install --harness {tool}", stderr);
        Assert.Empty(Runner.Calls);
    }

    [Theory]
    [InlineData("claude-code", "claude plugin install aiflow@")]
    [InlineData("claude-desktop", "aiflow mcp install --harness claude-desktop")]
    public void Plugin_install_of_a_claude_harness_is_refused_with_what_to_use(string harness, string hint)
    {
        Tools["claude"] = "/usr/bin/claude";

        var (code, _, stderr) = Run("plugin", "install", "--harness", harness);

        Assert.Equal(1, code);
        Assert.Contains("plugin install", stderr);
        Assert.Contains(hint, stderr);
        Assert.Empty(Runner.Calls);
    }

    [Fact]
    public void Codex_install_writes_the_marketplace_then_adds_it_and_the_plugin()
    {
        Tools["codex"] = "/usr/bin/codex";

        var (code, stdout, stderr) = Run("plugin", "install", "--harness", "codex");

        Assert.Equal((0, string.Empty), (code, stderr));
        Assert.Equal([$"plugin marketplace add {PluginStage.Root(Env.AiflowHome, "codex")}", "plugin add aiflow@aiflow-local --json"],
            Runner.Args.Select(Line));
        Assert.All(Runner.Calls, c => Assert.Equal("/usr/bin/codex", c.Cmd[0]));
        Assert.StartsWith("codex: ", stdout, StringComparison.Ordinal);
        Assert.Contains("доверитесь", stdout);

        var plugin = Staged("codex");
        Assert.Equal(Version, PluginStage.Version(plugin));
        Assert.Equal(Version, JsonRead.Str(Json(Path.Combine(plugin, ".codex-plugin", "plugin.json"))["version"]));
        Assert.Equal(Binary, JsonRead.Str(Json(Path.Combine(plugin, "mcp.json"))["mcpServers"]!["aiflow"]!["command"]));
        Assert.True(File.Exists(Path.Combine(plugin, "skills", "intake", "SKILL.md")));
        Assert.True(File.Exists(Path.Combine(plugin, "AIFLOW.md")));
        Assert.True(File.Exists(Path.Combine(PluginStage.Root(Env.AiflowHome, "codex"), ".agents", "plugins", "marketplace.json")));
    }

    [Fact]
    public void A_staged_plugin_is_written_again_only_for_a_new_app_version()
    {
        Tools["codex"] = "/usr/bin/codex";
        var plugin = Staged("codex");
        Assert.Equal(0, Run("plugin", "install", "--harness", "codex").Code);
        var extra = Path.Combine(plugin, "left-over.txt");
        File.WriteAllText(extra, "x");

        var same = Run("plugin", "update", "--harness", "codex");
        Assert.Equal(0, same.Code);
        Assert.Contains("уже записан", same.Out);
        Assert.True(File.Exists(extra));

        HarnessEnv = HarnessEnv with { AppVersion = "1.2.4" };
        Assert.Equal(0, Run("plugin", "update", "--harness", "codex").Code);
        Assert.False(File.Exists(extra));
        Assert.Equal("1.2.4", PluginStage.Version(plugin));
        Assert.Equal(6, Runner.Calls.Count);
    }

    [Fact]
    public void Codex_install_without_codex_still_writes_the_plugin_and_names_the_commands()
    {
        var (code, _, stderr) = Run("plugin", "install", "--harness", "codex");

        Assert.Equal(1, code);
        Assert.Contains("Codex не найден", stderr);
        Assert.Contains("codex plugin marketplace add ", stderr);
        Assert.Contains("codex plugin add aiflow@aiflow-local --json", stderr);
        Assert.Equal(Version, PluginStage.Version(Staged("codex")));
        Assert.Empty(Runner.Calls);
    }

    [Fact]
    public void A_failed_codex_command_gives_the_rest_to_run_by_hand()
    {
        Tools["codex"] = "/usr/bin/codex";
        Runner.Answer = call => call.Cmd.Contains("marketplace") ? RecordingRunner.Result(call, 1, stderr: "bad marketplace") : RecordingRunner.Result(call);

        var (code, _, stderr) = Run("plugin", "install", "--harness", "codex");

        Assert.Equal(1, code);
        Assert.Contains("bad marketplace", stderr);
        Assert.Contains("codex plugin add aiflow@aiflow-local --json", stderr);
        Assert.Single(Runner.Calls);
    }

    [Fact]
    public void Codex_plugin_row_reads_the_installed_version_from_the_plugin_list()
    {
        Tools["codex"] = "/usr/bin/codex";
        Runner.Answer = call => RecordingRunner.Result(call, stdout:
            """{"installed":[{"name":"other","marketplaceName":"x","version":"9"},{"name":"aiflow","marketplaceName":"aiflow-local","version":"1.2.0"}]}""");

        var entry = new Harnesses(HarnessEnv).Get("codex").InstalledPlugin();

        Assert.Equal(new PluginEntry(true, "1.2.0", Version), entry);
        Assert.Equal(["plugin list --json"], Runner.Args.Select(Line));
    }

    [Theory]
    [InlineData(1, "error: unrecognized subcommand 'list'")]
    [InlineData(0, "not json")]
    [InlineData(0, "[]")]
    [InlineData(0, """{"plugins":[]}""")]
    public void Codex_plugin_row_stays_when_the_plugin_list_fails_or_has_another_shape(int exit, string stdout)
    {
        Tools["codex"] = "/usr/bin/codex";
        Runner.Answer = call => RecordingRunner.Result(call, exit, stdout: stdout);

        var entry = new Harnesses(HarnessEnv).Get("codex").InstalledPlugin();

        Assert.Equal(new PluginEntry(false, null, Version), entry);
    }

    [Theory]
    [InlineData("gemini", ".gemini", "gemini-extension.json", " --consent")]
    [InlineData("qwen", ".qwen", "qwen-extension.json", "")]
    public void An_extension_is_installed_from_the_staged_folder_then_updated(string tool, string home, string manifest, string consent)
    {
        Tools[tool] = "/usr/bin/" + tool;

        var (code, stdout, stderr) = Run("plugin", "install", "--harness", tool);

        Assert.Equal((0, string.Empty), (code, stderr));
        Assert.Contains("новую сессию", stdout);
        var staged = Staged(tool);
        Assert.Equal([$"extensions install {staged}{consent}"], Runner.Args.Select(Line));
        var json = Json(Path.Combine(staged, manifest));
        Assert.Equal((Version, "AIFLOW.md"), (JsonRead.Str(json["version"]), JsonRead.Str(json["contextFileName"])));
        Assert.Equal(Binary, JsonRead.Str(json["mcpServers"]!["aiflow"]!["command"]));
        Assert.True(File.Exists(Path.Combine(staged, "hooks", "hooks.json")));

        // the CLI copied it: the next run updates the copy, and the row reads its stamp
        var installed = Path.Combine(Tmp, "user", home, "extensions", "aiflow");
        Directory.CreateDirectory(installed);
        File.Copy(Path.Combine(staged, manifest), Path.Combine(installed, manifest));
        File.WriteAllText(Path.Combine(installed, PluginStage.Stamp), "1.2.2\n");
        Assert.Equal(0, Run("plugin", "update", "--harness", tool).Code);
        Assert.Equal("extensions update aiflow", Line(Runner.Args[^1]));
        Assert.Equal(new PluginEntry(true, "1.2.2", Version), new Harnesses(HarnessEnv).Get(tool).InstalledPlugin());
    }

    [Fact]
    public void An_extension_row_without_the_cli_is_empty_and_without_the_copy_is_not_installed()
    {
        Assert.Null(new Harnesses(HarnessEnv).Get("gemini").InstalledPlugin());
        Tools["gemini"] = "/usr/bin/gemini";
        Assert.Equal(new PluginEntry(false, null, Version), new Harnesses(HarnessEnv).Get("gemini").InstalledPlugin());
    }

    private string OpencodeConfig => Path.Combine(Tmp, "user", ".config", "opencode", "opencode.json");

    [Fact]
    public void Opencode_install_points_the_config_at_the_staged_plugin_and_a_second_run_changes_no_byte()
    {
        Tools["opencode"] = "/usr/bin/opencode";
        Directory.CreateDirectory(Path.GetDirectoryName(OpencodeConfig)!);
        File.WriteAllText(OpencodeConfig, """{"theme":"x","skills":{"paths":["/mine"]},"mcp":{"other":{"type":"remote"}}}""" + "\n");

        var (code, stdout, stderr) = Run("plugin", "install", "--harness", "opencode");

        Assert.Equal((0, string.Empty), (code, stderr));
        Assert.Contains("записан", stdout);
        Assert.Empty(Runner.Calls);
        var staged = Staged("opencode").Replace('\\', '/');
        var config = Json(OpencodeConfig);
        Assert.Equal(["theme", "skills", "mcp", "agent"], config.Select(p => p.Key));
        Assert.Equal(["/mine", staged + "/skills"], config["skills"]!["paths"]!.AsArray().Select(p => JsonRead.Str(p)));
        Assert.Equal(["other", "aiflow"], config["mcp"]!.AsObject().Select(p => p.Key));
        Assert.Equal("local", JsonRead.Str(config["mcp"]!["aiflow"]!["type"]));
        Assert.Equal([Binary, "mcp"], config["mcp"]!["aiflow"]!["command"]!.AsArray().Select(p => JsonRead.Str(p)));
        Assert.Equal("{file:" + staged + "/AIFLOW.md}", JsonRead.Str(config["agent"]!["aiflow"]!["prompt"]));
        Assert.Equal(new PluginEntry(true, Version, Version), new Harnesses(HarnessEnv).Get("opencode").InstalledPlugin());

        var bytes = File.ReadAllBytes(OpencodeConfig);
        var again = Run("plugin", "update", "--harness", "opencode");
        Assert.Equal(0, again.Code);
        Assert.Contains("уже настроен", again.Out);
        Assert.Equal(bytes, File.ReadAllBytes(OpencodeConfig));
    }

    [Fact]
    public void Opencode_config_with_comments_is_left_untouched_with_the_keys_to_add()
    {
        Tools["opencode"] = "/usr/bin/opencode";
        Directory.CreateDirectory(Path.GetDirectoryName(OpencodeConfig)!);
        const string Text = "{\n  // mine\n  \"theme\": \"x\"\n}\n";
        File.WriteAllText(OpencodeConfig, Text);

        var (code, _, stderr) = Run("plugin", "install", "--harness", "opencode");

        Assert.Equal(1, code);
        Assert.Contains("не изменён", stderr);
        Assert.Contains("\"mcp.aiflow\" = ", stderr);
        Assert.Contains("\"skills.paths\" = ", stderr);
        Assert.Equal(Text, File.ReadAllText(OpencodeConfig));
        Assert.Equal(new PluginEntry(false, null, Version), new Harnesses(HarnessEnv).Get("opencode").InstalledPlugin());
    }

    [Fact]
    public void Opencode_mcp_install_writes_only_the_server_into_the_chosen_config()
    {
        Tools["opencode"] = "/usr/bin/opencode";
        var chosen = Path.Combine(Tmp, "custom", "oc.json");
        Variables["OPENCODE_CONFIG"] = chosen;

        var (code, _, stderr) = Run("mcp", "install", "--harness", "opencode");

        Assert.Equal((0, string.Empty), (code, stderr));
        Assert.Equal(["mcp"], Json(chosen).Select(p => p.Key));
        Assert.False(File.Exists(OpencodeConfig));
        Assert.False(Directory.Exists(Staged("opencode")));
    }

    [Fact]
    public void Opencode_install_without_opencode_names_the_keys_to_add()
    {
        var (code, _, stderr) = Run("plugin", "install", "--harness", "opencode");

        Assert.Equal(1, code);
        Assert.Contains("opencode не найден", stderr);
        Assert.Contains("\"agent.aiflow\" = ", stderr);
        Assert.False(File.Exists(OpencodeConfig));
    }
}
