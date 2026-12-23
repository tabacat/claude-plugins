using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;
using Aiflow.Service.CliTools;

namespace Aiflow.Service.Tests;

/// <summary>
/// The agent CLIs of the «Tools» card: what the detector makes of the probes (states, timeouts, cache, the plugin row)
/// and the tool actions of the panel over the service file.
/// </summary>
public sealed class CliToolsTests : PanelCase
{
    private readonly Dictionary<string, Func<IReadOnlyList<string>, ProcessResult>> _answers = [];
    private readonly List<string> _calls = [];

    public CliToolsTests()
    {
        Seams = Seams with
        {
            Run = (cmd, cwd, timeout, env) =>
            {
                var line = string.Join(' ', cmd);
                lock (_calls)
                {
                    _calls.Add(line);
                }

                return _answers.TryGetValue(line, out var answer) ? answer(cmd) : new ProcessResult(cmd, 0, string.Empty, string.Empty);
            },
        };
    }

    private void Answer(string line, string stdout = "", int exit = 0) =>
        _answers[line] = cmd => new ProcessResult(cmd, exit, stdout, exit == 0 ? string.Empty : "not signed in");

    private int Calls(string line)
    {
        lock (_calls)
        {
            return _calls.Count(c => c == line);
        }
    }

    private static JsonObject Row(JsonObject tools, string id) =>
        tools["tools"]!.AsArray().OfType<JsonObject>().Single(t => JsonRead.AsString(t["id"]) == id);

    private static void Enable(string id, bool on) =>
        GlobalSettings.EditTools(tools =>
        {
            tools[id] = new JsonObject { ["enabled"] = on };
            return null;
        });

    [Fact]
    public void Each_cli_gets_its_state_from_the_probes_and_the_service_file()
    {
        Programs.UnionWith(["claude", "codex", "agy", "cursor-agent"]);
        Answer("claude --version", "2.1.3 (Claude Code)\n");
        Answer("codex login status", exit: 1);
        Answer("opencode models", "deepseek/deepseek-chat\nopenai/gpt-5\n");
        _answers["agy --version"] = cmd => throw new RunTimeoutException(cmd, CliDetector.ProbeTimeout);
        Enable("codex", true);
        Enable("antigravity", true);

        var tools = new CliDetector(Seams).Tools();

        var claude = Row(tools, "claude");
        Assert.Equal(CliStates.Ok, (string)claude["state"]!);
        Assert.Equal("2.1.3", (string)claude["version"]!);
        Assert.Equal("выполнен", (string)claude["login"]!);
        Assert.Empty(claude["used_by"]!.AsArray()); // the panel fills it from the configs
        Assert.Equal(("", true), ((string)claude["why"]!, (bool)claude["session"]!));
        Assert.Equal("нужен вход", (string)Row(tools, "codex")["why"]!);
        Assert.Null(Row(tools, "qwen")["efforts"]);
        var opencode = Row(tools, "opencode");
        Assert.Equal(CliStates.Ok, (string)opencode["state"]!);
        Assert.Equal(["deepseek/deepseek-chat", "openai/gpt-5"], opencode["models"]!.AsArray().Select(m => (string)m!));
        Assert.Equal(CliStates.Login, (string)Row(tools, "codex")["state"]!);
        var antigravity = Row(tools, "antigravity");
        Assert.Equal(CliStates.Error, (string)antigravity["state"]!);
        Assert.Contains("agy --version не ответил за 10 с", (string)antigravity["error"]!);
        Assert.Equal((true, false), ((bool)antigravity["session"]!, (bool)antigravity["reviews"]!));
        Assert.True((bool)claude["reviews"]!);
        var qwen = Row(tools, "qwen");
        Assert.Equal(CliStates.Missing, (string)qwen["state"]!);
        Assert.Equal("npm install -g @qwen-code/qwen-code@latest", (string)qwen["install"]!);
        Assert.Equal(CliStates.Off, (string)Row(tools, "cursor")["state"]!);  // found, off by default
        Assert.False((bool)tools["setup_done"]!);
    }

