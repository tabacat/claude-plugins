using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;

namespace Aiflow.Service.Tests;

/// <summary><c>get_default_config</c> and <c>set_default_config</c>: the defaults for all projects in the service file.</summary>
public sealed class DefaultConfigActionsTests : PanelCase
{
    private static JsonObject ServiceFile() => (JsonObject)AiflowJson.Read(GlobalSettings.ConfigPath())!;

    private static Dictionary<string, JsonNode?> Options(JsonObject body) =>
        body["options"]!.AsArray().ToDictionary(o => (string)o!["key"]!, o => o);

    private (int Status, JsonObject Body) Set(JsonObject set, JsonArray? reset = null, string origin = "panel") =>
        Run("set_default_config", new JsonObject { ["value"] = new JsonObject { ["set"] = set, ["reset"] = reset ?? [] } }, origin);

    [Fact]
    public void Get_gives_the_options_without_those_only_a_project_has()
    {
        File.WriteAllText(GlobalSettings.ConfigPath(), """{"max_rounds": 9, "lang": "en"}""");

        var (status, body) = Run("get_default_config");

        Assert.Equal(200, status);
        Assert.Equal(("~/.aiflow/config.json", "defaults"), (JsonRead.AsString(body["file"]), JsonRead.AsString(body["mode"])));
        var options = Options(body);
        Assert.DoesNotContain(options.Keys, ProjectOptions.IsProjectOnly);
        Assert.Equal((9, 5, true), ((int)options["max_rounds"]!["value"]!, (int)options["max_rounds"]!["default"]!,
            (bool)options["max_rounds"]!["is_set"]!));
        Assert.False((bool)options["concurrency"]!["is_set"]!);
        Assert.NotNull(body["models"]!["opencode"]);
    }

    [Fact]
    public void Set_writes_only_the_given_keys_keeps_the_rest_of_the_file_and_hurries_the_projects()
    {
        File.WriteAllText(GlobalSettings.ConfigPath(), """{"lang": "en", "session_open": "terminal", "base_fix": "off"}""");
        var project = File.ReadAllText(Path.Combine(Root, ".aiflow", "config.json"));

        var (status, body) = Set(new JsonObject { ["max_rounds"] = 7, ["worker_model.trivial"] = "sonnet" }, ["base_fix"]);

        Assert.Equal(200, status);
        var file = ServiceFile();
        Assert.Equal(("en", "terminal", 7, "sonnet"), (JsonRead.AsString(file["lang"]), JsonRead.AsString(file["session_open"]),
            (int)file["max_rounds"]!, JsonRead.AsString(file["worker_model"]!["trivial"])));
        Assert.False(file.ContainsKey("base_fix"));
        Assert.True((bool)Options(body)["max_rounds"]!["is_set"]!);
        Assert.Equal(project, File.ReadAllText(Path.Combine(Root, ".aiflow", "config.json"))); // project files never change
        Assert.Equal(1, Wakes);
    }

    [Fact]
    public void Options_only_a_project_has_and_bad_values_are_refused_and_nothing_is_written()
    {
        var (status, body) = Set(new JsonObject { ["base_branch"] = "develop", ["concurrency"] = 0, ["max_rounds"] = 3 }, ["test_command"]);

        Assert.Equal(400, status);
        Assert.Equal(["base_branch", "concurrency", "test_command"], body["fields"]!.AsObject().Select(f => f.Key).Order());
        Assert.False(File.Exists(GlobalSettings.ConfigPath()));
        Assert.Equal(0, Wakes);
    }

