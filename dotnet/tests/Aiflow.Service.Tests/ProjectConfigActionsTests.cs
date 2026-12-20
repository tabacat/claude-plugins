using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Service.Tests;

/// <summary><c>get_project_config</c> and <c>set_project_config</c>: the project settings window.</summary>
public sealed class ProjectConfigActionsTests : PanelCase
{
    private JsonObject File() => (JsonObject)PyJson.Read(Path.Combine(Root, ".aiflow", "config.json"))!;

    private static Dictionary<string, JsonNode?> Options(JsonObject body) =>
        body["options"]!.AsArray().ToDictionary(o => (string)o!["key"]!, o => o);

    private (int Status, JsonObject Body) Set(JsonObject set, JsonArray? reset = null, string origin = "panel") =>
        Run("set_project_config", new JsonObject { ["set"] = set, ["reset"] = reset ?? [] }, origin);

    [Fact]
    public void Get_gives_every_option_with_value_default_and_the_opencode_models()
    {
        var (status, body) = Run("get_project_config");

        Assert.Equal(200, status);
        Assert.Equal(".aiflow/config.json", Py.AsString(body["file"]));
        var options = Options(body);
        Assert.Equal(ProjectOptions.All.Count, options.Count);
        Assert.Equal("ask", Py.AsString(options["base_fix"]!["default"]));
        Assert.Contains("deepseek/deepseek-chat", body["models"]!["opencode"]!.AsArray().Select(x => (string)x!));
        Assert.True(options.ContainsKey("test_command"));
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
        Assert.Equal(Py.Str(before["concurrency"]), Py.Str(file["concurrency"]));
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
        Assert.Equal("make test {args}", Py.AsString(Store.Config()["test_command"]));
    }

    [Fact]
    public void Reviewer_model_outside_the_opencode_list_is_kept_when_opencode_has_no_list()
    {
        Assert.Equal(400, Set(new JsonObject { ["reviewer_model"] = "deepseek" }).Status);
        Assert.Equal(200, Set(new JsonObject { ["reviewer_model"] = "deepseek/deepseek-chat" }).Status);

        OpencodeFound = false;
        Assert.Equal(200, Set(new JsonObject { ["reviewer_model"] = "acme/any-model" }).Status);
        Assert.Equal("acme/any-model", Py.AsString(Store.Config()["reviewer_model"]));
    }
}
