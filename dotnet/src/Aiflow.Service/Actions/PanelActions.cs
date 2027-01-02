using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;
using Aiflow.Queue.Dispatch;
using Aiflow.Queue.Review;
using Aiflow.Server.Modes;
using Aiflow.Service.Node;
using Aiflow.Tools;
using Aiflow.Tools.Sessions;
using Aiflow.View;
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

    // the actions of a user of the server
    private readonly bool _remote;

    private PanelActions(PanelContext context, bool remote = false) => (_c, _remote) = (context, remote);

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
            ["undo"] = (s, b, _) => a.Undo(s!, b),
            ["rerun_ci"] = (s, b, _) => a.RerunCi(s!, b),
            [ActionRegistry.RunWorkflow] = (s, b, _) => a.RunWorkflow(s!, b),
            ["rerun_script"] = (s, b, _) => a.RerunScript(s!, b),
            ["serve_ready"] = (s, b, _) => ServeReady(s!, b),
            ["cancel"] = (s, b, o) => a.Cancel(s!, b, o),
            ["cancel_preview"] = (s, b, _) => CancelPreview(s!, b),
            ["hold"] = (s, b, o) => a.Hold(s!, b, o),
            ["unhold"] = (s, b, o) => a.Hold(s!, b, o),
            ["auto_approve"] = (s, b, o) => a.AutoApprove(s!, b, o),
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
            ["open_file"] = (_, b, _) => a.OpenFile(b),
            ["set_lang"] = (_, b, _) => a.SetLang(b),
            ["forget"] = (s, _, _) => a.Forget(s!),
            ["probe_project"] = (_, b, _) => a.ProbeProject(b),
            ["add_project"] = (_, b, _) => a.AddProject(b),
            ["open_session"] = (s, b, _) => a.OpenSession(s!, b),
            ["open_orchestrator"] = (s, b, _) => JsonRead.Truthy(b["home"]) ? a.OpenHomeCoordinator(b) : a.OpenOrchestrator(s!, b),
            ["home_trusted"] = (_, _, _) => (200, new JsonObject { ["trusted"] = HomeTrusted() }),
            ["open_reviewer"] = (s, b, _) => a.OpenReviewer(s!, b),
            [ActionRegistry.GetTaskReview] = (s, b, _) => a.GetTaskReview(s!, b),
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
            ["set_remote_chats"] = (_, b, _) => machine.SetRemoteChats(b),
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
        new AppPluginActions(context).AddTo(handlers);
        a.AddSessionHandlers(handlers);
        var remote = new PanelActions(context, remote: true);
        AddRemoteChats(handlers, remote);
        AddRemoteMachine(handlers, ActionRegistry.Groups, remote.ProjectGroupsAction);
        AddRemoteMachine(handlers, ActionRegistry.AllowLimit, machine.AllowLimit);
        return handlers;
    }

    // an action of the whole computer: a command of the server has the fields of the local request in its value
    private static void AddRemoteMachine(Dictionary<string, ActionHandler> handlers, string name, Func<JsonObject, (int, JsonObject)> remote)
    {
        var local = handlers[name];
        handlers[name] = (s, b, o) => ActionTexts.RemoteUser(o) is null ? local(s, b, o) : remote(MachineRequest(b));
    }

    private static JsonObject MachineRequest(JsonObject body)
    {
        var request = new JsonObject();
        foreach (var (key, value) in body["value"] as JsonObject ?? [])
        {
            request[key] = value?.DeepClone();
        }

        request["action"] = body["action"]?.DeepClone();
        request["project"] = body["project"]?.DeepClone();
        return request;
    }

    // the chat actions of a user of the server go to `remote`, which knows the project of a session and opens no terminal
    private static void AddRemoteChats(Dictionary<string, ActionHandler> handlers, PanelActions remote)
    {
        var chats = new Dictionary<string, ActionHandler>(StringComparer.Ordinal)
        {
            [ActionRegistry.OpenSession] = (s, b, _) => remote.OpenSession(s!, ChatRequest(b)),
            [ActionRegistry.OpenOrchestrator] = (s, b, _) => remote.OpenOrchestrator(s!, ChatRequest(b)),
            [ActionRegistry.OpenReviewer] = (s, b, _) => remote.OpenReviewer(s!, ChatRequest(b)),
        };
        remote.AddSessionHandlers(chats);
        foreach (var (name, chat) in chats)
        {
            var local = handlers[name];
            handlers[name] = (s, b, o) =>
                ActionTexts.RemoteUser(o) is null ? local(s, b, o)
                : GlobalSettings.Read().RemoteChats ? chat(s, b, o)
                : Error(403, "chats_off");
        }
    }

    // a command of the server has `sid` and `fresh` in its value; these two and nothing else go where the actions read them
    private static JsonObject ChatRequest(JsonObject body)
    {
        var value = body["value"] as JsonObject;
        return new JsonObject
        {
            ["action"] = body["action"]?.DeepClone(),
            ["project"] = body["project"]?.DeepClone(),
            ["id"] = body["id"]?.DeepClone(),
            ["sid"] = value?["sid"]?.DeepClone(),
            ["fresh"] = value?["fresh"]?.DeepClone(),
            ["target"] = "panel",
        };
    }

    /// <summary>The project is hurried, the panel feed is poked, the answer is <c>{ok}</c>.</summary>
    private (int, JsonObject) Done(Store store)
    {
        _c.Host?.Feed.Changed();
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

    /// <summary>
    /// Returns normalized code review rounds, GitHub PR threads, active phase, and plan-review findings for a task.
    /// Reads cached disk artifacts by default; refreshes from GitHub only when <c>value.refresh</c> is <c>true</c>.
    /// </summary>
    private (int, JsonObject) GetTaskReview(Store store, JsonObject body)
    {
        var tid = Id(body);
        if (tid is null || store.Task(tid) is not { } task)
        {
            return Unknown();
        }

        var refresh = (body["value"] is JsonObject val && JsonRead.Truthy(val["refresh"]))
            || JsonRead.Truthy(body["refresh"]);
        string? refreshError = null;
        if (refresh && JsonRead.Int(task["pr"]) is { } pr)
        {
            try
            {
                var gh = ProcessRunner.Which("gh");
                if (string.IsNullOrEmpty(gh))
                {
                    refreshError = L("нужен gh", "gh is needed");
                }
                else
                {
                    var cfg = store.Config();
                    var identity = JsonRead.AsString(cfg["review_identity"]) ?? "self";
                    var token = identity == "bot" ? ReviewRound.ReadBotToken() : null;
                    var runner = new ReviewRunner(gh, "opencode", token, store.Root);
                    ReviewSnapshot.Refresh(runner, store, tid, pr, clock: _c.Clock);
                }
            }
            catch (Exception e)
            {
                refreshError = e.Message;
            }
        }

        var repoUrl = RepoUrls.Known(store.Root) ?? string.Empty;
        var payload = ReviewView.Build(store, tid, repoUrl, _c.Clock);
        if (refreshError is not null)
        {
            payload["refresh_error"] = refreshError;
        }

        return (200, payload);
    }

    private static bool HomeTrusted()
    {
        var home = AiflowPaths.Home();
        var defaults = Store.Defaults(home);
        var global = GlobalSettings.ReadConfig(home);
        var tool = JsonRead.Truthy(defaults["coordinator_tool"])
            ? JsonRead.Str(defaults["coordinator_tool"]).Trim()
            : CliRegistry.ResolveDefaultTool(global, global[GlobalSettings.ToolsKey] as JsonObject, forReviewer: false);
        return !PluginHolderCli.CheckLaunch(tool, home).Untrusted;
    }
}
