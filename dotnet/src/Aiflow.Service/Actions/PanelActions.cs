using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Queue.Dispatch;
using Aiflow.Server.Modes;
using Aiflow.Service.Node;
using Aiflow.Tools;
using static Aiflow.Core.Lang;
using static Aiflow.Service.Actions.ActionReplies;

namespace Aiflow.Service.Actions;

/// <summary>
/// The handlers of the panel actions: every action of <see cref="ActionRegistry"/>; <c>node_join</c> and
/// <c>node_leave</c> call the node client (<see cref="NodeCli"/>). <see cref="LocalActions"/> finds and checks the
/// project first; a handler gets the store (null for an action that needs none), the request and its origin.
/// </summary>
public sealed partial class PanelActions
{
    private readonly PanelContext _c;

    private PanelActions(PanelContext context) => _c = context;

    /// <summary>The handlers by action name.</summary>
    public static IReadOnlyDictionary<string, ActionHandler> Handlers(PanelContext context)
    {
        var a = new PanelActions(context);
        var updates = new UpdateActions(context);
        var node = new NodeActions(context);
        var machine = new MachineSettingsActions(context);
        var project = new ProjectSettingsActions(context, updates);
        var handlers = new Dictionary<string, ActionHandler>(StringComparer.Ordinal)
        {
            ["tick"] = a.Tick,
            ["pause"] = (s, b, o) => a.Pause(s!, o),
            ["resume"] = (s, _, _) => a.Command(s!, new JsonObject { ["cmd"] = "resume" }),
            ["accept_red"] = (s, _, _) => a.RedBase(s!, "accept_red"),
            ["fix_base"] = (s, _, _) => a.RedBase(s!, "fix_base"),
            ["retry"] = (s, b, _) => a.Retry(s!, b),
            ["approve"] = (s, b, _) => a.Approve(s!, b),
            ["undo"] = (s, b, _) => Undo(s!, b),
            ["rerun_ci"] = (s, b, _) => a.RerunCi(s!, b),
            ["rerun_script"] = (s, b, _) => a.RerunScript(s!, b),
            ["serve_ready"] = (s, b, _) => ServeReady(s!, b),
            ["cancel"] = (s, b, o) => a.Cancel(s!, b, o),
            ["cancel_preview"] = (s, b, _) => CancelPreview(s!, b),
            ["hold"] = (s, b, o) => a.Hold(s!, b, o),
            ["unhold"] = (s, b, o) => a.Hold(s!, b, o),
            ["amend"] = (s, b, o) => a.Amend(s!, b, o),
            ["after"] = (s, b, _) => a.After(s!, b),
            ["set_description"] = (s, b, o) => ProjectSettingsActions.SetDescription(s!, b, o),
            ["set_explorer"] = (s, b, o) => ProjectSettingsActions.SetExplorer(s!, b, o),
            ["set_reviewer_model"] = (s, b, o) => project.SetReviewerModel(s!, b, o),
            ["set_coordinator_model"] = (s, b, o) => ProjectSettingsActions.SetCoordinatorModel(s!, b, o),
            ["enqueue"] = (s, b, o) => a.Enqueue(s!, b, o),
            ["get_settings"] = (s, b, o) => project.GetSettings(s!, b, o),
            ["get_project_config"] = (s, b, o) => a.GetProjectConfig(s!, b, o),
            ["set_project_config"] = (s, b, o) => a.SetProjectConfig(s!, b, o),
            ["get_default_config"] = (_, b, _) => a.GetDefaultConfig(b),
            ["set_default_config"] = (_, b, _) => a.SetDefaultConfig(b),
            ["set_ui_port"] = (_, b, _) => a.SetUiPort(b),
            ["set_tick_seconds"] = (_, b, _) => a.SetTickSeconds(b),
            ["get_version"] = (_, _, o) => (200, new JsonObject { ["version"] = updates.Version(o) }),
            ["open_url"] = (_, b, _) => a.OpenUrl(b),
            ["open_folder"] = (s, _, _) => a.OpenFolder(s!),
            ["open_attached_folder"] = (s, b, _) => a.OpenAttachedFolder(s!, b),
            ["set_lang"] = (_, b, _) => a.SetLang(b),
            ["forget"] = (s, _, _) => a.Forget(s!),
            ["probe_project"] = (_, b, _) => a.ProbeProject(b),
            ["add_project"] = (_, b, _) => a.AddProject(b),
            ["open_session"] = (s, b, _) => a.OpenSession(s!, b),
            ["open_orchestrator"] = (s, b, _) => JsonRead.Truthy(b["home"]) ? a.OpenHomeCoordinator(b) : a.OpenOrchestrator(s!, b),
            ["home_trusted"] = (_, _, _) => (200, new JsonObject { ["trusted"] = ClaudeTrust.Accepted(AiflowPaths.Home()) }),
            ["open_reviewer"] = (s, b, _) => a.OpenReviewer(s!, b),
            ["allow_paths"] = (s, b, _) => a.AllowPaths(s!, b),
            ["add_files"] = (s, b, _) => a.AddFiles(s!, b),
            ["set_test_command"] = (s, b, o) => project.SetTestCommand(s!, b, o),
            ["check_update"] = (_, _, _) => updates.CheckUpdate(),
            ["update_app"] = (_, _, o) => updates.UpdateApp(o),
            ["update_plugin"] = (_, b, o) => updates.UpdatePlugin(b, o),
            ["install_plugin"] = (_, b, o) => updates.InstallPlugin(b, o),
            ["node_join"] = (_, b, _) => node.NodeJoin(b),
            ["node_leave"] = (_, _, _) => NodeActions.NodeLeave(),
            ["set_session_open"] = (_, b, _) => MachineSettingsActions.SetGlobal(GlobalSettings.SessionOpen, b),
            ["set_console_keep_tabs"] = (_, b, _) => MachineSettingsActions.SetGlobal(GlobalSettings.ConsoleKeepTabs, b),
            ["set_console_close_finished"] = (_, b, _) => MachineSettingsActions.SetGlobal(GlobalSettings.ConsoleCloseFinished, b),
            ["set_limits_warn_percent"] = (_, b, _) => MachineSettingsActions.SetGlobal(GlobalSettings.LimitsWarnPercent, b),
            ["set_limits_pace_notify"] = (_, b, _) => MachineSettingsActions.SetGlobal(GlobalSettings.LimitsPaceNotify, b),
            ["set_limits_on_exhausted"] = (_, b, _) => MachineSettingsActions.SetGlobal(GlobalSettings.LimitsOnExhausted, b),
            ["set_claude_usage_poll"] = (_, b, _) => MachineSettingsActions.SetGlobal(GlobalSettings.ClaudeUsagePoll, b),
            ["set_update_channel"] = (_, b, _) => MachineSettingsActions.SetGlobal(GlobalSettings.UpdateChannel, b),
            ["set_opencode_key"] = (_, b, _) => machine.SetOpencodeKey(b),
            ["set_limits_approval"] = (_, b, _) => MachineSettingsActions.SetLimitsApproval(b),
            ["allow_limit"] = (_, b, _) => machine.AllowLimit(b),
            ["refresh_limits"] = (_, _, _) => machine.RefreshLimits(),
            ["get_machine_settings"] = (_, _, _) => (200, MachineSettingsActions.MachineSettings(new JsonObject())),
            ["goal_rounds"] = (s, b, _) => a.GoalRounds(s!, b),
            ["project_groups"] = (_, b, _) => a.ProjectGroupsAction(b),
        };
        a.AddToolHandlers(handlers);
        a.AddSessionHandlers(handlers);
        return handlers;
    }

