using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;

namespace Aiflow.Service.Tests;

/// <summary>The panel actions of the machine settings, the opencode key and the limits refresh.</summary>
public sealed class GlobalSettingsActionsTests : PanelCase
{
    [Theory]
    [InlineData("set_session_open", "\"terminal\"", "\"window\"")]
    [InlineData("set_console_keep_tabs", "false", "\"no\"")]
    [InlineData("set_console_close_finished", "true", "\"yes\"")]
    [InlineData("set_limits_warn_percent", "80", "85")]
    [InlineData("set_limits_pace_notify", "false", "0")]
    [InlineData("set_limits_on_exhausted", "\"ask\"", "\"stop\"")]
    [InlineData("set_claude_usage_poll", "false", "\"off\"")]
    [InlineData("set_update_channel", "\"prerelease\"", "\"beta\"")]
    [InlineData("set_tick_seconds", "20", "5")]
    [InlineData("set_ui_port", "9100", "70000")]
    public void Setting_takes_a_valid_value_and_refuses_another_with_400(string action, string good, string bad)
    {
        var (badStatus, _) = Run(action, new JsonObject { ["value"] = JsonNode.Parse(bad) });

        Assert.Equal(400, badStatus);
        Assert.False(File.Exists(GlobalSettings.ConfigPath()));

        var (status, body) = Run(action, new JsonObject { ["value"] = JsonNode.Parse(good) });

        Assert.Equal(200, status);
        var key = action["set_".Length..];
        Assert.Equal(good, body[key]!.ToJsonString());
        Assert.Equal(good, AiflowJson.Read(GlobalSettings.ConfigPath())![key]!.ToJsonString());
        Assert.Equal(good, Run("get_settings").Body[key]!.ToJsonString());
        Assert.Null(AiflowJson.Read(Path.Combine(Root, ".aiflow", "config.json"))![key]); // never in the project config
    }

    private string OtherRoot => Path.Combine(Root, "other");

    private LocalActions TwoProjects() => PanelHost.ActionsOf(new LocalProjects(() => [Root, OtherRoot], Clock), null, () => { }, Seams);

    private (int Status, JsonObject Body) Groups(JsonObject body) => Run("project_groups", body, actions: TwoProjects());

    [Fact]
    public void Project_groups_action_writes_config_json_and_keeps_the_other_keys()
    {
        Assert.Equal(200, Run("set_limits_warn_percent", new JsonObject { ["value"] = 95 }).Status);
        var other = PanelLinks.ProjectKey(OtherRoot);

        var (status, body) = Groups(new JsonObject { ["op"] = "join", ["key"] = Key, ["target"] = other });

        Assert.Equal(200, status);
        Assert.True((bool)body["ok"]!);
        var answer = (JsonArray)body["project_groups"]!;
        var id = (string)answer[0]!["id"]!;
        Assert.Equal([other, Key], ((JsonArray)answer[0]!["keys"]!).Select(k => (string)k!));
        var file = (JsonObject)AiflowJson.Read(GlobalSettings.ConfigPath())!;
        Assert.Equal(95, (int)file["limits_warn_percent"]!);
        Assert.Equal(id, (string)((JsonArray)file["project_groups"]!)[0]!["id"]!);

        var renamed = Groups(new JsonObject { ["op"] = "rename", ["id"] = id, ["value"] = "Shop" });
        var collapsed = Groups(new JsonObject { ["op"] = "collapse", ["id"] = id, ["value"] = true });

        Assert.Equal(200, renamed.Status);
        Assert.Equal(("Shop", true), (GlobalSettings.ReadGroups()[0].Name, ((JsonArray)collapsed.Body["project_groups"]!)[0]!["collapsed"]!.GetValue<bool>()));

        Assert.Equal(200, Groups(new JsonObject { ["op"] = "leave", ["key"] = other }).Status);
        Assert.Empty(GlobalSettings.ReadGroups());
        Assert.Equal(95, (int)((JsonObject)AiflowJson.Read(GlobalSettings.ConfigPath())!)["limits_warn_percent"]!);
    }

