using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Service.Tests;

/// <summary><c>get_project_config</c> and <c>set_project_config</c>: the project settings window.</summary>
public sealed class ProjectConfigActionsTests : PanelCase
{
    private JsonObject File() => (JsonObject)AiflowJson.Read(Path.Combine(Root, ".aiflow", "config.json"))!;

    private static Dictionary<string, JsonNode?> Options(JsonObject body) =>
        body["options"]!.AsArray().ToDictionary(o => (string)o!["key"]!, o => o);

    private (int Status, JsonObject Body) Set(JsonObject set, JsonArray? reset = null, string origin = "panel") =>
        Run("set_project_config", new JsonObject { ["set"] = set, ["reset"] = reset ?? [] }, origin);

    [Fact]
    public void Get_gives_every_option_with_value_default_and_the_opencode_models()
    {
        var (status, body) = Run("get_project_config");

        Assert.Equal(200, status);
        Assert.Equal(".aiflow/config.json", JsonRead.AsString(body["file"]));
        var options = Options(body);
        Assert.Equal(ProjectOptions.All.Count, options.Count);
        Assert.Equal("ask", JsonRead.AsString(options["base_fix"]!["default"]));
        Assert.Contains("deepseek/deepseek-chat", body["models"]!["opencode"]!.AsArray().Select(x => (string)x!));
        Assert.True(options.ContainsKey("test_command"));
    }

    [Fact]
    public void A_cached_get_never_runs_a_program_and_tells_that_the_list_is_old()
    {
        static (bool Loading, int Models) Lists(JsonObject body) =>
            ((bool)body["models"]!["loading"]!, body["models"]!["opencode"]!.AsArray().Count);
        var actions = Actions();
        JsonObject Cached() => Run("get_project_config", new JsonObject { ["value"] = new JsonObject { ["cached"] = true } }, actions: actions).Body;

        var first = Cached();
        Assert.Equal((true, 0), Lists(first));
        Assert.Equal(ProjectOptions.All.Count, Options(first).Count);
        Assert.Equal(0, ModelRuns);

        Assert.Equal((false, 2), Lists(Run("get_project_config", actions: actions).Body));
        Assert.Equal((false, 2), Lists(Cached()));
        Assert.Equal(1, ModelRuns);

        Clock.Now += TimeSpan.FromSeconds(Desktop.OpencodeModels.Ttl + 1);
        Assert.Equal((true, 2), Lists(Cached())); // the old list until the new one comes
        Assert.Equal(1, ModelRuns);
    }

