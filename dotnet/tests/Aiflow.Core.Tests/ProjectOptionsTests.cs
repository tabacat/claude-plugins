using System.Text.Json.Nodes;

namespace Aiflow.Core.Tests;

/// <summary>The options of the project settings window and the write of several keys at once.</summary>
public sealed class ProjectOptionsTests : IDisposable
{
    private readonly TempProject _p = new();

    public void Dispose() => _p.Dispose();

    private static IEnumerable<string> DefaultKeys() => Settings.DefaultConfig()
        .SelectMany(kv => kv.Value is JsonObject sub ? sub.Select(s => $"{kv.Key}.{s.Key}") : [kv.Key]);

    [Fact]
    public void Every_default_key_is_in_exactly_one_field()
    {
        var options = ProjectOptions.Sections.SelectMany(s => s.Fields).SelectMany(f => f.Options).ToList();
        var keys = options.Where(o => !o.NoDefault).Select(o => o.Key).ToList();

        Assert.Equal(options.Count, options.Select(o => o.Key).Distinct().Count());
        Assert.Equal(DefaultKeys().Order(), keys.Order());
        // an option without a default is not in the built-in config
        Assert.All(options.Where(o => o.NoDefault), o => Assert.DoesNotContain(o.Key, DefaultKeys()));
    }

    [Fact]
    public void Every_option_accepts_its_default()
    {
        foreach (var o in ProjectOptions.All.Where(o => !o.NoDefault))
        {
            var value = ProjectOptions.Get(Settings.DefaultConfig(), o.Key);
            Assert.True(ProjectOptions.Check(o, value, out _) is null, o.Key);
        }
    }

    [Fact]
    public void Values_are_checked_by_kind()
    {
        string? Check(string key, JsonNode? value) => ProjectOptions.TryGet(key, out var o) ? ProjectOptions.Check(o, value, out _) : "unknown";

        Assert.Null(Check("concurrency", 3));
        Assert.NotNull(Check("concurrency", 0));
        Assert.NotNull(Check("concurrency", 1.5));
        Assert.NotNull(Check("concurrency", "3"));
        Assert.Null(Check("worktree_keep_hours", -1));
        Assert.NotNull(Check("remote", "true"));
        Assert.Null(Check("remote", false));
        Assert.Null(Check("require_ci", true));
        Assert.Null(Check("require_ci", "auto"));
        Assert.NotNull(Check("require_ci", "maybe"));
        Assert.NotNull(Check("base_branch", "  "));
        Assert.NotNull(Check("description", "a\nb"));
        Assert.NotNull(Check("description", new string('x', 161)));
        Assert.NotNull(Check("after_merge", "make"));
        Assert.NotNull(Check("after_merge", new JsonArray("a", 1)));
        Assert.Null(Check("planner_effort", string.Empty));
        Assert.NotNull(Check("planner_effort", "huge"));
        Assert.NotNull(Check("planner_model", string.Empty));
        Assert.Null(Check("planner_model", "claude-opus-4-1"));
        Assert.Null(Check("reviewer_model", string.Empty));

        Assert.True(ProjectOptions.TryGet("after_merge", out var list));
        Assert.Null(ProjectOptions.Check(list, new JsonArray(" make ", "", "deploy"), out var lines));
        Assert.Equal(["make", "deploy"], lines!.AsArray().Select(x => (string)x!));
        Assert.True(ProjectOptions.TryGet("require_ci", out var ci));
        Assert.Null(ProjectOptions.Check(ci, "false", out var flag));
        Assert.False(flag!.GetValue<bool>());
    }

