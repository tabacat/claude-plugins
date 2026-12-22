using System.Text.Json.Nodes;

namespace Aiflow.Core.Tests;

/// <summary>
/// The defaults for all projects: built-in ← the service file (<c>~/.aiflow/config.json</c>) ← the project file, and
/// the values new projects and new options take from them.
/// </summary>
public sealed class DefaultsLayerTests : IDisposable
{
    private readonly TempProject _p = new();

    public DefaultsLayerTests() => Directory.CreateDirectory(_p.Home);

    public void Dispose() => _p.Dispose();

    private string ServicePath => Path.Combine(_p.Home, "config.json");

    private string ProjectPath => Path.Combine(_p.Root, ".aiflow", "config.json");

    private void Service(JsonObject values) => AiflowJson.Write(ServicePath, values);

    [Fact]
    public void The_service_file_is_between_the_built_in_values_and_the_project()
    {
        Service(new JsonObject { ["max_rounds"] = 9, ["concurrency"] = 3 });
        AiflowJson.Write(ProjectPath, new JsonObject { ["concurrency"] = 1 });

        var cfg = _p.Store.Config();

        Assert.Equal(9, (int)cfg["max_rounds"]!);   // the service file over the built-in value
        Assert.Equal(1, (int)cfg["concurrency"]!);  // the project over the service file
        Assert.Equal(Settings.DefaultConfig()["notify"]!.ToJsonString(), cfg["notify"]!.ToJsonString());
    }

    [Fact]
    public void A_dictionary_is_merged_one_level_on_both_steps()
    {
        Service(new JsonObject { ["worker_model"] = new JsonObject { ["trivial"] = "sonnet" } });
        AiflowJson.Write(ProjectPath, new JsonObject { ["worker_model"] = new JsonObject { ["complex"] = "sonnet" } });

        var model = _p.Store.Config()["worker_model"]!.AsObject();

        Assert.Equal("sonnet", (string)model["trivial"]!);
        Assert.Equal("sonnet", (string)model["complex"]!);
        Assert.Equal((string)Settings.DefaultConfig()["worker_model"]!["simple"]!, (string)model["simple"]!);
    }

    [Fact]
    public void A_sub_key_of_the_project_over_the_string_form_of_the_service_file_keeps_the_string_for_the_rest()
    {
        Service(new JsonObject { ["worker_effort"] = "low" });
        AiflowJson.Write(ProjectPath, new JsonObject { ["worker_effort"] = new JsonObject { ["complex"] = "high" } });

        var effort = _p.Store.Config()["worker_effort"]!.AsObject();

        Assert.Equal("high", (string)effort["complex"]!);
        Assert.Equal("low", (string)effort["trivial"]!);
        Assert.Equal("low", (string)effort["simple"]!);
    }

    [Fact]
    public void Settings_of_the_machine_and_options_only_a_project_has_never_enter_a_project()
    {
        Service(new JsonObject
        {
            ["lang"] = "en",
            ["session_open"] = "terminal",
            ["project_groups"] = new JsonArray(),
            ["ui_port"] = 9000,
            ["tick_seconds"] = 20,
            ["base_branch"] = "develop",
            ["test_command"] = "make test",
            ["description"] = "every project",
            ["max_rounds"] = 8,
            ["tools"] = new JsonObject { ["codex"] = new JsonObject { ["enabled"] = true } },
            ["tools_setup"] = true,
        });

        var defaults = Store.ServiceDefaults(_p.Home);
        var cfg = _p.Store.Config();

        Assert.Equal(["max_rounds"], defaults.Select(kv => kv.Key));
        Assert.False(cfg.ContainsKey("lang"));
        Assert.False(cfg.ContainsKey("ui_port"));
        Assert.False(cfg.ContainsKey("tools"));
        Assert.False(cfg.ContainsKey("tools_setup"));
        Assert.Equal("master", (string)cfg["base_branch"]!);
        Assert.Equal(string.Empty, (string)cfg["test_command"]!);
        Assert.Equal(8, (int)cfg["max_rounds"]!);
    }

    [Fact]
    public void A_missing_or_damaged_service_file_gives_the_built_in_values()
    {
        var builtIn = Settings.DefaultConfig().ToJsonString();
        Assert.Equal(builtIn, Store.Defaults(_p.Home).ToJsonString());

        File.WriteAllText(ServicePath, "{ not json");
        Assert.Equal(builtIn, Store.Defaults(_p.Home).ToJsonString());

        File.WriteAllText(ServicePath, "[1, 2]");
        Assert.Equal(builtIn, Store.Defaults(_p.Home).ToJsonString());
    }

    [Fact]
    public void Migration_adds_a_missing_key_with_the_value_of_the_service_file()
    {
        Service(new JsonObject { ["max_rounds"] = 9, ["worker_model"] = new JsonObject { ["trivial"] = "sonnet" } });
        AiflowJson.Write(ProjectPath, new JsonObject { ["concurrency"] = 1, ["worker_model"] = new JsonObject { ["complex"] = "opus" } });

        var added = _p.Store.MigrateConfig();
        var file = (JsonObject)AiflowJson.Read(ProjectPath)!;

        Assert.Contains("max_rounds", added);
        Assert.Equal(9, (int)file["max_rounds"]!);
        Assert.Equal(1, (int)file["concurrency"]!);
        Assert.Contains("worker_model.trivial", added);
        Assert.Equal("sonnet", (string)file["worker_model"]!["trivial"]!);
        Assert.Equal("opus", (string)file["worker_model"]!["complex"]!);
        Assert.False(file.ContainsKey("ui_port"));
        Assert.False(file.ContainsKey("tick_seconds"));
    }

    [Fact]
    public void Migration_never_changes_a_value_the_project_has()
    {
        AiflowJson.Write(ProjectPath, new JsonObject
        {
            ["max_rounds"] = 2,
            ["worker_effort"] = "high",
            ["worker_model"] = new JsonObject { ["trivial"] = "haiku" },
            ["tick_seconds"] = 30,
        });
        _p.Store.MigrateConfig();
        Service(new JsonObject
        {
            ["max_rounds"] = 9,
            ["worker_effort"] = "low",
            ["worker_model"] = new JsonObject { ["trivial"] = "opus", ["simple"] = "opus", ["complex"] = "opus" },
        });

        var added = _p.Store.MigrateConfig();
        var file = (JsonObject)AiflowJson.Read(ProjectPath)!;

        Assert.Empty(added);
        Assert.Equal(2, (int)file["max_rounds"]!);
        Assert.Equal("high", (string)file["worker_effort"]!);
        Assert.Equal("haiku", (string)file["worker_model"]!["trivial"]!);
        Assert.Equal(30, (int)file["tick_seconds"]!); // an old key the project file keeps, unread
    }
}