    [Fact]
    public void The_role_rows_of_the_defaults_are_checked_against_the_tool_they_will_have()
    {
        static string? Field(JsonObject body, string key) => JsonRead.AsString(body["fields"]?[key]);

        var (status, body) = Set(new JsonObject { ["reviewer_tool"] = "nope" });
        Assert.Equal(400, status);
        Assert.Contains("нет такого CLI", Field(body, "reviewer_tool"));

        (status, body) = Set(new JsonObject { ["reviewer_tool"] = "codex" });
        Assert.Equal(400, status);
        Assert.Contains("Codex не подключён (не установлен)", Field(body, "reviewer_tool"));
        Assert.False(File.Exists(GlobalSettings.ConfigPath()));

        Programs.Add("codex");
        Programs.Add("cursor-agent");
        Programs.Add("aider");
        GlobalSettings.EditTools(tools =>
        {
            tools["codex"] = new JsonObject { ["enabled"] = true };
            tools["cursor"] = new JsonObject { ["enabled"] = true };
            tools["custom-aider"] = Aiflow.Core.CliTools.CliToolConfig.Entry(
                new Aiflow.Core.CliTools.CustomCli("custom-aider", "Aider", "aider --message-file {prompt}", null, true));
            tools["custom-chat"] = Aiflow.Core.CliTools.CliToolConfig.Entry(new Aiflow.Core.CliTools.CustomCli("custom-chat", "Chat",
                "aider --message-file {prompt}", null, true, "aider --resume {session} --message-file {prompt}", "session: (\\S+)"));
            return null;
        });

        // a session role runs on every known CLI; a CLI the user added needs its continuation command
        (status, body) = Set(new JsonObject { ["planner_tool.complex"] = "custom-aider" });
        Assert.Equal(400, status);
        Assert.Contains("нет команды продолжения", Field(body, "planner_tool.complex"));
        (status, body) = Set(new JsonObject { ["planner_tool.complex"] = "custom-chat", ["planner_effort.complex"] = "" });
        Assert.True(status == 200, body.ToJsonString());
        Assert.Equal(200, Set(new JsonObject { ["planner_tool.complex"] = "cursor", ["planner_effort.complex"] = "" }).Status);
        Assert.Equal(200, Set(new JsonObject { ["planner_tool.complex"] = "codex" }).Status);

        // max is a level of Claude Code, not of Codex
        (status, body) = Set(new JsonObject { ["reviewer_tool"] = "codex", ["reviewer_model"] = "gpt-5", ["reviewer_effort"] = "max" });
        Assert.Equal(400, status);
        Assert.Contains("effort", Field(body, "reviewer_effort"));

        Assert.Equal(200, Set(new JsonObject { ["reviewer_tool"] = "codex", ["reviewer_model"] = "gpt-5", ["reviewer_effort"] = "xhigh" }).Status);
        Assert.Equal(("codex", "xhigh"), (JsonRead.AsString(ServiceFile()["reviewer_tool"]), JsonRead.AsString(ServiceFile()["reviewer_effort"])));

        // the reset of the tool brings back OpenCode: the effort that stays is checked against it
        (status, body) = Set([], ["reviewer_tool"]);
        Assert.Equal(400, status);
        Assert.NotNull(Field(body, "reviewer_effort"));

        // the tool a reset falls back to must be connected as well
        OpencodeFound = false;
        (status, body) = Set([], ["reviewer_tool", "reviewer_model", "reviewer_effort"]);
        Assert.Equal(400, status);
        Assert.Contains("opencode не подключён", Field(body, "reviewer_tool"));
        Assert.Equal("codex", JsonRead.AsString(ServiceFile()["reviewer_tool"]));

        OpencodeFound = true;
        Assert.Equal(200, Set([], ["reviewer_tool", "reviewer_model", "reviewer_effort"]).Status);
        Assert.False(ServiceFile().ContainsKey("reviewer_tool"));
    }

    [Fact]
    public void A_damaged_service_file_is_refused()
    {
        File.WriteAllText(GlobalSettings.ConfigPath(), "{ not json");

        Assert.Equal(400, Run("get_default_config").Status);
        Assert.Equal(400, Set(new JsonObject { ["max_rounds"] = 7 }).Status);
        Assert.Equal("{ not json", File.ReadAllText(GlobalSettings.ConfigPath()));
    }

    [Fact]
    public void The_default_of_the_project_window_is_the_value_of_the_service_file()
    {
        Assert.Equal(200, Set(new JsonObject { ["max_rounds"] = 8 }).Status);

        var options = Options(Run("get_project_config").Body);

        Assert.Equal(8, (int)options["max_rounds"]!["default"]!);
    }

    [Fact]
    public void The_aiflow_server_reaches_none_of_the_service_settings()
    {
        foreach (var name in (string[])["get_default_config", "set_default_config", "set_ui_port", "set_tick_seconds"])
        {
            Assert.True(ActionRegistry.TryGet(name, out _), name);
            Assert.False(ActionRegistry.IsRemote(name), name);
        }
    }
}