    [Fact]
    public void Project_groups_with_an_unknown_project_is_400_and_writes_nothing()
    {
        var (status, body) = Groups(new JsonObject { ["op"] = "join", ["key"] = Key, ["target"] = "nobody-1234" });

        Assert.Equal(400, status);
        Assert.False(string.IsNullOrEmpty((string?)body["error"]));
        Assert.False(File.Exists(GlobalSettings.ConfigPath()));
        Assert.Equal(400, Groups(new JsonObject { ["op"] = "dance" }).Status);
        Assert.False(File.Exists(GlobalSettings.ConfigPath()));
    }

    [Fact]
    public void Project_groups_answer_hides_keys_of_projects_the_panel_does_not_serve()
    {
        var other = PanelLinks.ProjectKey(OtherRoot);
        File.WriteAllText(GlobalSettings.ConfigPath(), $$"""
            {"project_groups": [{"id": "g00000001", "name": "A", "keys": ["{{Key}}", "{{other}}", "forgotten"], "collapsed": false}]}
            """);

        var (_, one) = Run("project_groups", new JsonObject { ["op"] = "collapse", ["id"] = "g00000001", ["value"] = false });
        var (_, both) = Groups(new JsonObject { ["op"] = "collapse", ["id"] = "g00000001", ["value"] = true });

        Assert.Empty((JsonArray)one["project_groups"]!); // one served project: the group is not shown
        Assert.Equal([Key, other], ((JsonArray)both["project_groups"]![0]!["keys"]!).Select(k => (string)k!));
        Assert.Contains("forgotten", File.ReadAllText(GlobalSettings.ConfigPath()), StringComparison.Ordinal);
    }

    [Fact]
    public void Project_groups_refuse_a_damaged_config()
    {
        File.WriteAllText(GlobalSettings.ConfigPath(), "[1, 2]");

        var (status, _) = Groups(new JsonObject { ["op"] = "leave", ["key"] = Key });

        Assert.Equal(400, status);
        Assert.Equal("[1, 2]", File.ReadAllText(GlobalSettings.ConfigPath()));
    }

    [Fact]
    public void Settings_carry_the_machine_defaults_and_whether_the_key_is_set()
    {
        var body = Run("get_settings").Body;

        Assert.Equal(("panel", true, 90, true, "pause", false),
            (JsonRead.AsString(body["session_open"]), (bool)body["console_keep_tabs"]!, (int)body["limits_warn_percent"]!,
                (bool)body["limits_pace_notify"]!, JsonRead.AsString(body["limits_on_exhausted"]), (bool)body["opencode_key_set"]!));
    }

