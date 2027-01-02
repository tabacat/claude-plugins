using System.Text.Json;
using Aiflow.Server.Modes;

namespace Aiflow.Server.Tests.Modes;

public sealed class ActionRegistryTests
{
    private const bool Remote = true;
    private const bool LocalOnly = false;

    /// <summary>The registry of the panel actions, in its order: name, remote, what it needs.</summary>
    private static readonly (string Name, bool RemoteOk, ActionNeed Need)[] Expected =
    [
        ("tick", Remote, ActionNeed.None),
        ("pause", Remote, ActionNeed.Init),
        ("resume", Remote, ActionNeed.Init),
        ("accept_red", LocalOnly, ActionNeed.Init),
        ("fix_base", LocalOnly, ActionNeed.Init),
        ("retry", Remote, ActionNeed.Init),
        ("approve", Remote, ActionNeed.Init),
        ("undo", Remote, ActionNeed.Init),
        ("rerun_ci", Remote, ActionNeed.Init),
        ("run_workflow", Remote, ActionNeed.Init),
        ("rerun_script", LocalOnly, ActionNeed.Init),
        ("serve_ready", LocalOnly, ActionNeed.Init),
        ("cancel", Remote, ActionNeed.Init),
        ("cancel_preview", Remote, ActionNeed.Init),
        ("hold", Remote, ActionNeed.Init),
        ("unhold", Remote, ActionNeed.Init),
        ("auto_approve", Remote, ActionNeed.Init),
        ("amend", Remote, ActionNeed.Init),
        ("after", Remote, ActionNeed.Init),
        ("set_description", Remote, ActionNeed.Init),
        ("set_explorer", Remote, ActionNeed.Init),
        ("set_reviewer_model", Remote, ActionNeed.Init),
        ("set_coordinator_model", LocalOnly, ActionNeed.Init),
        ("enqueue", Remote, ActionNeed.Init),
        ("get_settings", Remote, ActionNeed.Init),
        ("get_project_config", Remote, ActionNeed.Init),
        ("set_project_config", Remote, ActionNeed.Init),
        ("get_version", LocalOnly, ActionNeed.None),
        ("open_url", LocalOnly, ActionNeed.None),
        ("open_folder", LocalOnly, ActionNeed.Store),
        ("open_attached_folder", LocalOnly, ActionNeed.Store),
        ("open_file", LocalOnly, ActionNeed.None),
        ("set_lang", LocalOnly, ActionNeed.None),
        ("forget", LocalOnly, ActionNeed.Store),
        ("probe_project", LocalOnly, ActionNeed.None),
        ("add_project", LocalOnly, ActionNeed.None),
        ("open_session", Remote, ActionNeed.Init),
        ("open_orchestrator", Remote, ActionNeed.Init),
        ("home_trusted", LocalOnly, ActionNeed.None),
        ("open_reviewer", Remote, ActionNeed.Init),
        ("get_task_review", Remote, ActionNeed.Init),
        ("allow_paths", LocalOnly, ActionNeed.Init),
        ("add_files", LocalOnly, ActionNeed.Init),
        ("set_test_command", LocalOnly, ActionNeed.Init),
        ("node_join", LocalOnly, ActionNeed.None),
        ("node_leave", LocalOnly, ActionNeed.None),
        ("check_update", LocalOnly, ActionNeed.None),
        ("update_app", LocalOnly, ActionNeed.None),
        ("update_plugin", LocalOnly, ActionNeed.None),
        ("install_plugin", LocalOnly, ActionNeed.None),
        ("set_session_open", LocalOnly, ActionNeed.None),
        ("set_console_keep_tabs", LocalOnly, ActionNeed.None),
        ("set_console_close_finished", LocalOnly, ActionNeed.None),
        ("set_remote_chats", LocalOnly, ActionNeed.None),
        ("set_limits_warn_percent", LocalOnly, ActionNeed.None),
        ("set_limits_pace_notify", LocalOnly, ActionNeed.None),
        ("set_limits_on_exhausted", LocalOnly, ActionNeed.None),
        ("set_limits_approval", LocalOnly, ActionNeed.None),
        ("allow_limit", Remote, ActionNeed.None),
        ("set_claude_usage_poll", LocalOnly, ActionNeed.None),
        ("set_update_channel", LocalOnly, ActionNeed.None),
        ("set_opencode_key", LocalOnly, ActionNeed.None),
        ("refresh_limits", LocalOnly, ActionNeed.None),
        ("get_machine_settings", LocalOnly, ActionNeed.None),
        ("goal_rounds", Remote, ActionNeed.Init),
        ("project_groups", Remote, ActionNeed.None),
        ("get_default_config", LocalOnly, ActionNeed.None),
        ("set_default_config", LocalOnly, ActionNeed.None),
        ("set_ui_port", LocalOnly, ActionNeed.None),
        ("set_tick_seconds", LocalOnly, ActionNeed.None),
        ("get_tools", LocalOnly, ActionNeed.None),
        ("check_tool", LocalOnly, ActionNeed.None),
        ("set_tool", LocalOnly, ActionNeed.None),
        ("add_tool", LocalOnly, ActionNeed.None),
        ("remove_tool", LocalOnly, ActionNeed.None),
        ("refresh_tool_models", LocalOnly, ActionNeed.None),
        ("tool_login", LocalOnly, ActionNeed.None),
        ("finish_tools_setup", LocalOnly, ActionNeed.None),
        ("get_app_plugins", LocalOnly, ActionNeed.None),
        ("refresh_app_plugins", LocalOnly, ActionNeed.None),
        ("add_app_plugin_source", LocalOnly, ActionNeed.None),
        ("remove_app_plugin_source", LocalOnly, ActionNeed.None),
        ("prepare_app_plugin", LocalOnly, ActionNeed.None),
        ("install_app_plugin", LocalOnly, ActionNeed.None),
        ("enable_app_plugin", LocalOnly, ActionNeed.None),
        ("restart_app_plugin", LocalOnly, ActionNeed.None),
        ("remove_app_plugin", LocalOnly, ActionNeed.None),
        ("get_app_plugin_log", LocalOnly, ActionNeed.None),
        ("set_app_plugin_task_limit", LocalOnly, ActionNeed.None),
        ("set_app_plugin_agent", LocalOnly, ActionNeed.None),
        ("session_send", Remote, ActionNeed.None),
        ("session_unsend", Remote, ActionNeed.None),
        ("session_answer", Remote, ActionNeed.None),
        ("session_interrupt", Remote, ActionNeed.None),
        ("session_continue", Remote, ActionNeed.None),
        ("session_window", Remote, ActionNeed.None),
        ("session_tools", Remote, ActionNeed.None),
        ("session_models", Remote, ActionNeed.None),
        ("session_model", Remote, ActionNeed.None),
        ("session_edit", Remote, ActionNeed.None),
    ];