    [Fact]
    public void Folders_option_is_project_only_and_local_without_a_default()
    {
        Assert.True(ProjectOptions.TryGet(AttachedFolders.Key, out var o));
        Assert.True(o.LocalOnly);
        Assert.True(o.NoDefault);
        Assert.False(Settings.DefaultConfig().ContainsKey(AttachedFolders.Key));
        var field = ProjectOptions.Sections.SelectMany(s => s.Fields).Single(f => f.Options.Contains(o));
        Assert.True(field.ProjectOnly);
        Assert.Equal("folders", field.Kind);

        var defaults = Settings.DefaultConfig();
        var local = ProjectOptions.Snapshot(_p.Store.Config(), _p.Store.UserConfig()!, local: true, defaults);
        var entry = local["options"]!.AsArray().Single(x => (string)x!["key"]! == AttachedFolders.Key)!;
        Assert.False((bool)entry["is_set"]!);
        var remote = ProjectOptions.Snapshot(_p.Store.Config(), _p.Store.UserConfig()!, local: false, defaults);
        Assert.DoesNotContain(remote["options"]!.AsArray(), x => (string)x!["key"]! == AttachedFolders.Key);
        // the defaults for all projects have no attached folders: the field is of one project only
        var all = ProjectOptions.Snapshot(defaults, defaults, local: true, defaults, defaultsMode: true);
        Assert.DoesNotContain(all["options"]!.AsArray(), x => (string)x!["key"]! == AttachedFolders.Key);
    }

    [Fact]
    public void Folders_field_has_its_own_section_right_after_general()
    {
        var ids = ProjectOptions.Sections.Select(s => s.Id).ToList();
        Assert.Equal("gen", ids[0]);
        Assert.Equal("folders", ids[1]);
        var folders = ProjectOptions.Sections[1];
        Assert.Equal("folders", Assert.Single(folders.Fields).Kind);
        Assert.DoesNotContain(ProjectOptions.Sections[0].Fields, f => f.Kind == "folders");

        // the hub has no such field: the section vanishes from its snapshot
        var remote = ProjectOptions.Snapshot(_p.Store.Config(), _p.Store.UserConfig()!, local: false, Settings.DefaultConfig());
        Assert.DoesNotContain(remote["sections"]!.AsArray(), x => (string)x!["id"]! == "folders");
        var local = ProjectOptions.Snapshot(_p.Store.Config(), _p.Store.UserConfig()!, local: true, Settings.DefaultConfig());
        Assert.Equal("folders", (string)local["sections"]!.AsArray()[1]!["id"]!);
    }

    [Fact]
    public void Folders_value_is_checked_and_normalised()
    {
        Assert.True(ProjectOptions.TryGet(AttachedFolders.Key, out var o));
        var dir = Path.Combine(_p.Root, "design");
        JsonObject Folder(JsonNode? path, JsonNode? label = null, JsonNode? roles = null, JsonNode? access = null)
        {
            var f = new JsonObject { ["path"] = path, ["label"] = label ?? "UI", ["roles"] = roles ?? new JsonArray("worker") };
            if (access is not null)
            {
                f["access"] = access;
            }

            return f;
        }

        Assert.Null(ProjectOptions.Check(o, null, out var none));
        Assert.Empty(none!.AsArray());

        Assert.Null(ProjectOptions.Check(o, new JsonArray(new JsonObject
        {
            ["path"] = dir + Path.DirectorySeparatorChar,
            ["label"] = "  UI  ",
            ["roles"] = new JsonArray("reviewer", "planner", "reviewer"),
        }), out var value));
        var saved = value!.AsArray().Single()!.AsObject();
        Assert.Equal(dir, (string)saved["path"]!);
        Assert.Equal("UI", (string)saved["label"]!);
        Assert.Equal("read", (string)saved["access"]!);
        Assert.Equal(["planner", "reviewer"], saved["roles"]!.AsArray().Select(x => (string)x!));

        Assert.NotNull(ProjectOptions.Check(o, "x", out _));
        Assert.NotNull(ProjectOptions.Check(o, new JsonArray(new JsonObject { ["label"] = "UI", ["roles"] = new JsonArray("worker") }), out _));
        Assert.NotNull(ProjectOptions.Check(o, new JsonArray(Folder("design")), out _));
        Assert.NotNull(ProjectOptions.Check(o, new JsonArray(Folder(dir, label: " ")), out _));
        Assert.NotNull(ProjectOptions.Check(o, new JsonArray(Folder(dir, roles: new JsonArray())), out _));
        Assert.NotNull(ProjectOptions.Check(o, new JsonArray(Folder(dir, roles: new JsonArray("tester"))), out _));
        Assert.NotNull(ProjectOptions.Check(o, new JsonArray(Folder(dir, access: "all")), out _));
        Assert.NotNull(ProjectOptions.Check(o, new JsonArray(Folder(dir), Folder(dir + Path.DirectorySeparatorChar, label: "Other")), out _));
        if (OperatingSystem.IsWindows())
        {
            Assert.NotNull(ProjectOptions.Check(o, new JsonArray(Folder(dir), Folder(dir.ToUpperInvariant(), label: "Other")), out _));
        }

        Assert.Null(ProjectOptions.Check(o, new JsonArray(Folder(dir, access: "write")), out var write));
        Assert.Equal("write", (string)write!.AsArray().Single()!["access"]!);
    }