    [Fact]
    public void Opencode_has_effort_levels_only_when_its_run_takes_variant()
    {
        Answer("opencode run --help", "Options:\n  --model     the model\n");
        Assert.Null(Row(new CliDetector(Seams).Tools(), "opencode")["efforts"]);

        Answer("opencode run --help", "Options:\n  --model     the model\n  --variant   the reasoning variant\n");
        var efforts = Row(new CliDetector(Seams).Tools(), "opencode")["efforts"]!.AsArray().Select(e => (string)e!);
        Assert.Equal(CliCatalog.Find("opencode")!.Efforts!, efforts);
    }

    [Fact]
    public void The_probes_of_all_clis_run_at_the_same_time()
    {
        Programs.UnionWith(["claude", "codex", "qwen"]);
        using var together = new Barrier(3);
        foreach (var line in new[] { "claude --version", "codex --version", "qwen --version" })
        {
            _answers[line] = cmd => together.SignalAndWait(TimeSpan.FromSeconds(5))
                ? new ProcessResult(cmd, 0, "1.0.0", string.Empty)
                : new ProcessResult(cmd, 1, string.Empty, "alone");
        }

        Enable("codex", true);
        Enable("qwen", true);

        var tools = new CliDetector(Seams).Tools();

        Assert.All(new[] { "claude", "codex", "qwen" }, id => Assert.Equal("1.0.0", (string)Row(tools, id)["version"]!));
    }

    [Fact]
    public void A_detection_stays_a_minute_and_one_cli_can_be_checked_again()
    {
        Programs.UnionWith(["claude", "codex"]);
        var detector = new CliDetector(Seams);

        detector.Tools();
        detector.Tools();
        Assert.Equal(1, Calls("claude --version"));

        detector.Tools(only: "codex");
        Assert.Equal(1, Calls("claude --version"));
        Assert.Equal(2, Calls("codex --version"));

        Clock.Now += CliDetector.CacheFor;
        detector.Tools();
        Assert.Equal(2, Calls("claude --version"));
    }

    [Fact]
    public void The_row_of_one_cli_probes_only_this_cli_and_only_when_it_is_old()
    {
        Programs.UnionWith(["claude", "codex"]);
        Answer("opencode models", "deepseek/deepseek-chat\n");
        Answer("opencode run --help", "  --variant   the reasoning variant\n");
        var opencode = CliCatalog.Find("opencode")!;
        var detector = new CliDetector(Seams);
        detector.Tools();
        _calls.Clear();

        var row = detector.Row(opencode, models: true);
        Assert.Equal(["deepseek/deepseek-chat"], row["models"]!.AsArray().Select(m => (string)m!));
        Assert.Empty(_calls); // the detection is fresh

        Clock.Now += CliDetector.CacheFor;
        Assert.NotNull(detector.Row(opencode, models: false)["efforts"]);
        Assert.NotEmpty(_calls);
        Assert.All(_calls, call => Assert.StartsWith("opencode ", call));
        Assert.Equal(0, Calls("opencode models")); // nobody asked for them
        detector.Row(opencode, models: true);
        Assert.Equal((1, 1), (Calls("opencode models"), Calls("opencode --version")));

        // the others are as old as before: the settings window does not take them, the next detection probes them
        Assert.Empty(detector.Cached());
        detector.Tools();
        Assert.Equal((1, 1), (Calls("claude --version"), Calls("opencode --version")));
        Assert.NotEmpty(detector.Cached());
    }

    [Fact]
    public void The_models_are_read_again_on_request_and_after_a_minute()
    {
        Answer("opencode models", "deepseek/deepseek-chat\n");
        var detector = new CliDetector(Seams);

        detector.Tools();
        detector.Tools();
        Assert.Equal(1, Calls("opencode models"));

        Answer("opencode models", "openai/gpt-5\n");
        Assert.Null(detector.RefreshModels("opencode"));
        Assert.Equal(2, Calls("opencode models"));
        Assert.Equal(["openai/gpt-5"], Row(detector.Tools(), "opencode")["models"]!.AsArray().Select(m => (string)m!));

        Clock.Now += CliDetector.CacheFor;
        detector.Tools();
        Assert.Equal(3, Calls("opencode models"));
    }