    [Fact]
    public void Registry_has_every_action_in_order_with_its_rights_and_needs()
    {
        Assert.Equal(100, ActionRegistry.All.Count);
        Assert.Equal(Expected, ActionRegistry.All.Select(a => (a.Name, a.RemoteOk, a.Need)));
        Assert.Equal(39, ActionRegistry.All.Count(a => a.RemoteOk));
    }

    [Fact]
    public void Lookup_is_by_exact_name()
    {
        Assert.True(ActionRegistry.TryGet("open_folder", out var info));
        Assert.Equal(ActionNeed.Store, info.Need);
        Assert.True(ActionRegistry.IsRemote("tick"));
        Assert.False(ActionRegistry.IsRemote("TICK"));
        Assert.False(ActionRegistry.IsRemote("set_remote_chats"));
        Assert.False(ActionRegistry.IsRemote("delete_task"));
        Assert.False(ActionRegistry.IsRemote(null));
        Assert.False(ActionRegistry.TryGet("tick ", out _));
    }

    [Fact]
    public void Hub_sends_exactly_the_actions_of_the_node_protocol()
    {
        // rerun_ci is remote in the registry, but the node protocol v1 does not carry it.
        using var schema = JsonDocument.Parse(File.ReadAllBytes(
            Path.Combine(AppContext.BaseDirectory, "protocol", "commands.response.json")));
        var protocol = schema.RootElement
            .GetProperty("properties").GetProperty("commands").GetProperty("items")
            .GetProperty("properties").GetProperty("action").GetProperty("enum")
            .EnumerateArray().Select(e => e.GetString()!).Order(StringComparer.Ordinal).ToList();

        var hub = ActionRegistry.All.Select(a => a.Name).Where(NodeCommands.Accepts).Order(StringComparer.Ordinal).ToList();

        Assert.Equal(protocol, hub);
        Assert.Equal(38, hub.Count);
        Assert.Contains("get_task_review", hub);
        Assert.Contains("auto_approve", hub);
        Assert.Contains("run_workflow", hub);
        Assert.Contains("goal_rounds", hub);
        Assert.Contains("cancel_preview", hub);
        Assert.DoesNotContain("rerun_ci", hub);
        Assert.Contains("hold", hub);
        Assert.Contains("unhold", hub);
    }
}