    [Fact]
    public void Machine_settings_need_no_project_and_never_carry_the_key()
    {
        Assert.Equal(200, Run("set_limits_warn_percent", new JsonObject { ["value"] = 95 }).Status);
        Assert.Equal(200, Run("set_opencode_key", new JsonObject { ["value"] = "sk-secret-2" }).Status);
        var none = PanelHost.ActionsOf(new LocalProjects(() => [], Clock), null, () => { }, Seams);

        foreach (var (status, body) in new[]
                 {
                     Run("get_machine_settings", new JsonObject { ["project"] = null }),
                     Run("get_machine_settings", new JsonObject { ["project"] = null }, actions: none),
                 })
        {
            Assert.Equal(200, status);
            Assert.Equal(("panel", true, 95, true, "pause", true),
                (JsonRead.AsString(body["session_open"]), (bool)body["console_keep_tabs"]!, (int)body["limits_warn_percent"]!,
                    (bool)body["limits_pace_notify"]!, JsonRead.AsString(body["limits_on_exhausted"]), (bool)body["opencode_key_set"]!));
            Assert.True((bool)body["claude_usage_poll"]!); // on by default
            Assert.Equal("stable", JsonRead.AsString(body["update_channel"])); // stable by default
            Assert.False((bool)body["console_close_finished"]!); // off by default
            Assert.Equal((8765, 45), ((int)body["ui_port"]!, (int)body["tick_seconds"]!));
            Assert.Empty((JsonObject)body["limits_approval"]!); // no threshold: no agent waits
            Assert.Equal(12, body.Count);
            Assert.DoesNotContain("sk-secret-2", AiflowJson.Line(body), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Threshold_of_the_pause_is_written_by_window_and_null_switches_it_off()
    {
        static JsonObject Body(string provider, string window, JsonNode? percent) =>
            new() { ["provider"] = provider, ["window"] = window, ["percent"] = percent };

        Assert.Equal(400, Run("set_limits_approval", Body("claude", "month", 80)).Status);
        Assert.Equal(400, Run("set_limits_approval", Body("claude", "week", 100)).Status);
        Assert.Equal(400, Run("set_limits_approval", Body("claude", "week", "80")).Status);
        Assert.False(File.Exists(GlobalSettings.ConfigPath()));

        Assert.Equal(200, Run("set_limits_approval", Body("claude", "week", 80)).Status);
        var (status, body) = Run("set_limits_approval", Body("opencode", "month", 60));

        Assert.Equal(200, status);
        const string both = "{\"claude\": {\"week\": 80}, \"opencode\": {\"month\": 60}}";
        Assert.Equal(both, AiflowJson.Line(body["limits_approval"]));
        Assert.Equal(both, AiflowJson.Line(Run("get_machine_settings").Body["limits_approval"]));

        Run("set_limits_approval", Body("claude", "week", null));
        Assert.Equal("{\"opencode\": {\"month\": 60}}", AiflowJson.Line(Run("get_settings").Body["limits_approval"]));
    }

    [Fact]
    public void Permission_lifts_the_named_windows_and_only_the_service_panel_gives_it()
    {
        Assert.Null(GlobalSettings.SetApproval("claude", "week", 80));
        AiflowJson.Write(LimitHolds.PathOf(), JsonNode.Parse($$$"""
            {"holds": {"claude": {"at": "{{{Time.Iso(Clock)}}}", "windows": {
              "week": {"used_percent": 82, "threshold_percent": 80, "resets_at": "{{{Time.Iso(Clock.Now.AddDays(2))}}}"},
              "five_hour": {"used_percent": 91, "threshold_percent": 90, "resets_at": "{{{Time.Iso(Clock.Now.AddHours(2))}}}"} } } },
             "allowed": {}}
            """));
        var service = PanelHost.ActionsOf(new LocalProjects(() => [Root], Clock), new ServiceHost(Seams), () => { }, Seams);
        static JsonObject Body(string provider, params string[] windows) =>
            new() { ["provider"] = provider, ["windows"] = new JsonArray([.. windows.Select(w => (JsonNode)w)]) };

        Assert.Equal(400, Run("allow_limit", Body("claude", "week")).Status); // aiflow ui has no limits
        Assert.Equal(400, Run("allow_limit", Body("claude"), actions: service).Status);
        Assert.Equal(400, Run("allow_limit", Body("claude", "year"), actions: service).Status);

        var (status, body) = Run("allow_limit", Body("claude", "week"), actions: service);

        Assert.Equal(200, status);
        var hold = Assert.Single((JsonArray)body["limits"]!["holds"]!)!;
        Assert.Equal("five_hour", JsonRead.AsString(Assert.Single((JsonArray)hold["windows"]!)!["id"]));
        Assert.Empty((JsonArray)Run("allow_limit", Body("claude", "five_hour"), actions: service).Body["limits"]!["holds"]!);
        Assert.Empty(LimitHolds.Read());
    }

    [Fact]
    public void Key_is_stored_in_its_file_and_never_answered()
    {
        var (status, body) = Run("set_opencode_key", new JsonObject { ["value"] = " sk-secret-1 " });

        Assert.Equal(200, status);
        Assert.True((bool)body["opencode_key_set"]!);
        Assert.DoesNotContain("sk-secret-1", AiflowJson.Line(body), StringComparison.Ordinal);
        Assert.Equal("sk-secret-1", GlobalSettings.ReadKey());
        Assert.True((bool)Run("get_settings").Body["opencode_key_set"]!);
        Assert.DoesNotContain("sk-secret-1", AiflowJson.Line(Run("get_settings").Body), StringComparison.Ordinal);
        Assert.False(File.Exists(GlobalSettings.ConfigPath()));
        Assert.DoesNotContain(LoggedEvents(), e => AiflowJson.Line(e).Contains("sk-secret-1", StringComparison.Ordinal));

        Assert.Equal(400, Run("set_opencode_key", new JsonObject { ["value"] = "sk with space" }).Status);
        Assert.Equal(400, Run("set_opencode_key", new JsonObject { ["value"] = 42 }).Status);
        Assert.Equal("sk-secret-1", GlobalSettings.ReadKey());

        Assert.False((bool)Run("set_opencode_key", new JsonObject { ["value"] = string.Empty }).Body["opencode_key_set"]!);
        Assert.False(File.Exists(GlobalSettings.KeyPath()));
    }

    [Fact]
    public void Panel_port_answers_the_new_address_and_zero_turns_the_panel_off()
    {
        var (status, body) = Run("set_ui_port", new JsonObject { ["value"] = 9100 });

        Assert.Equal(200, status);
        Assert.Equal("http://127.0.0.1:9100/", JsonRead.AsString(body["url"]));
        Assert.Equal(9100, GlobalSettings.Read().UiPort);

        var (offStatus, off) = Run("set_ui_port", new JsonObject { ["value"] = 0 });

        Assert.Equal(200, offStatus);
        Assert.Equal((0, string.Empty), ((int)off["ui_port"]!, JsonRead.AsString(off["url"])));
        Assert.Equal(0, GlobalSettings.Read().UiPort);
    }

    [Fact]
    public void Service_settings_refuse_a_busy_lock_and_a_damaged_file()
    {
        var path = GlobalSettings.ConfigPath();
        var held = new FileLock(Path.Combine(Path.GetDirectoryName(path)!, "config.lock"), staleMinutes: 0);
        Assert.True(held.Acquire());
        try
        {
            Assert.NotNull(GlobalSettings.Set(GlobalSettings.TickSeconds, 30));
            Assert.False(File.Exists(path));
        }
        finally
        {
            held.Release();
        }

        File.WriteAllText(path, "[1, 2]");
        Assert.Equal(400, Run("set_tick_seconds", new JsonObject { ["value"] = 30 }).Status);
        Assert.Equal("[1, 2]", File.ReadAllText(path));
        Assert.Equal(GlobalSettings.DefaultTickSeconds, GlobalSettings.Read().TickSeconds);
    }

    [Fact]
    public void Update_channel_is_stable_when_absent_or_invalid()
    {
        Assert.Equal(GlobalSettings.StableChannel, GlobalSettings.Read().UpdateChannel);
        File.WriteAllText(GlobalSettings.ConfigPath(), """{"update_channel": "nightly"}""");
        Assert.Equal(GlobalSettings.StableChannel, GlobalSettings.Read().UpdateChannel);
        File.WriteAllText(GlobalSettings.ConfigPath(), """{"update_channel": "prerelease"}""");
        Assert.Equal(GlobalSettings.PrereleaseChannel, GlobalSettings.Read().UpdateChannel);
        Assert.Equal(GlobalSettings.PrereleaseChannel, AppUpdate.Channel());
    }

    [Fact]
    public void Limits_refresh_needs_the_service()
    {
        Assert.Equal(400, Run("refresh_limits").Status);
    }
}