    [Fact]
    public void A_failing_models_command_is_refused_on_add_and_shown_in_the_row_later()
    {
        Programs.Add("aider");
        var actions = Actions(Seams);
        Answer("aider --list-models", exit: 1);

        var (status, body) = Run("add_tool", new JsonObject
        {
            ["name"] = "Aider",
            ["run"] = "aider --message-file {prompt}",
            ["models"] = "aider --list-models",
        }, actions: actions);
        Assert.Equal((400, "models"), (status, (string)body["field"]!));
        Assert.Contains("aider --list-models: exit 1", (string)body["error"]!);

        Answer("aider --list-models", "gpt-5\n");
        (status, body) = Run("add_tool", new JsonObject
        {
            ["name"] = "Aider",
            ["run"] = "aider --message-file {prompt}",
            ["models"] = "aider --list-models",
        }, actions: actions);
        Assert.Equal(200, status);
        Assert.Equal(["gpt-5"], Row(body, "custom-aider")["models"]!.AsArray().Select(m => (string)m!));

        Answer("aider --list-models", exit: 1);
        (status, body) = Run("refresh_tool_models", new JsonObject { ["id"] = "custom-aider" }, actions: actions);
        Assert.Equal(200, status);
        var row = Row(body, "custom-aider");
        Assert.Empty(row["models"]!.AsArray());
        Assert.Contains("aider --list-models: exit 1", (string)row["models_error"]!);
    }

    [Fact]
    public void The_claude_code_row_carries_the_installed_plugin_with_a_short_version()
    {
        Programs.Add("claude");
        Answer("claude plugin list --json", """[{"id":"other@market","version":"1.0"},{"id":"aiflow@aiflow-local","version":"3f9c2e1a7b8d9e0f1a2b"}]""");

        var plugin = Row(new CliDetector(Seams).Tools(), "claude")["plugin"]!;

        Assert.True((bool)plugin["installed"]!);
        Assert.Equal("3f9c2e1", (string)plugin["version"]!);
        Assert.Null(Row(new CliDetector(Seams).Tools(), "codex")["plugin"]);
    }

    [Fact]
    public void The_rows_of_the_other_clis_carry_their_plugin_and_the_version_of_this_app()
    {
        Programs.UnionWith(["codex", "qwen", "agy"]);
        Answer("codex plugin list --json", """{"installed":[{"name":"aiflow","marketplaceName":"aiflow-local","version":"1.2.0"}]}""");
        var copy = Path.Combine(Project.Tmp, "user", ".qwen", "extensions", "aiflow");
        Directory.CreateDirectory(copy);
        File.WriteAllText(Path.Combine(copy, "qwen-extension.json"), """{"name":"aiflow","version":"1.2.3"}""");

        var tools = new CliDetector(Seams).Tools();

        string Plugin(string id) => Row(tools, id)["plugin"] is JsonObject p
            ? $"{(bool)p["installed"]!}:{JsonRead.AsString(p["version"])}:{JsonRead.AsString(p["latest"])}" : "none";
        Assert.Equal("True:1.2.0:1.2.3", Plugin("codex"));
        Assert.Equal("True:1.2.3:1.2.3", Plugin("qwen"));
        Assert.Equal("False::1.2.3", Plugin("opencode"));
        Assert.Equal("none", Plugin("antigravity")); // no aiflow plugin for Antigravity CLI
    }

    [Theory]
    [InlineData("codex-cli 0.46.0", "0.46.0")]
    [InlineData("v1.2.3-beta.1 (build)", "1.2.3-beta.1")]
    [InlineData("nightly", "nightly")]
    [InlineData("", null)]
    public void The_version_is_the_first_dotted_number(string output, string? version) =>
        Assert.Equal(version, CliDetector.VersionOf(output));

    [Fact]
    public void An_added_cli_gets_two_letters_for_its_icon()
    {
        Assert.Equal("MT", CliDetector.Abbr("my tool"));
        Assert.Equal("AI", CliDetector.Abbr("aider"));
    }

