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
    public void Every_role_row_has_a_tool_a_model_and_an_effort_and_the_planner_two_rows()
    {
        var tools = ProjectOptions.All.Where(o => o.Kind == OptionKind.Tool).Select(o => o.Key).ToList();
        Assert.Contains("planner_tool.complex", tools);
        Assert.Contains("planner_tool.simple", tools);
        Assert.Contains("reviewer_tool", tools);
        foreach (var o in ProjectOptions.All.Where(o => o.Kind is OptionKind.Model or OptionKind.Effort))
        {
            Assert.Contains(o.ToolKey, tools);
        }

        Assert.True(ProjectOptions.TryGet("reviewer_tool", out var reviewer));
        Assert.False(reviewer.Session); // the reviewer runs on any CLI
        Assert.True(ProjectOptions.TryGet("worker_tool.simple", out var worker));
        Assert.True(worker.Session);
        Assert.True(ProjectOptions.TryGet("reviewer_model", out var model));
        Assert.Equal("opencode", ProjectOptions.DefaultTool(model));
        Assert.True(ProjectOptions.TryGet("worker_effort.simple", out var simple));
        Assert.Equal("claude", ProjectOptions.DefaultTool(simple));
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
        Assert.Null(Check("planner_effort.simple", string.Empty));
        Assert.NotNull(Check("planner_effort.complex", "huge"));
        Assert.NotNull(Check("planner_model.complex", string.Empty));
        Assert.Null(Check("planner_model.simple", "claude-opus-4-1"));
        Assert.Null(Check("reviewer_model", string.Empty));
        Assert.Null(Check("reviewer_tool", "custom-aider"));
        Assert.NotNull(Check("reviewer_tool", "Claude Code"));
        Assert.NotNull(Check("worker_tool.simple", string.Empty));

        // the model and effort of a row follow its tool
        Assert.True(ProjectOptions.TryGet("reviewer_model", out var model));
        Assert.True(ProjectOptions.TryGet("reviewer_effort", out var effort));
        Assert.Null(ProjectOptions.Check(model, "any model name", out _, "codex", "Codex"));
        Assert.Null(ProjectOptions.Check(effort, "xhigh", out _, "codex", "Codex"));
        Assert.NotNull(ProjectOptions.Check(effort, "max", out _, "codex", "Codex"));
        Assert.Equal(Lang.L("effort у Qwen Code не настраивается", "Qwen Code has no effort setting"), ProjectOptions.Check(effort, "high", out _, "qwen", "Qwen Code"));
        Assert.Null(ProjectOptions.Check(effort, string.Empty, out _, "qwen", "Qwen Code"));
        Assert.Null(ProjectOptions.Check(effort, "max", out _, "antigravity", "Antigravity CLI"));

        Assert.True(ProjectOptions.TryGet("after_merge", out var list));
        Assert.Null(ProjectOptions.Check(list, new JsonArray(" make ", "", "deploy"), out var lines));
        Assert.Equal(["make", "deploy"], lines!.AsArray().Select(x => (string)x!));
        Assert.True(ProjectOptions.TryGet("require_ci", out var ci));
        Assert.Null(ProjectOptions.Check(ci, "false", out var flag));
        Assert.False(flag!.GetValue<bool>());
    }

    [Theory]
    [InlineData("planner_cache_ttl")]
    [InlineData("worker_cache_ttl")]
    [InlineData("reviewer_cache_ttl")]
    public void A_cache_lifetime_is_empty_five_minutes_or_an_hour(string key)
    {
        Assert.True(ProjectOptions.TryGet(key, out var o));
        Assert.Equal(string.Empty, (string)Settings.DefaultConfig()[key]!);
        Assert.All(["", "5m", "1h"], value => Assert.Null(ProjectOptions.Check(o, value, out _)));
        Assert.NotNull(ProjectOptions.Check(o, "10m", out _));

        // a hand-edited file with another value counts as empty
        Assert.Equal("5m", Settings.CacheTtl(new JsonObject { [key] = "5m" }, key));
        Assert.Equal(string.Empty, Settings.CacheTtl(new JsonObject { [key] = "10m" }, key));
        Assert.Equal(string.Empty, Settings.CacheTtl(new JsonObject { [key] = 5 }, key));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void The_fields_of_the_models_are_grouped_by_role(bool local, bool defaultsMode)
    {
        var sections = ProjectOptions.Describe(local, defaultsMode);

        var models = sections.Single(s => (string)s!["id"]! == "models")!;
        var groups = models["groups"]!.AsArray().Select(g => (string)g!["id"]!).ToList();
        Assert.Equal(["planner", "designer", "worker", "reviewer", "talk", "coordinator", "goal"], groups);
        // each field has a group of the list, and no group is empty
        Assert.Equal(groups.Order(), models["fields"]!.AsArray().Select(f => (string)f!["group"]!).Distinct().Order());
        Assert.All(sections.Where(s => (string)s!["id"]! != "models"), s =>
        {
            Assert.False(((JsonObject)s!).ContainsKey("groups"));
            Assert.All(s!["fields"]!.AsArray(), f => Assert.False(((JsonObject)f!).ContainsKey("group")));
        });
    }

    [Fact]
    public void Options_that_the_aiflow_server_may_change()
    {
        // a new option needs a decision: a command of the machine or a rule of approval and merge is LocalOnly
        string[] expected =
        [
            "description", "concurrency", "session_idle_minutes", "remote",
            "planner_tool.complex", "planner_model.complex", "planner_effort.complex",
            "planner_tool.simple", "planner_model.simple", "planner_effort.simple", "planner_context",
            "designer_tool", "designer_model", "designer_effort", "designer_context",
            "worker_tool.trivial", "worker_model.trivial", "worker_effort.trivial",
            "worker_tool.simple", "worker_model.simple", "worker_effort.simple",
            "worker_tool.complex", "worker_model.complex", "worker_effort.complex", "worker_opus_effort", "worker_context",
            "discuss_tool", "discuss_model", "discuss_effort", "ask_tool", "ask_model", "ask_effort",
            "coordinator_tool", "coordinator_model", "coordinator_effort", "goal_tool", "goal_model", "goal_effort",
            "reviewer_tool", "reviewer_model", "reviewer_effort",
            "planner_cache_ttl", "worker_cache_ttl", "reviewer_cache_ttl",
            "goal_max_rounds", "plan_check_rounds", "plan_check_wait_minutes", "max_rounds", "retry_rounds", "reviewer_session",
            "reviewer_idle_minutes", "reviewer_timeout_minutes", "auto_review", "review_during_ci", "review_concurrency",
            "ci_timeout_minutes", "max_ci_fixes", "merge_wait_minutes", "base_fix", "base_fix_reruns", "base_infra_rerun_minutes",
            "explorer", "search_guard", "background_idle_minutes", "auto_resume", "rate_limit_pause_minutes", "answered_ttl_hours",
            "notify", "desktop_notify", "worktree_keep_hours", "session_keep_days", "files_keep_days",
        ];

        Assert.Equal(expected.Order(StringComparer.Ordinal),
            ProjectOptions.All.Where(o => !o.LocalOnly).Select(o => o.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_preview_is_set_only_on_the_machine_and_only_for_a_project()
    {
        foreach (var key in new[] { "ui_preview.command", "ui_preview.dir", "ui_preview.notes" })
        {
            Assert.True(ProjectOptions.TryGet(key, out var o));
            Assert.True(o.LocalOnly, key);
            Assert.True(ProjectOptions.Sections.SelectMany(s => s.Fields).Single(f => f.Options.Contains(o)).ProjectOnly, key);
        }
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("web", true)]
    [InlineData("web/ui..kit", true)]
    [InlineData("..", false)]
    [InlineData("web/../../other", false)]
    [InlineData("web\\..", false)]
    [InlineData("/srv/web", false)]
    [InlineData("\\\\host\\share", false)]
    [InlineData("C:/web", false)]
    [InlineData("~/web", false)]
    public void The_preview_folder_is_inside_the_repository(string dir, bool ok)
    {
        Assert.True(ProjectOptions.TryGet("ui_preview.dir", out var o));
        Assert.Equal(ok, ProjectOptions.Check(o, dir, out _) is null);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("a..b")]
    [InlineData("-x")]
    [InlineData("refs/heads/main:refs/heads/x")]
    [InlineData("HEAD")]
    public void Base_branch_must_be_a_git_branch_name(string value)
    {
        Assert.True(ProjectOptions.TryGet("base_branch", out var o));

        Assert.NotNull(ProjectOptions.Check(o, value, out _));
        Assert.Null(ProjectOptions.Check(o, " release/1.x ", out var saved));
        Assert.Equal("release/1.x", (string)saved!);
        // other names are free text
        Assert.True(ProjectOptions.TryGet("labels.retry", out var label));
        Assert.Null(ProjectOptions.Check(label, "try again", out _));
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
        var user = (JsonObject)AiflowJson.Read(path)!;
        user["custom_key"] = "keep";
        user["worker_effort"] = "high";
        AiflowJson.Write(path, user);

        _p.Store.UpdateConfig(new Dictionary<string, JsonNode?>
        {
            ["max_rounds"] = 7,
            ["worker_effort.trivial"] = "low",
            ["labels.retry"] = "again",
        }, ["base_fix"]);

        var file = (JsonObject)AiflowJson.Read(path)!;
        Assert.Equal("keep", (string)file["custom_key"]!);
        Assert.Equal(7, (int)file["max_rounds"]!);
        Assert.False(file.ContainsKey("base_fix"));
        Assert.Equal("low", (string)file["worker_effort"]!["trivial"]!);
        Assert.Equal("high", (string)file["worker_effort"]!["complex"]!);
        Assert.Equal("again", (string)file["labels"]!["retry"]!);

        _p.Store.UpdateConfig(new Dictionary<string, JsonNode?>(), ["labels.retry", "labels.approved", "labels.needs_human"]);
        Assert.False(((JsonObject)AiflowJson.Read(path)!).ContainsKey("labels"));
        Assert.Equal("retry", (string)_p.Store.Config()["labels"]!["retry"]!);
    }
}