    /// <summary>The project is hurried, the answer is <c>{ok}</c>.</summary>
    private (int, JsonObject) Done(Store store)
    {
        _c.Hurry(store);
        return Ok();
    }

    private (int, JsonObject) Command(Store store, JsonObject cmd)
    {
        store.Command(cmd);
        return Done(store);
    }

    private (int, JsonObject) OpenUrl(JsonObject body) =>
        _c.Opener.OpenUrl(Value(body)) ? Ok() : Error(400, L("ссылку не открыть", "cannot open the link"));

    /// <summary>
    /// <c>{ready}</c>: the process <c>name</c> of <c>aiflow serve</c> of the task answers on its port. The port is the
    /// one of <c>serve.json</c>, never of the request. The panel asks once a second while the preview waits: no change
    /// of the queue and no pass.
    /// </summary>
    private static (int, JsonObject) ServeReady(Store store, JsonObject body)
    {
        var tid = Id(body);
        if (tid is null || store.Task(tid) is null)
        {
            return Unknown();
        }

        var ready = ServeFile.Entries(store, tid)[JsonRead.Str(body["name"])] is JsonObject entry && ServeFile.Alive(entry)
            && JsonRead.Int(entry["port"]) is > 0 and <= 65535 and var port && ServeProcesses.PortOpen((int)port);
        return (200, new JsonObject { ["ready"] = ready });
    }

    // the language of the interface: one for the whole service, not per project
    private (int, JsonObject) SetLang(JsonObject body)
    {
        _c.SetLang(Value(body));
        return Ok(new JsonObject { ["lang"] = Lang.Current });
    }

    /// <summary>The task is there and not finished.</summary>
    private static bool Open(Store store, string tid) =>
        store.Task(tid) is { } t && !TaskStates.Terminal.Contains(JsonRead.AsString(t["state"]) ?? string.Empty);
}