    [Fact]
    public void Get_tools_lists_the_catalogue_in_the_order_of_the_panel()
    {
        var (status, body) = Run("get_tools", actions: Actions(Seams));

        Assert.Equal(200, status);
        Assert.Equal(["claude", "opencode", "codex", "qwen", "antigravity", "cursor"],
            body["tools"]!.AsArray().Select(t => (string)t!["id"]!));
    }

    [Fact]
    public void A_cli_that_roles_run_cannot_be_disabled_and_another_one_can()
    {
        Programs.UnionWith(["claude", "codex"]);
        var actions = Actions(Seams);

        var (status, body) = Run("set_tool", new JsonObject { ["id"] = "claude", ["enabled"] = false }, actions: actions);
        Assert.Equal(409, status);
        Assert.Contains("Claude Code нельзя отключить", (string)body["error"]!);
        Assert.Contains("планировщик", (string)body["error"]!);
        Assert.Null(CliToolConfig.Enabled(GlobalSettings.ReadTools(), "claude"));

        (status, body) = Run("set_tool", new JsonObject { ["id"] = "codex", ["enabled"] = true }, actions: actions);
        Assert.Equal(200, status);
        Assert.True(CliToolConfig.Enabled(GlobalSettings.ReadTools(), "codex"));
        Assert.Equal(CliStates.Ok, (string)Row(body, "codex")["state"]!);

        (status, _) = Run("set_tool", new JsonObject { ["id"] = "codex", ["enabled"] = "yes" }, actions: actions);
        Assert.Equal(400, status);
    }

    [Fact]
    public void Used_by_comes_from_the_configs_and_a_cli_nobody_chose_can_be_disabled()
    {
        var actions = Actions(Seams);
        var project = Path.GetFileName(Root);

        var (_, body) = Run("get_tools", actions: actions);
        var used = Row(body, "opencode")["used_by"]!.AsArray().OfType<JsonObject>()
            .Select(u => (JsonRead.AsString(u["project"]), (string)u["role"]!)).ToList();
        Assert.Equal([(project, "reviewer"), (null, "reviewer")], used);

        var (status, refused) = Run("set_tool", new JsonObject { ["id"] = "opencode", ["enabled"] = false }, actions: actions);
        Assert.Equal(409, status);
        Assert.Equal($"opencode нельзя отключить: его выбрали — {project}: ревьюер; умолчания: ревьюер", (string)refused["error"]!);

        // the project follows the defaults: nobody chooses OpenCode any more
        GlobalSettings.UpdateDefaults(new Dictionary<string, JsonNode?> { ["reviewer_tool"] = "claude" }, []);
        (status, body) = Run("set_tool", new JsonObject { ["id"] = "opencode", ["enabled"] = false }, actions: actions);
        Assert.Equal(200, status);
        Assert.False(CliToolConfig.Enabled(GlobalSettings.ReadTools(), "opencode"));
        Assert.Empty(Row(body, "opencode")["used_by"]!.AsArray());
        Assert.Contains(Row(body, "claude")["used_by"]!.AsArray(), u => (string)u!["role"]! == "reviewer");
    }

    [Fact]
    public void An_added_cli_is_checked_field_by_field_then_written_and_removed()
    {
        var actions = Actions(Seams);

        var (status, body) = Run("add_tool", new JsonObject { ["name"] = "Aider", ["run"] = "aider --yes" }, actions: actions);
        Assert.Equal((400, "run"), (status, (string)body["field"]!));

        (status, body) = Run("add_tool", new JsonObject { ["name"] = "Aider", ["run"] = "aider --message-file {prompt}" }, actions: actions);
        Assert.Equal((400, "run"), (status, (string)body["field"]!));
        Assert.Contains("aider", (string)body["error"]!);

        Programs.Add("aider");
        (status, body) = Run("add_tool", new JsonObject { ["name"] = "Aider", ["run"] = "aider --message-file {prompt}" }, actions: actions);
        Assert.Equal(200, status);
        Assert.Equal("custom-aider", (string)body["id"]!);
        var row = Row(body, "custom-aider");
        Assert.Equal(CliStates.Ok, (string)row["state"]!);
        Assert.True((bool)row["custom"]!);

        (status, body) = Run("add_tool", new JsonObject { ["name"] = "aider", ["run"] = "aider {prompt}" }, actions: actions);
        Assert.Equal((400, "name"), (status, (string)body["field"]!));
        Assert.False((bool)row["session"]!);

        (status, _) = Run("remove_tool", new JsonObject { ["id"] = "claude" }, actions: actions);
        Assert.Equal(400, status);

        (status, body) = Run("remove_tool", new JsonObject { ["id"] = "custom-aider" }, actions: actions);
        Assert.Equal(200, status);
        Assert.DoesNotContain(body["tools"]!.AsArray(), t => (string)t!["id"]! == "custom-aider");
        Assert.Empty(CliToolConfig.Customs(GlobalSettings.ReadTools()));
    }

