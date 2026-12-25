using System.Diagnostics.CodeAnalysis;

namespace Aiflow.Server.Modes;

/// <summary>What an action needs before its handler runs.</summary>
public enum ActionNeed
{
    /// <summary>No project.</summary>
    None,

    /// <summary>A known project, initialized or not.</summary>
    Store,

    /// <summary>An initialized project.</summary>
    Init,
}

/// <summary>An action of the panel: its name, whether the hub may send it to a node, and what it needs.</summary>
public sealed record ActionInfo(string Name, bool RemoteOk, ActionNeed Need);

/// <summary>
/// The actions of the panel for both modes: the hub accepts only the remote ones, the local panel runs every one that has
/// a handler. Names are ordinal.
/// </summary>
public static class ActionRegistry
{
    public const string GetSettings = "get_settings";

    public const string Enqueue = "enqueue";

    public static readonly IReadOnlyList<ActionInfo> All =
    [
        new("tick", true, ActionNeed.None),
        new("pause", true, ActionNeed.Init),
        new("resume", true, ActionNeed.Init),
        new("accept_red", false, ActionNeed.Init),
        new("fix_base", false, ActionNeed.Init),
        new("retry", true, ActionNeed.Init),
        new("approve", true, ActionNeed.Init),
        new("undo", true, ActionNeed.Init),
        new("rerun_ci", true, ActionNeed.Init),
        new("rerun_script", false, ActionNeed.Init),
        new("serve_ready", false, ActionNeed.Init),
        new("cancel", true, ActionNeed.Init),
        new("cancel_preview", true, ActionNeed.Init),
        new("hold", true, ActionNeed.Init),
        new("unhold", true, ActionNeed.Init),
        new("amend", true, ActionNeed.Init),
        new("after", true, ActionNeed.Init),
        new("set_description", true, ActionNeed.Init),
        new("set_explorer", true, ActionNeed.Init),
        new("set_reviewer_model", true, ActionNeed.Init),
        new("set_coordinator_model", false, ActionNeed.Init),
        new(Enqueue, true, ActionNeed.Init),
        new(GetSettings, true, ActionNeed.Init),
        new("get_project_config", true, ActionNeed.Init),
        new("set_project_config", true, ActionNeed.Init),
        new("get_version", false, ActionNeed.None),
        new("open_url", false, ActionNeed.None),
        new("open_folder", false, ActionNeed.Store),
        new("open_attached_folder", false, ActionNeed.Store),
        new("set_lang", false, ActionNeed.None),
        new("forget", false, ActionNeed.Store),
        new("probe_project", false, ActionNeed.None),
        new("add_project", false, ActionNeed.None),
        new("open_session", false, ActionNeed.Init),
        new("open_orchestrator", false, ActionNeed.Init),
        new("home_trusted", false, ActionNeed.None),
        new("open_reviewer", false, ActionNeed.Init),
        new("allow_paths", false, ActionNeed.Init),
        new("add_files", false, ActionNeed.Init),
        new("set_test_command", false, ActionNeed.Init),
        new("node_join", false, ActionNeed.None),
        new("node_leave", false, ActionNeed.None),
        new("check_update", false, ActionNeed.None),
        new("update_app", false, ActionNeed.None),
        new("update_plugin", false, ActionNeed.None),
        new("install_plugin", false, ActionNeed.None),
        new("set_session_open", false, ActionNeed.None),
        new("set_console_keep_tabs", false, ActionNeed.None),
        new("set_console_close_finished", false, ActionNeed.None),
        new("set_limits_warn_percent", false, ActionNeed.None),
        new("set_limits_pace_notify", false, ActionNeed.None),
        new("set_limits_on_exhausted", false, ActionNeed.None),
        new("set_limits_approval", false, ActionNeed.None),
        new("allow_limit", false, ActionNeed.None),
        new("set_claude_usage_poll", false, ActionNeed.None),
        new("set_update_channel", false, ActionNeed.None),
        new("set_opencode_key", false, ActionNeed.None),
        new("refresh_limits", false, ActionNeed.None),
        new("get_machine_settings", false, ActionNeed.None),
        new("goal_rounds", true, ActionNeed.Init),
        new("project_groups", false, ActionNeed.None),
        new("get_default_config", false, ActionNeed.None),
        new("set_default_config", false, ActionNeed.None),
        new("set_ui_port", false, ActionNeed.None),
        new("set_tick_seconds", false, ActionNeed.None),
        new("get_tools", false, ActionNeed.None),
        new("check_tool", false, ActionNeed.None),
        new("set_tool", false, ActionNeed.None),
        new("add_tool", false, ActionNeed.None),
        new("remove_tool", false, ActionNeed.None),
        new("refresh_tool_models", false, ActionNeed.None),
        new("tool_login", false, ActionNeed.None),
        new("finish_tools_setup", false, ActionNeed.None),
        // a session in a holder, found by its sid (also a session of the home folder): send, answer, stop, continue
        new("session_send", false, ActionNeed.None),
        new("session_unsend", false, ActionNeed.None),
        new("session_answer", false, ActionNeed.None),
        new("session_interrupt", false, ActionNeed.None),
        new("session_continue", false, ActionNeed.None),
        new("session_window", false, ActionNeed.None),
        new("session_tools", false, ActionNeed.None),
        new("session_models", false, ActionNeed.None),
        new("session_model", false, ActionNeed.None),
        new("session_edit", false, ActionNeed.None),
    ];

    private static readonly Dictionary<string, ActionInfo> ByName = All.ToDictionary(a => a.Name, StringComparer.Ordinal);

    /// <summary>The entry of <paramref name="name"/>; false for an unknown name or <c>null</c>.</summary>
    public static bool TryGet(string? name, [NotNullWhen(true)] out ActionInfo? info)
    {
        info = null;
        return name is not null && ByName.TryGetValue(name, out info);
    }

    /// <summary>The action is known and a remote user may send it.</summary>
    public static bool IsRemote(string? name) => TryGet(name, out var info) && info.RemoteOk;
}