    [Fact]
    public async Task A_cached_get_does_not_wait_for_a_running_detection()
    {
        using var probing = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        var actions = Actions(Seams with
        {
            Run = (cmd, cwd, timeout, env) =>
            {
                probing.Set();
                go.Wait(TimeSpan.FromSeconds(30));
                return new ProcessResult(cmd, 0, ModelsOutput, string.Empty);
            },
        });
        var detection = Task.Run(() => Run("get_tools", actions: actions));
        Assert.True(probing.Wait(TimeSpan.FromSeconds(30)));

        var body = Run("get_project_config", new JsonObject { ["cached"] = true }, actions: actions).Body;

        Assert.False(detection.IsCompleted);
        Assert.Empty(body["models"]!["tools"]!.AsArray());
        go.Set();
        await detection.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void Set_writes_only_the_given_keys_and_reset_removes_a_key()
    {
        Store.SetConfig("custom_key", "keep");
        var before = File();

        var (status, body) = Set(new JsonObject { ["max_rounds"] = 6, ["worker_model.simple"] = "opus" }, ["base_fix"]);

        Assert.Equal(200, status);
        var file = File();
        Assert.Equal(6, (int)file["max_rounds"]!);
        Assert.Equal("opus", (string)file["worker_model"]!["simple"]!);
        Assert.Equal("keep", (string)file["custom_key"]!);
        Assert.False(file.ContainsKey("base_fix"));
        Assert.Equal(JsonRead.Str(before["concurrency"]), JsonRead.Str(file["concurrency"]));
        Assert.True((bool)Options(body)["max_rounds"]!["is_set"]!);
        Assert.False((bool)Options(body)["base_fix"]!["is_set"]!);
        Assert.Equal(1, Wakes);
    }

    [Fact]
    public void Reset_of_a_sub_key_works_on_the_old_string_form_of_the_dictionary()
    {
        Store.SetConfig("worker_effort", "high");

        var (status, body) = Set([], ["worker_effort.simple"]);

        Assert.Equal(200, status);
        var effort = File()["worker_effort"]!.AsObject();
        Assert.False(effort.ContainsKey("simple"));
        Assert.Equal("high", (string)effort["complex"]!);
        Assert.False((bool)Options(body)["worker_effort.simple"]!["is_set"]!);

        var sub = effort.Select(x => x.Key).ToArray();
        Set([], [.. sub.Select(k => (JsonNode?)("worker_effort." + k))]);
        Assert.False(File().ContainsKey("worker_effort"));
    }

    [Fact]
    public void A_value_given_as_the_value_field_is_saved_as_well()
    {
        var (status, _) = Run("set_project_config",
            new JsonObject { ["value"] = new JsonObject { ["set"] = new JsonObject { ["max_rounds"] = 7 }, ["reset"] = new JsonArray() } });

        Assert.Equal(200, status);
        Assert.Equal(7, (int)File()["max_rounds"]!);
    }

    [Fact]
    public void A_bad_value_refuses_the_whole_call_and_writes_nothing()
    {
        var before = File().ToJsonString();

        var (status, body) = Set(new JsonObject
        {
            ["max_rounds"] = 3,
            ["concurrency"] = 0,
            ["no_such_option"] = 1,
            ["reviewer_model"] = "deepseek/deepseek-chta",
        });

        Assert.Equal(400, status);
        var fields = body["fields"]!.AsObject();
        Assert.Equal(["concurrency", "no_such_option", "reviewer_model"], fields.Select(f => f.Key).Order());
        Assert.Equal(before, File().ToJsonString());
        Assert.Equal(0, Wakes);
    }

    [Fact]
    public void The_aiflow_server_neither_sees_nor_changes_the_commands_of_this_machine()
    {
        var (_, body) = Run("get_project_config", origin: "remote:bob");
        var options = Options(body);
        foreach (var key in (string[])["test_command", "dev_server", "after_merge", "worktree_setup"])
        {
            Assert.False(options.ContainsKey(key), key);
        }

        Assert.Equal(400, Set(new JsonObject { ["test_command"] = "rm -rf /" }, origin: "remote:bob").Status);
        Assert.Equal(400, Set([], ["after_merge"], "remote:bob").Status);
        Assert.Equal(200, Set(new JsonObject { ["max_rounds"] = 4 }, origin: "remote:bob").Status);
        Assert.Equal(200, Set(new JsonObject { ["test_command"] = "make test {args}" }).Status);
        Assert.Equal("make test {args}", JsonRead.AsString(Store.Config()["test_command"]));
    }

    /// <summary>The rules of approval and merge, each with a value that the local panel may save.</summary>
    private static JsonObject MergeRules() => Json("""
        {
          "protected_paths": ["src/Server/**"], "plan_check": "off", "goal_auto_approve": true, "review_identity": "bot",
          "nit_rounds": 3, "max_diff_chars": 1234, "review_shared_files": "in_turn", "require_ci": false,
          "ci_appear_minutes": 7, "watch_integration": false, "wait_workflows": false, "labels.approved": "ok-to-merge",
          "labels.needs_human": "ask-a-human", "labels.retry": "again", "base_branch": "develop", "gh_account": "acme-bot",
          "permission_mode": "acceptEdits"
        }
        """);

    [Fact]
    public void The_aiflow_server_neither_sees_nor_changes_the_rules_of_approval_and_merge()
    {
        var before = File().ToJsonString();
        var (_, seen) = Run("get_project_config", origin: "remote:bob");
        var options = Options(seen);
        foreach (var (key, value) in MergeRules())
        {
            Assert.False(options.ContainsKey(key), key);
            Assert.DoesNotContain($"\"{key}\"", seen["sections"]!.ToJsonString(), StringComparison.Ordinal);

            // an allowed option in the same call is not written either
            var (status, body) = Set(new JsonObject { [key] = value?.DeepClone(), ["max_rounds"] = 9 }, origin: "remote:bob");
            Assert.Equal((400, key), (status, Assert.Single(body["fields"]!.AsObject()).Key));
            (status, body) = Set(new JsonObject { ["max_rounds"] = 9 }, [key], "remote:bob");
            Assert.Equal((400, key), (status, Assert.Single(body["fields"]!.AsObject()).Key));
        }

        Assert.Equal(before, File().ToJsonString());
        Assert.Equal(0, Wakes);
        // a section with only such options is not in the window of the server
        Assert.DoesNotContain(seen["sections"]!.AsArray(), s => (string)s!["id"]! == "paths");
    }

    [Fact]
    public void The_local_panel_changes_the_rules_of_approval_and_merge()
    {
        var (status, body) = Set(MergeRules());

        Assert.True(status == 200, body.ToJsonString());
        var options = Options(body);
        foreach (var (key, value) in MergeRules())
        {
            Assert.True(JsonNode.DeepEquals(value, options[key]!["value"]), key);
        }

        Assert.Equal(200, Set([], ["protected_paths", "labels.retry"]).Status);
        Assert.Equal("retry", JsonRead.AsString(Store.Config()["labels"]!["retry"]));
    }

    [Theory]
    [InlineData("a..b")]
    [InlineData("-x")]
    [InlineData("feature//x")]
    [InlineData("main.lock")]
    [InlineData("a b")]
    public void A_base_branch_that_git_does_not_accept_is_refused(string branch)
    {
        var before = File().ToJsonString();

        var (status, body) = Set(new JsonObject { ["base_branch"] = branch });

        Assert.Equal((400, "base_branch"), (status, Assert.Single(body["fields"]!.AsObject()).Key));
        Assert.Equal(before, File().ToJsonString());
        Assert.Equal(200, Set(new JsonObject { ["base_branch"] = "release/1.x" }).Status);
    }

    [Fact]
    public void Reviewer_model_outside_the_opencode_list_is_kept_when_opencode_has_no_list()
    {
        Assert.Equal(400, Set(new JsonObject { ["reviewer_model"] = "deepseek" }).Status);
        Assert.Equal(200, Set(new JsonObject { ["reviewer_model"] = "deepseek/deepseek-chat" }).Status);

        OpencodeFound = false;
        Assert.Equal(200, Set(new JsonObject { ["reviewer_model"] = "acme/any-model" }).Status);
        Assert.Equal("acme/any-model", JsonRead.AsString(Store.Config()["reviewer_model"]));
    }

    private static void Enable(string id) =>
        GlobalSettings.EditTools(tools =>
        {
            tools[id] = new JsonObject { ["enabled"] = true };
            return null;
        });

    private static string? Field(JsonObject body, string key) => JsonRead.AsString(body["fields"]?[key]);

    [Fact]
    public void A_new_tool_of_a_row_must_be_known_connected_and_able_to_run_the_role()
    {
        var (status, body) = Set(new JsonObject { ["reviewer_tool"] = "nope" });
        Assert.Equal(400, status);
        Assert.Contains("нет такого CLI", Field(body, "reviewer_tool"));

        (status, body) = Set(new JsonObject { ["reviewer_tool"] = "codex", ["reviewer_model"] = "gpt-5" });
        Assert.Equal(400, status);
        Assert.Contains("Codex не подключён (не установлен)", Field(body, "reviewer_tool"));

        Programs.UnionWith(["codex", "cursor-agent", "qwen", "agy", "aider"]);
        Enable("codex");
        Enable("cursor");
        Enable("qwen");
        Enable("antigravity");
        GlobalSettings.EditTools(tools =>
        {
            tools["custom-aider"] = Aiflow.Core.CliTools.CliToolConfig.Entry(
                new Aiflow.Core.CliTools.CustomCli("custom-aider", "Aider", "aider --message-file {prompt}", null, true));
            tools["custom-chat"] = Aiflow.Core.CliTools.CliToolConfig.Entry(new Aiflow.Core.CliTools.CustomCli("custom-chat", "Chat",
                "aider --message-file {prompt}", null, true, "aider --resume {session} --message-file {prompt}", "session: (\\S+)"));
            return null;
        });
        // every known CLI runs sessions; a CLI the user added needs its continuation command
        (status, body) = Set(new JsonObject { ["planner_tool.complex"] = "custom-aider" });
        Assert.Equal(400, status);
        Assert.Contains("нет команды продолжения", Field(body, "planner_tool.complex"));
        (status, body) = Set(new JsonObject { ["planner_tool.complex"] = "custom-chat", ["planner_effort.complex"] = "" });
        Assert.True(status == 200, body.ToJsonString());
        (status, body) = Set(new JsonObject { ["planner_tool.complex"] = "cursor", ["planner_effort.complex"] = "" });
        Assert.True(status == 200, body.ToJsonString());
        // Qwen Code has no effort: the effort of the row goes empty with it
        (status, body) = Set(new JsonObject { ["planner_tool.complex"] = "qwen", ["planner_effort.complex"] = "" });
        Assert.True(status == 200, body.ToJsonString());
        (status, body) = Set(new JsonObject { ["worker_tool.complex"] = "antigravity" });
        Assert.True(status == 200, body.ToJsonString());
        (status, _) = Set(new JsonObject { ["planner_tool.complex"] = "codex" });
        Assert.Equal(200, status);
        Assert.Equal("codex", JsonRead.AsString(File()["planner_tool"]?["complex"]) ?? JsonRead.AsString(File()["planner_tool.complex"]));

        // connected, and they run the session roles above, but they cannot review
        foreach (var (id, name) in new[] { ("antigravity", "Antigravity CLI"), ("cursor", "Cursor CLI") })
        {
            (status, body) = Set(new JsonObject { ["reviewer_tool"] = id });
            Assert.Equal(400, status);
            Assert.Contains($"{name} не может быть ревьюером", Field(body, "reviewer_tool"));
        }

        // Gemini CLI left the catalogue: a saved value is an unknown CLI
        (status, body) = Set(new JsonObject { ["worker_tool.complex"] = "gemini" });
        Assert.Equal(400, status);
        Assert.Contains("нет такого CLI", Field(body, "worker_tool.complex"));

        (status, _) = Set(new JsonObject { ["reviewer_tool"] = "codex", ["reviewer_model"] = "gpt-5", ["reviewer_effort"] = "xhigh" });
        Assert.Equal(200, status);
        Assert.Equal(("codex", "gpt-5", "xhigh"),
            (JsonRead.AsString(File()["reviewer_tool"]), JsonRead.AsString(File()["reviewer_model"]), JsonRead.AsString(File()["reviewer_effort"])));

        // «Reset» of the row: the tool it falls back to (OpenCode) must be connected too
        OpencodeFound = false;
        (status, body) = Set([], ["reviewer_tool", "reviewer_model", "reviewer_effort"]);
        Assert.Equal(400, status);
        Assert.Contains("opencode не подключён", Field(body, "reviewer_tool"));
        Assert.Equal("codex", JsonRead.AsString(File()["reviewer_tool"]));
    }

    [Fact]
    public void The_model_and_effort_are_checked_against_the_tool_the_row_will_have()
    {
        Programs.UnionWith(["codex", "qwen"]);
        Enable("codex");
        Enable("qwen");

        // a level of Claude Code that Codex does not take
        var (status, body) = Set(new JsonObject { ["reviewer_tool"] = "codex", ["reviewer_effort"] = "max" });
        Assert.Equal(400, status);
        Assert.Contains("effort", Field(body, "reviewer_effort"));

        // Qwen Code has no effort setting: the effort that stays in the file is refused with the new tool
        Assert.Equal(200, Set(new JsonObject { ["reviewer_tool"] = "codex", ["reviewer_effort"] = "high" }).Status);
        (status, body) = Set(new JsonObject { ["reviewer_tool"] = "qwen" });
        Assert.Equal(400, status);
        Assert.Equal("effort у Qwen Code не настраивается", Field(body, "reviewer_effort"));
        Assert.Equal(200, Set(new JsonObject { ["reviewer_tool"] = "qwen", ["reviewer_effort"] = "", ["reviewer_model"] = "qwen3-coder-plus" }).Status);

        // back to OpenCode: its model must be in its list again
        (status, body) = Set(new JsonObject { ["reviewer_tool"] = "opencode" });
        Assert.Equal(400, status);
        Assert.NotNull(Field(body, "reviewer_model"));
        Assert.Equal(200, Set(new JsonObject { ["reviewer_model"] = "deepseek/deepseek-chat" }, ["reviewer_tool"]).Status);
    }

    [Fact]
    public void An_opencode_effort_is_refused_when_the_installed_opencode_has_no_variant()
    {
        // the fake answers `opencode run --help` with the model list: no --variant there
        var (status, body) = Set(new JsonObject { ["reviewer_effort"] = "high" });
        Assert.Equal(400, status);
        Assert.Equal("effort у opencode не настраивается: установленная версия его не принимает", Field(body, "reviewer_effort"));
        Assert.Equal(200, Set(new JsonObject { ["reviewer_effort"] = "" }).Status);

        // a newer opencode: each call here has its own detector, which probes it again
        ModelsOutput = "deepseek/deepseek-chat\nopenai/gpt-5\n  --variant   the reasoning variant\n";
        Assert.Equal(200, Set(new JsonObject { ["reviewer_effort"] = "high" }).Status);
        Assert.Equal("high", JsonRead.AsString(File()["reviewer_effort"]));
    }

    [Fact]
    public void The_window_gets_the_tools_from_the_last_detection_only()
    {
        var actions = Actions();
        var (_, body) = Run("get_project_config", actions: actions);
        Assert.Empty(body["models"]!["tools"]!.AsArray());

        Programs.Add("claude");
        Run("get_tools", actions: actions);
        (_, body) = Run("get_project_config", actions: actions);
        var claude = body["models"]!["tools"]!.AsArray().OfType<JsonObject>().Single(t => JsonRead.AsString(t["id"]) == "claude");
        Assert.Equal(("ok", true), (JsonRead.AsString(claude["state"]), (bool)claude["session"]!));
        Assert.Contains("max", claude["efforts"]!.AsArray().Select(x => (string)x!));
        var qwen = body["models"]!["tools"]!.AsArray().OfType<JsonObject>().Single(t => JsonRead.AsString(t["id"]) == "qwen");
        Assert.Equal(("missing", "не установлен"), (JsonRead.AsString(qwen["state"]), JsonRead.AsString(qwen["why"])));
        Assert.Null(qwen["efforts"]);
        var antigravity = body["models"]!["tools"]!.AsArray().OfType<JsonObject>().Single(t => JsonRead.AsString(t["id"]) == "antigravity");
        Assert.Equal((true, false), ((bool)antigravity["session"]!, (bool)antigravity["reviews"]!));
        Assert.DoesNotContain(body["models"]!["tools"]!.AsArray(), t => JsonRead.AsString(t!["id"]) == "gemini");
        Assert.False((bool)body["models"]!["tools_old"]!);

        // an old detection: the panel shows it and looks again; the server cannot look, an older page looks only without rows
        Clock.Now += CliTools.CliDetector.CacheFor;
        (_, body) = Run("get_project_config", new JsonObject { ["cached"] = true }, actions: actions);
        Assert.True((bool)body["models"]!["tools_old"]!);
        Assert.NotEmpty(body["models"]!["tools"]!.AsArray());
        (_, body) = Run("get_project_config", actions: actions);
        Assert.Empty(body["models"]!["tools"]!.AsArray());
        (_, body) = Run("get_project_config", new JsonObject { ["cached"] = true }, "remote:bob", actions);
        Assert.Empty(body["models"]!["tools"]!.AsArray());
    }
}