    [Fact]
    public void An_added_cli_with_a_continuation_command_can_run_the_session_roles()
    {
        Programs.Add("mycli");
        var actions = Actions(Seams);
        JsonObject Add(string resume, string re) => new()
        {
            ["name"] = "MyCli",
            ["run"] = "mycli --file {prompt}",
            ["resume"] = resume,
            ["session_re"] = re,
        };

        var (status, body) = Run("add_tool", Add("mycli --resume {session} --file {prompt}", string.Empty), actions: actions);
        Assert.Equal((400, "session_re"), (status, (string)body["field"]!));

        (status, body) = Run("add_tool", Add("mycli --resume {session} --file {prompt}", "session: ([0-9a-f]+)"), actions: actions);
        Assert.Equal(200, status);
        var row = Row(body, "custom-mycli");
        Assert.True((bool)row["session"]!);
        Assert.Equal("mycli --resume {session} --file {prompt}", (string)row["resume"]!);
        Assert.Equal("session: ([0-9a-f]+)", Assert.Single(CliToolConfig.Customs(GlobalSettings.ReadTools())).SessionRe);
    }

    [Fact]
    public void The_wizard_enables_the_chosen_found_clis_and_keeps_the_used_ones()
    {
        Programs.UnionWith(["claude", "codex", "agy"]);
        var actions = Actions(Seams);

        var (status, body) = Run("finish_tools_setup", new JsonObject { ["enable"] = new JsonArray("codex") }, actions: actions);

        Assert.Equal(200, status);
        Assert.True((bool)body["setup_done"]!);
        var tools = GlobalSettings.ReadTools();
        Assert.True(CliToolConfig.Enabled(tools, "codex"));
        Assert.False(CliToolConfig.Enabled(tools, "antigravity"));
        Assert.True(CliToolConfig.Enabled(tools, "claude"));      // the roles run it
        Assert.Null(CliToolConfig.Enabled(tools, "qwen"));        // not found: nothing written
    }

    [Fact]
    public void Later_in_the_wizard_only_marks_the_setup_done()
    {
        var (status, _) = Run("finish_tools_setup", actions: Actions(Seams));

        Assert.Equal(200, status);
        Assert.True(GlobalSettings.ToolsSetupDone());
        Assert.Empty(GlobalSettings.ReadTools());
    }

    [Fact]
    public void The_remote_panel_is_refused_the_tool_actions()
    {
        foreach (var action in new[] { "get_tools", "set_tool", "add_tool", "tool_login", "finish_tools_setup" })
        {
            var (status, _) = Run(action, origin: "remote:bob", actions: Actions(Seams));
            Assert.Equal(403, status);
        }
    }

    [Fact]
    public void The_login_opens_the_sign_in_command_in_a_terminal()
    {
        Programs.Add("codex");

        var (status, body) = Run("tool_login", new JsonObject { ["id"] = "codex" }, actions: Actions(Seams));

        Assert.Equal(200, status);
        Assert.Equal("codex login", (string)body["command"]!);
        var launch = Assert.Single(Launched);
        Assert.Contains("login", string.Join(' ', launch.Args));
        Assert.Contains("codex", string.Join(' ', launch.Args));
    }
}