    [Fact]
    public void Snapshot_tells_the_value_the_default_and_whether_the_file_sets_it()
    {
        _p.Store.UpdateConfig(new Dictionary<string, JsonNode?> { ["worker_model.trivial"] = "sonnet", ["concurrency"] = 4 }, []);
        var snap = ProjectOptions.Snapshot(_p.Store.Config(), _p.Store.UserConfig()!, local: false, _p.Store.DefaultsConfig());
        var options = snap["options"]!.AsArray().ToDictionary(o => (string)o!["key"]!);

        Assert.Equal(4, (int)options["concurrency"]!["value"]!);
        Assert.True((bool)options["concurrency"]!["is_set"]!);
        Assert.Equal("sonnet", (string)options["worker_model.trivial"]!["value"]!);
        Assert.True((bool)options["worker_model.trivial"]!["is_set"]!);
        Assert.False(options.ContainsKey("test_command")); // the aiflow server does not see the commands of this machine
        Assert.DoesNotContain("test_command", snap["sections"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.Equal("project", (string)snap["mode"]!);
    }

    [Fact]
    public void Snapshot_of_the_defaults_has_no_option_only_a_project_has()
    {
        var snap = ProjectOptions.Snapshot(Settings.DefaultConfig(), [], local: true, Settings.DefaultConfig(), defaultsMode: true);
        var keys = snap["options"]!.AsArray().Select(o => (string)o!["key"]!).ToList();

        Assert.Equal("defaults", (string)snap["mode"]!);
        Assert.Equal(ProjectOptions.DefaultsFile, (string)snap["file"]!);
        Assert.DoesNotContain(keys, ProjectOptions.IsProjectOnly);
        Assert.Contains("concurrency", keys);
        foreach (var key in new[] { "description", "base_branch", "gh_account", "test_command", "dev_server" })
        {
            Assert.True(ProjectOptions.IsProjectOnly(key), key);
            Assert.DoesNotContain($"\"{key}\"", snap["sections"]!.ToJsonString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_panel_port_and_the_pass_interval_are_not_project_options()
    {
        Assert.False(ProjectOptions.TryGet("ui_port", out _));
        Assert.False(ProjectOptions.TryGet("tick_seconds", out _));
        Assert.False(Settings.DefaultConfig().ContainsKey("ui_port"));
        Assert.False(Settings.DefaultConfig().ContainsKey("tick_seconds"));
    }

    [Fact]
    public void UpdateConfig_writes_only_the_given_keys_and_reset_removes_them()
    {
        var path = Path.Combine(_p.Root, ".aiflow", "config.json");
        var user = (JsonObject)PyJson.Read(path)!;
        user["custom_key"] = "keep";
        user["worker_effort"] = "high";
        PyJson.Write(path, user);

        _p.Store.UpdateConfig(new Dictionary<string, JsonNode?>
        {
            ["max_rounds"] = 7,
            ["worker_effort.trivial"] = "low",
            ["labels.retry"] = "again",
        }, ["base_fix"]);

        var file = (JsonObject)PyJson.Read(path)!;
        Assert.Equal("keep", (string)file["custom_key"]!);
        Assert.Equal(7, (int)file["max_rounds"]!);
        Assert.False(file.ContainsKey("base_fix"));
        Assert.Equal("low", (string)file["worker_effort"]!["trivial"]!);
        Assert.Equal("high", (string)file["worker_effort"]!["complex"]!);
        Assert.Equal("again", (string)file["labels"]!["retry"]!);

        _p.Store.UpdateConfig(new Dictionary<string, JsonNode?>(), ["labels.retry", "labels.approved", "labels.needs_human"]);
        Assert.False(((JsonObject)PyJson.Read(path)!).ContainsKey("labels"));
        Assert.Equal("retry", (string)_p.Store.Config()["labels"]!["retry"]!);
    }
}
