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

    public const string OpenSession = "open_session";

    public const string OpenOrchestrator = "open_orchestrator";

    public const string OpenReviewer = "open_reviewer";

    public const string GetTaskReview = "get_task_review";

    public const string SessionSend = "session_send";

    public const string Groups = "project_groups";

    public const string AllowLimit = "allow_limit";

    public const string RunWorkflow = "run_workflow";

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
        new(RunWorkflow, true, ActionNeed.Init),
        new("rerun_script", false, ActionNeed.Init),
        new("serve_ready", false, ActionNeed.Init),
        new("cancel", true, ActionNeed.Init),
        new("cancel_preview", true, ActionNeed.Init),
        new("hold", true, ActionNeed.Init),
        new("unhold", true, ActionNeed.Init),
        new("auto_approve", true, ActionNeed.Init),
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
        new("open_file", false, ActionNeed.None),
        new("set_lang", false, ActionNeed.None),
        new("forget", false, ActionNeed.Store),
        new("probe_project", false, ActionNeed.None),
        new("add_project", false, ActionNeed.None),
        new(OpenSession, true, ActionNeed.Init),
        new(OpenOrchestrator, true, ActionNeed.Init),
        new("home_trusted", false, ActionNeed.None),
        new(OpenReviewer, true, ActionNeed.Init),
        new(GetTaskReview, true, ActionNeed.Init),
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
        new("set_remote_chats", false, ActionNeed.None),
        new("set_limits_warn_percent", false, ActionNeed.None),
        new("set_limits_pace_notify", false, ActionNeed.None),
        new("set_limits_on_exhausted", false, ActionNeed.None),
        new("set_limits_approval", false, ActionNeed.None),
        new(AllowLimit, true, ActionNeed.None),
        new("set_claude_usage_poll", false, ActionNeed.None),
        new("set_update_channel", false, ActionNeed.None),
        new("set_opencode_key", false, ActionNeed.None),
        new("refresh_limits", false, ActionNeed.None),
        new("get_machine_settings", false, ActionNeed.None),
        new("goal_rounds", true, ActionNeed.Init),
        new(Groups, true, ActionNeed.None),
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
        // the plugins of the app: a plugin is a program on this computer, so only its user decides about it
        new("get_app_plugins", false, ActionNeed.None),
        new("refresh_app_plugins", false, ActionNeed.None),
        new("add_app_plugin_source", false, ActionNeed.None),
        new("remove_app_plugin_source", false, ActionNeed.None),
        new("prepare_app_plugin", false, ActionNeed.None),
        new("install_app_plugin", false, ActionNeed.None),
        new("enable_app_plugin", false, ActionNeed.None),
        new("restart_app_plugin", false, ActionNeed.None),
        new("remove_app_plugin", false, ActionNeed.None),
        new("get_app_plugin_log", false, ActionNeed.None),
        new("set_app_plugin_task_limit", false, ActionNeed.None),
        new("set_app_plugin_agent", false, ActionNeed.None),
        // a session in a holder, found by its sid (also a session of the home folder): send, answer, stop, continue
        new(SessionSend, true, ActionNeed.None),
        new("session_unsend", true, ActionNeed.None),
        new("session_answer", true, ActionNeed.None),
        new("session_interrupt", true, ActionNeed.None),
        new("session_continue", true, ActionNeed.None),
        new("session_window", true, ActionNeed.None),
        new("session_tools", true, ActionNeed.None),
        new("session_models", true, ActionNeed.None),
        new("session_model", true, ActionNeed.None),
        new("session_edit", true, ActionNeed.None),
    ];

    private static readonly Dictionary<string, ActionInfo> ByName = All.ToDictionary(a => a.Name, StringComparer.Ordinal);

    /// <summary>The entry of <paramref name="name"/>; false for an unknown name or <c>null</c>.</summary>
    public static bool TryGet(string? name, [NotNullWhen(true)] out ActionInfo? info)
    {
        info = null;
        return name is not null && ByName.TryGetValue(name, out info);
    }

    /// <summary>The action opens a session: of a task, of its reviewer or of the coordinator.</summary>
    public static bool Opens(string? name) => name is OpenSession or OpenOrchestrator or OpenReviewer;

    /// <summary>
    /// A remote action of the whole computer: its project only names the computer and need not be set up, and the fields of
    /// the request go in the <c>value</c> of the command.
    /// </summary>
    public static bool OfComputer(string? name) => name is Groups or AllowLimit;

    /// <summary>The action is known and a remote user may send it.</summary>
    public static bool IsRemote(string? name) => TryGet(name, out var info) && info.RemoteOk;
}
