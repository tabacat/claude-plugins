using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;
using Aiflow.Queue;
using Aiflow.Queue.Prompts;
using Aiflow.Server.Modes;
using Aiflow.Service.Desktop;
using Aiflow.Service.Node;
using Aiflow.Tools;
using Aiflow.Tools.Sessions;
using Aiflow.View;
using static Aiflow.Core.Lang;

namespace Aiflow.Service.Actions;

/// <summary>
/// The handlers of the panel actions (the methods of <c>Actions</c> of <c>aiflow_actions.py</c>): every action of
/// <see cref="ActionRegistry"/>; <c>node_join</c> and <c>node_leave</c> call the node client (<see cref="NodeCli"/>).
/// <see cref="LocalActions"/> finds and checks the project first; a handler gets the store (null for an action that
/// needs none), the request and its origin.
/// </summary>
public sealed partial class PanelActions
{
    private static readonly string[] Alive = ["working", "done", "blocked"];

    private readonly PanelContext _c;

    private PanelActions(PanelContext context) => _c = context;

    /// <summary>The handlers by action name.</summary>
    public static IReadOnlyDictionary<string, ActionHandler> Handlers(PanelContext context)
    {
        var a = new PanelActions(context);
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
            ["cancel"] = (s, b, o) => a.Cancel(s!, b, o),
            ["cancel_preview"] = (s, b, _) => CancelPreview(s!, b),
            ["hold"] = (s, b, o) => a.Hold(s!, b, o),
            ["unhold"] = (s, b, o) => a.Hold(s!, b, o),
            ["amend"] = (s, b, o) => a.Amend(s!, b, o),
            ["after"] = (s, b, _) => a.After(s!, b),
            ["set_description"] = (s, b, o) => SetDescription(s!, b, o),
            ["set_explorer"] = (s, b, o) => SetExplorer(s!, b, o),
            ["set_reviewer_model"] = (s, b, o) => a.SetReviewerModel(s!, b, o),
            ["set_coordinator_model"] = (s, b, o) => SetCoordinatorModel(s!, b, o),
            ["enqueue"] = (s, b, o) => a.Enqueue(s!, b, o),
            ["get_settings"] = (s, b, o) => a.GetSettings(s!, b, o),
            ["get_project_config"] = (s, b, o) => a.GetProjectConfig(s!, b, o),
            ["set_project_config"] = (s, b, o) => a.SetProjectConfig(s!, b, o),
            ["get_default_config"] = (_, b, _) => a.GetDefaultConfig(b),
            ["set_default_config"] = (_, b, _) => a.SetDefaultConfig(b),
            ["set_ui_port"] = (_, b, _) => a.SetUiPort(b),
            ["set_tick_seconds"] = (_, b, _) => a.SetTickSeconds(b),
            ["get_version"] = (_, _, o) => (200, new JsonObject { ["version"] = a.Version(o) }),
            ["open_url"] = (_, b, _) => a.OpenUrl(b),
            ["open_folder"] = (s, _, _) => a.OpenFolder(s!),
            ["open_attached_folder"] = (s, b, _) => a.OpenAttachedFolder(s!, b),
            ["set_lang"] = (_, b, _) => a.SetLang(b),
            ["forget"] = (s, _, _) => a.Forget(s!),
            ["probe_project"] = (_, b, _) => a.ProbeProject(b),
            ["add_project"] = (_, b, _) => a.AddProject(b),
            ["open_session"] = (s, b, _) => a.OpenSession(s!, b),
            ["open_orchestrator"] = (s, b, _) => Py.Truthy(b["home"]) ? a.OpenHomeCoordinator(b) : a.OpenOrchestrator(s!, b),
            ["home_trusted"] = (_, _, _) => (200, new JsonObject { ["trusted"] = ClaudeTrust.Accepted(AiflowPaths.Home()) }),
            ["open_reviewer"] = (s, b, _) => a.OpenReviewer(s!, b),
            ["allow_paths"] = (s, b, _) => a.AllowPaths(s!, b),
            ["add_files"] = (s, b, _) => a.AddFiles(s!, b),
            ["set_test_command"] = (s, b, o) => a.SetTestCommand(s!, b, o),
            ["check_update"] = (_, _, _) => a.CheckUpdate(),
            ["update_app"] = (_, _, o) => a.UpdateApp(o),
            ["update_plugin"] = (_, b, o) => a.UpdatePlugin(b, o),
            ["install_plugin"] = (_, b, o) => a.InstallPlugin(b, o),
            ["node_join"] = (_, b, _) => a.NodeJoin(b),
            ["node_leave"] = (_, _, _) => NodeLeave(),
            ["set_session_open"] = (_, b, _) => SetGlobal(GlobalSettings.SessionOpen, b),
            ["set_console_keep_tabs"] = (_, b, _) => SetGlobal(GlobalSettings.ConsoleKeepTabs, b),
            ["set_limits_warn_percent"] = (_, b, _) => SetGlobal(GlobalSettings.LimitsWarnPercent, b),
            ["set_limits_pace_notify"] = (_, b, _) => SetGlobal(GlobalSettings.LimitsPaceNotify, b),
            ["set_limits_on_exhausted"] = (_, b, _) => SetGlobal(GlobalSettings.LimitsOnExhausted, b),
            ["set_claude_usage_poll"] = (_, b, _) => SetGlobal(GlobalSettings.ClaudeUsagePoll, b),
            ["set_update_channel"] = (_, b, _) => SetGlobal(GlobalSettings.UpdateChannel, b),
            ["set_opencode_key"] = (_, b, _) => a.SetOpencodeKey(b),
            ["refresh_limits"] = (_, _, _) => a.RefreshLimits(),
            ["get_machine_settings"] = (_, _, _) => (200, MachineSettings(new JsonObject())),
            ["goal_rounds"] = (s, b, _) => a.GoalRounds(s!, b),
            ["project_groups"] = (_, b, _) => a.ProjectGroupsAction(b),
        };
        a.AddToolHandlers(handlers);
        a.AddSessionHandlers(handlers);
        return handlers;
    }

    /// <summary>
    /// <c>project_groups</c> <c>{op, ...}</c>: the groups of projects of the machine (<see cref="ProjectGroups"/>);
    /// → <c>{ok, project_groups}</c> with the groups of the projects this panel serves. A bad request is 400, nothing written.
    /// </summary>
    private (int, JsonObject) ProjectGroupsAction(JsonObject body)
    {
        bool Known(string key) => _c.Projects.TryGetStore(key, out _);
        var result = GlobalSettings.ChangeGroups(groups => ProjectGroups.Apply(groups, body, Known));
        return result.Groups is { } list
            ? Ok(new JsonObject { ["project_groups"] = ProjectGroups.ToJson(ProjectGroups.Visible(list, Known)) })
            : Error(400, result.Error ?? string.Empty);
    }

    /// <summary>A setting of the whole machine (<see cref="GlobalSettings"/>) from <c>value</c>; 400 on a bad value.</summary>
    private static (int, JsonObject) SetGlobal(string key, JsonObject body) =>
        GlobalSettings.Set(key, body["value"]) is { } error ? Error(400, error) : Ok(new JsonObject { [key] = body["value"]?.DeepClone() });

    /// <summary>
    /// <c>set_opencode_key</c>: stores the opencode Go key in its own file (an empty string deletes it) and fetches the
    /// usage at once. The key is never echoed.
    /// </summary>
    private (int, JsonObject) SetOpencodeKey(JsonObject body)
    {
        if (body["value"] is not JsonValue v || !v.TryGetValue<string>(out var key))
        {
            return Error(400, L("ключ opencode: нужна строка", "opencode key: a string is needed"));
        }

        if (key.Trim().Any(char.IsWhiteSpace) || key.Trim().Length > 4096)
        {
            return Error(400, L("ключ opencode: одна строка без пробелов", "opencode key: one line without spaces"));
        }

        try
        {
            GlobalSettings.WriteKey(key);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return Error(500, L("ключ opencode не сохранён", "the opencode key was not saved"));
        }

        _c.Host?.Limits.KeyChanged();
        return Ok(new JsonObject { ["opencode_key_set"] = GlobalSettings.KeySet() });
    }

    /// <summary><c>refresh_limits</c>: the limits again now; only the service panel has them.</summary>
    private (int, JsonObject) RefreshLimits() =>
        _c.Host is { } host
            ? Ok(new JsonObject { ["limits"] = host.Limits.Refresh() })
            : Error(400, L("лимиты есть только в панели службы", "the limits are only in the service panel"));

    /// <summary><c>node_join</c>: <c>aiflow node join</c> from the panel. One node per machine: no project.</summary>
    private (int, JsonObject) NodeJoin(JsonObject body)
    {
        var name = OneLine(Py.Truthy(body["name"]) ? Py.Str(body["name"]) : string.Empty, int.MaxValue);
        var r = NodeCli.Enroll(Value(body).Trim(), name.Length > 0 ? name : null, fresh: false, _c.Clock);
        return r.Code != 0
            ? Error(400, r.Message)
            : (200, new JsonObject { ["ok"] = true, ["status"] = r.Status, ["origin"] = r.Origin, ["fingerprint"] = r.Fingerprint });
    }

    /// <summary><c>node_leave</c>: the key and the settings of the node are removed.</summary>
    private static (int, JsonObject) NodeLeave()
    {
        NodeCli.Leave(quiet: true);
        return Ok();
    }

    private static (int, JsonObject) Ok(JsonObject? extra = null)
    {
        var output = new JsonObject { ["ok"] = true };
        foreach (var (k, v) in extra ?? [])
        {
            output[k] = v?.DeepClone();
        }

        return (200, output);
    }

    private static (int, JsonObject) Error(int status, string message) => (status, new JsonObject { ["error"] = message });

    /// <summary><c>_unknown</c>.</summary>
    private static (int, JsonObject) Unknown() => Error(400, L("неизвестное действие", "unknown action"));

    private static string? Id(JsonObject body) => Py.Truthy(body["id"]) ? Py.Str(body["id"]) : null;

    private static string Value(JsonObject body) => Py.Truthy(body["value"]) ? Py.Str(body["value"]) : string.Empty;

    /// <summary><c>" ".join(text.split())</c>, cut to <paramref name="max"/>.</summary>
    private static string OneLine(string text, int max)
    {
        var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length > max ? line[..max] : line;
    }

    /// <summary><c>_done</c>: the project is hurried, the answer is <c>{ok}</c>.</summary>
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

    private (int, JsonObject) Tick(Store? store, JsonObject body, string origin)
    {
        // the command was written by aiflow in a terminal: this project at once
        var key = Py.Truthy(body["project"]) ? Py.Str(body["project"]) : string.Empty;
        if (_c.Service && (store is not null || _c.Projects.TryGetStore(key, out store)))
        {
            _c.Hurry(store);
        }
        else
        {
            _c.Wake();
        }

        return Ok();
    }

    private (int, JsonObject) OpenUrl(JsonObject body) =>
        _c.Opener.OpenUrl(Value(body)) ? Ok() : Error(400, L("ссылку не открыть", "cannot open the link"));

    // only the root of the project from the registry: no path is taken from the request
    private (int, JsonObject) OpenFolder(Store store) =>
        _c.Opener.OpenFolder(store.Root) ? Ok() : Error(400, L("папку проекта не открыть", "cannot open the project folder"));

    /// <summary>
    /// <c>open_attached_folder</c> <c>{value: path}</c>: opens a folder attached to the project. Only a path from the
    /// project's <c>folders</c> is opened, and only when it is on disk.
    /// </summary>
    private (int, JsonObject) OpenAttachedFolder(Store store, JsonObject body)
    {
        if (AttachedFolders.Find(store.Config(), Value(body)) is not { } folder)
        {
            return Error(400, L("папка не подключена к проекту", "the folder is not attached to the project"));
        }

        if (!Directory.Exists(folder.Path))
        {
            return Error(400, L("папки нет на диске", "the folder is not on disk"));
        }

        return _c.Opener.OpenFolder(folder.Path) ? Ok() : Error(400, L("папку не открыть", "cannot open the folder"));
    }

    // the language of the interface: one for the whole service, not per project
    private (int, JsonObject) SetLang(JsonObject body)
    {
        _c.SetLang(Value(body));
        return Ok(new JsonObject { ["lang"] = Lang.Current });
    }

    private (int, JsonObject) Forget(Store store)
    {
        if (!_c.Service)
        {
            return Error(400, L("проекты убираются только из общей панели службы", "projects are removed only from the service panel"));
        }

        _c.Forget(store.Root);
        return Ok();
    }

    // a root that the panel already serves
    private bool Registered(string root) => _c.Projects.TryGetStore(PanelLinks.ProjectKey(root), out _);

    /// <summary><c>probe_project</c>: what the "Add project" dialog knows about a folder (see <see cref="ProjectSetup.Probe"/>).</summary>
    // git of the probe is the real one: it only reads the repository, and the seam of the programs stands for the model lists in tests.
    private (int, JsonObject) ProbeProject(JsonObject body) => (200, ProjectSetup.Probe(Value(body), ProcessRunner.Default, Registered));

    /// <summary>
    /// <c>add_project</c>: the folder of a git repository joins the service. A repository without aiflow gets the steps of
    /// <c>aiflow init</c> with the chosen base branch and concurrency; one with aiflow gets only what differs. The registry
    /// takes the project only after the setup went through.
    /// </summary>
    private (int, JsonObject) AddProject(JsonObject body)
    {
        if (_c.Register is not { } register)
        {
            return Error(400, L("проекты добавляются только в общей панели службы", "projects are added only in the service panel"));
        }

        var form = PyJson.Parse(Value(body)) as JsonObject
            ?? throw new ArgumentException(L("нет данных проекта", "no project data"));
        var probe = ProjectSetup.Probe(Py.Str(Py.Or(form["path"], string.Empty)), ProcessRunner.Default, Registered);
        if (probe["exists"]?.GetValue<bool>() != true)
        {
            return Error(400, L("папка не найдена", "the folder is not found"));
        }

        if (probe["git"]?.GetValue<bool>() != true)
        {
            return Error(400, L("в папке нет git-репозитория — выберите корень репозитория или выполните git init",
                "the folder has no git repository: choose the root of the repository or run git init"));
        }

        if (probe["registered"]?.GetValue<bool>() == true)
        {
            return Error(400, L("проект уже есть в службе", "the project is already in the service"));
        }

        var root = Py.Str(probe["path"]);
        var baseBranch = OneLine(Py.Str(Py.Or(form["base"], string.Empty)), 200);
        if (baseBranch.Length == 0 || baseBranch.Contains(' ', StringComparison.Ordinal))
        {
            return Error(400, L("укажите базовую ветку", "choose the base branch"));
        }

        if (!int.TryParse(Py.Str(Py.Or(form["concurrency"], "1")), System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out var concurrency) || concurrency is < 1 or > 16)
        {
            return Error(400, L("число сессий — от 1 до 16", "the number of sessions is 1 to 16"));
        }

        var store = new Store(root, _c.Clock);
        if (store.Initialized)
        {
            var cfg = store.Config();
            if (Py.Str(cfg["base_branch"]) != baseBranch)
            {
                store.SetConfig("base_branch", baseBranch);
            }

            if (Py.Str(cfg["concurrency"]) != concurrency.ToString(System.Globalization.CultureInfo.InvariantCulture))
            {
                store.SetConfig("concurrency", concurrency);
            }
        }
        else
        {
            var seams = _c.Seams;
            var command = seams.Executable is { Length: > 0 } exe ? new[] { exe } : null;
            // the panel has no console for the lines of aiflow init: a step that did not go through (the GitHub labels) or
            // that was left for the user (launch.json with comments) is the error of the dialog, and the project is not added
            var failed = new List<string>();
            ProjectSetup.Init(root, store, new SetupTools(seams.Run, command, seams.Which, seams.Gh), baseBranch, concurrency,
                failed, failed);
            if (failed.Count > 0)
            {
                // the config written by this call goes away: the repository stays "not set up", so the next "Add" runs
                // the whole setup again (the other steps are idempotent) instead of registering it half done
                File.Delete(Path.Combine(store.Runs, "config.json"));
                return Error(400, string.Join("\n", failed));
            }
        }

        register(root);
        _c.Wake();
        return Ok(new JsonObject { ["key"] = PanelLinks.ProjectKey(root) });
    }

    private (int, JsonObject) Pause(Store store, string origin) =>
        Command(store, new JsonObject { ["cmd"] = "pause", ["reason"] = ActionTexts.By(origin) });

    /// <summary>
    /// <c>accept_red</c>: review and merge go on while the base branch is red (another task fixes it); <c>fix_base</c>:
    /// a task that fixes the base branch (with <c>base_fix: "ask"</c> the queue does not add it itself).
    /// </summary>
    private (int, JsonObject) RedBase(Store store, string cmd)
    {
        if ((store.Queue()["pauses"] as JsonObject)?.ContainsKey("integration_red") != true)
        {
            return Error(409, L("базовая ветка не держит ревью и мерж", "the base branch does not hold review and merge"));
        }

        return Command(store, new JsonObject { ["cmd"] = cmd });
    }

    private (int, JsonObject) Retry(Store store, JsonObject body)
    {
        var tid = Id(body);
        return tid is null ? Unknown() : Ok(new JsonObject { ["undo"] = store.Command(new JsonObject { ["cmd"] = "retry", ["id"] = tid }) });
    }

    private (int, JsonObject) Approve(Store store, JsonObject body)
    {
        var tid = Id(body);
        if (tid is null)
        {
            return Unknown();
        }

        var gh = _c.Seams.Gh(store.Root);
        if (Py.Truthy(body["later"]))
        {
            // the button of a notification: a queue pass approves, until then it can be taken back (undo)
            PlanApproval.ApprovePlan(store, tid, gh, checkOnly: true); // a refusal with its reason at once
            return Ok(new JsonObject { ["undo"] = store.Command(new JsonObject { ["cmd"] = "approve", ["id"] = tid }) });
        }

        PlanApproval.ApprovePlan(store, tid, gh); // open questions of the planner: refused with their list
        // The label is set; the queue pass that sees it comes seconds later. Mark the plan approved now, as the pass does
        // (AdvPlanReview takes the label or this mark), so the panel does not wait for the pass.
        // Under the lock of the queue pass: a pass keeps its own copy of the tasks and saves it at the end, it would
        // erase the mark. When the pass runs long, the mark is skipped: the label is set, the next pass approves.
        var tickLock = new FileLock(Path.Combine(store.Runs, "tick.lock"), staleMinutes: 15, _c.Clock);
        if (tickLock.Acquire(20))
        {
            try
            {
                if (store.Task(tid) is { } task && Py.AsString(task["state"]) == "plan_review")
                {
                    task["plan_approved"] = true;
                    store.SaveTask(task);
                }
            }
            finally
            {
                tickLock.Release();
            }
        }

        return Done(store);
    }

    private static (int, JsonObject) Undo(Store store, JsonObject body)
    {
        var gone = store.DropCommand(Value(body));
        return gone is null
            ? Error(409, L("очередь уже выполнила действие — отменять нечего", "the queue has already done it, there is nothing to cancel"))
            : Ok(new JsonObject { ["cmd"] = gone["cmd"]?.DeepClone() });
    }

    private (int, JsonObject) OpenSession(Store store, JsonObject body)
    {
        var tid = Id(body);
        if (tid is null)
        {
            return Unknown();
        }

        var t = store.Task(tid);
        var want = Py.Truthy(body["sid"]) ? Py.Str(body["sid"]) : null;
        string? cwd = null;
        JsonObject moved = [];
        string sid;
        string? conversation;
        if (want is not null)
        {
            // a session of a step: it must belong to the task; a live one opens with attach, a stopped one with resume
            var entry = ((string[])["planner", "worker"])
                .SelectMany(r => ((t?["sessions"] as JsonObject)?[r] as JsonArray)?.OfType<JsonObject>() ?? [])
                .FirstOrDefault(e => Py.AsString(e["id"]) == want);
            if (t is null || entry is null)
            {
                return Error(400, L("такой сессии у задачи нет", "the task has no such session"));
            }

            IReadOnlyDictionary<string, JsonObject> agents;
            try
            {
                agents = SessionClis.Of(_c.Seams.Claude(store.Root), store.Root).Sessions();
            }
            catch (AiflowError)
            {
                agents = new Dictionary<string, JsonObject>();
            }

            bool IsAlive(JsonObject e) => // failed, stopped, unknown: not alive
                agents.TryGetValue(Py.Str(e["id"]), out var a) && Alive.Contains(Py.AsString(a["state"]));

            if (!IsAlive(entry))
            {
                // the conversation of a stopped session went on in a new one (the queue woke it): the new one opens. The
                // page may not know the new one yet and send the id of the old one
                var last = SessionTabs.ContinuedBy(t, want) ?? entry;
                if (!ReferenceEquals(last, entry))
                {
                    entry = last;
                    moved["moved"] = Py.Str(last["id"]);
                }
            }

            sid = Py.Str(entry["id"]);
            if (HostedSessions.ToolOf(sid) is not null)
            {
                return OpenHostedSession(store, body, tid, t, sid, moved); // aiflow hosts it: no resume of Claude Code
            }

            conversation = SessionTabs.ResumeId(t, sid);
            if (conversation is null && !IsAlive(entry))
            {
                conversation = Py.Truthy(entry["session_id"]) ? Py.Str(entry["session_id"]) : null;
                if (conversation is null)
                {
                    return Error(400, L("сессию нельзя открыть", "the session cannot be opened"));
                }

                cwd = SessionTabs.SessionDir(store.Root, t, entry);
            }
        }
        else
        {
            var last = t is null ? null : SessionTabs.TaskSession(t);
            if (t is not null && last is null && InPanel(body))
            {
                // the tab waits for the session: the page calls again once the state shows one. The first session of a
                // task is the planner's: when its CLI runs in the holder the tab is an empty chat already
                return Ok(NextInHolder(store, t, "planner")
                    ? new JsonObject { ["kind"] = "chat", ["sid"] = null, ["task"] = tid, ["role"] = "planner" }
                    : new JsonObject { ["terminal"] = null, ["kind"] = "none" });
            }

            if (t is null || last is null)
            {
                return Error(400, L("у задачи ещё нет сессии", "the task has no session yet"));
            }

            sid = last;
            conversation = SessionTabs.ResumeId(t, sid);
        }

        if (HostedSessions.ToolOf(sid) is not null)
        {
            return OpenHostedSession(store, body, tid, t!, sid, moved); // a sid comes only from a task
        }

        if (InPanel(body))
        {
            // the same choice of the session as for an external terminal, in a terminal of the panel
            var resume = conversation is not null;
            var kind = resume ? "resume" : "attach";
            var command = _c.Tabs.PanelCommand(resume ? conversation! : sid, resume);
            var info = Terminals().Open(new TerminalRequest(kind, PanelLinks.ProjectKey(store.Root), tid, sid,
                resume ? cwd ?? store.Root : store.Root, command)
            {
                Environment = SessionTabs.PanelEnv(),
                StillAlive = resume ? null : StillAlive(store, sid),
            });
            var opened = new JsonObject { ["terminal"] = info.Id, ["kind"] = kind, ["sid"] = sid };
            foreach (var (k, v) in moved)
            {
                opened[k] = v?.DeepClone();
            }

            return Ok(opened);
        }

        var title = SessionTabs.TaskTabTitle(t, sid);
        var answer = conversation is not null
            ? new JsonObject
            {
                ["where"] = _c.Tabs.OpenTerminal(store.Root, conversation, title, tool: "resume", cwd: cwd),
                ["command"] = $"claude --resume {conversation}",
            }
            : new JsonObject { ["where"] = _c.Tabs.OpenTerminal(store.Root, sid, title), ["command"] = $"claude attach {sid}" };
        // after the tab opened: a refused launch is not logged as an open; sid is the session of the task, as in the console lines
        _c.Tabs.LogOpen(PanelLinks.ProjectKey(store.Root), tid, sid, conversation is not null ? "resume" : "attach", "external-terminal");
        foreach (var (k, v) in moved)
        {
            answer[k] = v?.DeepClone();
        }

        return Ok(answer);
    }

    // a session aiflow hosts (codex-…): in a holder the chat of the panel, or `aiflow session-events --chat` in a terminal;
    // of `aiflow agent-host` a console with the running turn, then the conversation of its CLI
    private (int, JsonObject) OpenHostedSession(Store store, JsonObject body, string tid, JsonObject t, string sid, JsonObject moved)
    {
        JsonObject answer;
        if (InPanel(body) && HostedSessions.Chat(sid, _c.HostedSeams?.Home))
        {
            // a session in the holder: the panel shows it as a chat over the session routes, no terminal; an ended one
            // too (its history and «continue»), nothing is started
            answer = new JsonObject { ["kind"] = "chat", ["sid"] = sid, ["task"] = tid, ["role"] = RoleOf(t, sid) };
        }
        else if (InPanel(body))
        {
            var info = Terminals().Open(new TerminalRequest("attach", PanelLinks.ProjectKey(store.Root), tid, sid,
                HostedCwd(sid, store.Root), _c.Tabs.HostedCommand(sid))
            {
                Environment = SessionTabs.PanelEnv(),
            });
            answer = new JsonObject { ["terminal"] = info.Id, ["kind"] = "attach", ["sid"] = sid };
        }
        else
        {
            var where = _c.Tabs.OpenHosted(store.Root, sid, SessionTabs.TaskTabTitle(t, sid));
            answer = new JsonObject { ["where"] = where, ["command"] = SessionTabs.HostedManual(sid) };
            _c.Tabs.LogOpen(PanelLinks.ProjectKey(store.Root), tid, sid, "attach", "external-terminal");
        }

        foreach (var (k, v) in moved)
        {
            answer[k] = v?.DeepClone();
        }

        return Ok(answer);
    }

    // the role of a session of the task: the list it is in (a self-executed task has the planner session in both)
    private static string RoleOf(JsonObject t, string sid) =>
        ((string[])["planner", "worker"]).FirstOrDefault(r =>
            ((t["sessions"] as JsonObject)?[r] as JsonArray)?.OfType<JsonObject>().Any(e => Py.AsString(e["id"]) == sid) == true)
        ?? "worker";

    // whether the CLI the queue chooses for the role of the task runs in the holder
    private bool NextInHolder(Store store, JsonObject t, string role)
    {
        try
        {
            return SessionClis.HostedFor(Models.ToolChoice(store.Config(), t, role), store.Root, _c.HostedSeams) is HolderCli;
        }
        catch (AiflowError)
        {
            return false;
        }
    }

    private static string HostedCwd(string sid, string fallback) =>
        Py.AsString(HostedSessions.Read(sid)?["cwd"]) is { Length: > 0 } cwd && Directory.Exists(cwd) ? cwd : fallback;

    /// <summary>
    /// <c>target</c> of <c>open_session</c> and <c>open_orchestrator</c>: <c>panel</c> opens the session in a terminal
    /// of the panel, another value in an external terminal. Without <c>target</c> the global <c>session_open</c>
    /// decides (<paramref name="followSetting"/>; else an external terminal); a panel without terminals always opens an
    /// external one.
    /// </summary>
    private bool InPanel(JsonObject body, bool followSetting = true) => body["target"] is null
        ? followSetting && _c.Terminals is not null && GlobalSettings.Read().SessionOpen == "panel"
        : Py.AsString(body["target"]) == "panel";

    private ITerminalHost Terminals() =>
        _c.Terminals ?? throw new AiflowError(L("эта панель не открывает консоли", "this panel opens no consoles"));

    // whether the session still runs when its attach ends with 0: then it was opened in another window
    private Func<bool> StillAlive(Store store, string sid) => StillAlive(store.Root, sid);

    private Func<bool> StillAlive(string root, string sid) => () =>
    {
        try
        {
            return _c.Seams.Claude(root).Agents().TryGetValue(sid, out var a) && Alive.Contains(Py.AsString(a["state"]));
        }
        catch (AiflowError)
        {
            return false;
        }
    };

    // the aiflow coordinator: one chat in the home folder for every project, only in a terminal of the panel
    private (int, JsonObject) OpenHomeCoordinator(JsonObject body)
    {
        if (!InPanel(body))
        {
            return Error(400, L("координатор aiflow открывается только в панели", "the aiflow coordinator opens only in the panel"));
        }

        var terminals = Terminals();
        var home = AiflowPaths.Home();

        // the user is still answering the trust prompt: no `claude --bg` spawn until the folder is trusted
        var waiting = TrustTerminals(terminals).FirstOrDefault(t => t.State == TerminalInfo.Running);
        if (waiting is not null && !ClaudeTrust.Accepted(home))
        {
            return TrustStep(waiting, home);
        }

        string sid;
        bool started;
        try
        {
            (sid, started) = HomeCoordinator.Open(home, SessionClis.Of(_c.Seams.Claude(home), home, new HostedSeams { Home = home }));
        }
        catch (HomeCoordinator.NotTrustedError)
        {
            // a background session cannot ask: an interactive claude shows the trust prompt in the tab
            return TrustStep(terminals.Open(new TerminalRequest("trust", HomeProject, null, TrustSid, home, _c.Tabs.InteractiveCommand())
            {
                Environment = SessionTabs.PanelEnv(),
            }), home);
        }

        var hosted = HostedSessions.ToolOf(sid) is not null;
        if (hosted && HostedSessions.Chat(sid, home))
        {
            foreach (var trust in TrustTerminals(terminals))
            {
                terminals.Kill(trust.Id);
            }

            return Ok(new JsonObject { ["kind"] = "chat", ["sid"] = sid, ["role"] = "coordinator", ["started"] = started });
        }

        var info = terminals.Open(new TerminalRequest("coordinator", HomeProject, null, sid, home,
            hosted ? _c.Tabs.HostedCommand(sid) : _c.Tabs.PanelCommand(sid, resume: false))
        {
            Environment = SessionTabs.PanelEnv(),
            StillAlive = hosted ? null : StillAlive(home, sid),
        });
        foreach (var trust in TrustTerminals(terminals))
        {
            terminals.Kill(trust.Id);
        }

        return Ok(new JsonObject { ["terminal"] = info.Id, ["kind"] = "coordinator", ["sid"] = sid, ["started"] = started });
    }

    private const string TrustSid = "trust";

    private static List<TerminalInfo> TrustTerminals(ITerminalHost terminals) =>
        terminals.List().Where(t => t.Kind == "trust" && t.Project == HomeProject).ToList();

    // the answer that makes the panel show the trust prompt of Claude Code in the tab of the coordinator
    private static (int, JsonObject) TrustStep(TerminalInfo terminal, string home) =>
        Ok(new JsonObject { ["trust"] = true, ["terminal"] = terminal.Id, ["kind"] = "trust", ["home"] = home });

    /// <summary>The project key of the terminal of the aiflow coordinator: it belongs to no project.</summary>
    public const string HomeProject = "~home";

    // the coordinator chat of the project: the tab is named after the project
    private (int, JsonObject) OpenOrchestrator(Store store, JsonObject body)
    {
        var (sid, started) = Coordinator.Open(store, SessionClis.Of(_c.Seams.Claude(store.Root), store.Root));
        var hosted = HostedSessions.ToolOf(sid) is not null;
        if (InPanel(body) && hosted && HostedSessions.Chat(sid, _c.HostedSeams?.Home))
        {
            return Ok(new JsonObject { ["kind"] = "chat", ["sid"] = sid, ["role"] = "coordinator", ["started"] = started });
        }

        if (InPanel(body))
        {
            // a new chat has a new sid and so a new terminal; the one of the old chat ends when its attach sees the stop
            var info = Terminals().Open(new TerminalRequest("coordinator", PanelLinks.ProjectKey(store.Root), null, sid, store.Root,
                hosted ? _c.Tabs.HostedCommand(sid) : _c.Tabs.PanelCommand(sid, resume: false))
            {
                Environment = SessionTabs.PanelEnv(),
                StillAlive = hosted ? null : StillAlive(store, sid),
            });
            return Ok(new JsonObject { ["terminal"] = info.Id, ["kind"] = "coordinator", ["sid"] = sid, ["started"] = started });
        }

        var title = SessionTabs.SessionTitle(new JsonObject { ["id"] = ProjectName(store.Root) }, sid);
        if (hosted)
        {
            var at = _c.Tabs.OpenHosted(store.Root, sid, title, exact: true, reuse: !started);
            return Ok(new JsonObject { ["where"] = at, ["started"] = started, ["command"] = SessionTabs.HostedManual(sid) });
        }

        // A new chat (after a plugin update or a model change) replaces the old one with the same tab title. The tab of
        // the old one is still open until its `claude attach` notices the stop. Looking for the tab by its title would
        // find it: it would come forward and close at once, and the new chat would open only at the second click.
        var place = _c.Tabs.OpenTerminal(store.Root, sid, title, exact: true, reuse: !started);
        return Ok(new JsonObject { ["where"] = place, ["started"] = started, ["command"] = $"claude attach {sid}" });
    }

    private (int, JsonObject) OpenReviewer(Store store, JsonObject body)
    {
        var tid = Id(body);
        if (tid is null)
        {
            return Unknown();
        }

        var t = store.Task(tid);
        var run = t is null ? null : ViewState.ReviewerSession(store, tid);
        var want = Py.Truthy(body["sid"]) ? Py.Str(body["sid"]) : null;
        if (want is not null && t is not null)
        {
            // a reviewer session of a step, by the CLI's own id or by its holder session (a running first turn is in
            // phase.json only); the folder is the one of the run where it went
            var entry = ViewState.ReviewerSessions(store, tid)
                .FirstOrDefault(s => Py.AsString(s["id"]) == want || Py.AsString(s["hosted_sid"]) == want);
            if (entry is null)
            {
                return Error(400, L("такой сессии ревьюера у задачи нет", "the task has no such reviewer session"));
            }

            var mine = Usage.ReviewerRuns(store, tid)
                .Where(r => Py.AsString(r["session"]) == want || Py.AsString(r["hosted_sid"]) == want).ToList();
            var dirs = mine.Where(r => Py.Truthy(r["dir"])).Select(r => Py.Str(r["dir"])).ToList();
            run = new JsonObject
            {
                ["session"] = entry["id"]?.DeepClone(),
                ["dir"] = dirs.Count > 0 ? dirs[^1] : run?["dir"]?.DeepClone(),
                ["hosted_sid"] = mine.Select(r => Py.AsString(r["hosted_sid"])).LastOrDefault(s => s is { Length: > 0 })
                    ?? Py.AsString(entry["hosted_sid"]),
            };
        }

        if (run is null)
        {
            return Error(400, L("у задачи ещё нет сессии ревьюера", "the task has no reviewer session yet"));
        }

        var hosted = Py.AsString(run["hosted_sid"]) is { Length: > 0 } h ? h : null;
        // opencode finds the session by the project where it went
        var dir = Py.Truthy(run["dir"]) ? Py.Str(run["dir"]) : string.Empty;
        var where = dir.Length > 0 && Directory.Exists(dir) ? dir : store.Root;
        // a reviewer in a holder: its events, read only; a run of the old `opencode run`: `opencode -s`
        var session = hosted ?? Py.Str(run["session"]);
        // session_open covers the Claude sessions only: the opencode reviewer keeps its own default
        if (InPanel(body, followSetting: false))
        {
            // the reviewer session in a terminal of the panel; a review that still runs is opened the same way as by the menu
            var info = Terminals().Open(new TerminalRequest("reviewer", PanelLinks.ProjectKey(store.Root), tid, session, where,
                _c.Tabs.ReviewerCommand(session))
            {
                Environment = SessionTabs.PanelEnv(),
            });
            return Ok(new JsonObject { ["terminal"] = info.Id, ["kind"] = "reviewer", ["sid"] = session });
        }

        var title = L("ревьюер ", "reviewer ") + SessionTabs.SessionTitle(t, session);
        var tab = $"{(title.Length > 50 ? title[..50] : title)} · {(session.Length > 6 ? session[^6..] : session)}";
        if (hosted is not null)
        {
            var at = _c.Tabs.OpenCommand(where, _c.Tabs.ReviewerCommand(hosted), tab);
            return Ok(new JsonObject { ["where"] = at, ["command"] = SessionTabs.HostedManual(hosted, reviewer: true) });
        }

        var place = _c.Tabs.OpenTerminal(where, session, tab, tool: "opencode");
        return Ok(new JsonObject { ["where"] = place, ["command"] = $"opencode -s {session}" });
    }

    private (int, JsonObject) Cancel(Store store, JsonObject body, string origin)
    {
        var tid = Id(body);
        if (tid is null)
        {
            return Unknown();
        }

        // value: {"with_dependents": bool, "confirmed": [...]} as a JSON string (the hub passes it unchanged), or empty
        JsonObject options;
        try
        {
            options = body["value"] as JsonObject
                ?? (Value(body).Trim() is { Length: > 0 } raw ? PyJson.Parse(raw) as JsonObject : null) ?? [];
        }
        catch (System.Text.Json.JsonException)
        {
            return Error(400, L("неверные параметры снятия", "bad cancel options"));
        }

        var withDependents = Py.Truthy(options["with_dependents"]);
        List<string>? confirmed = withDependents
            ? [.. (Py.Or(options["confirmed"], null) as JsonArray ?? []).Select(x => Py.Str(x))]
            : null;
        var note = ActionTexts.By(origin);
        CancelResult r;
        try
        {
            // a short wait: a running pass holds the lock for its whole length, then the cancel goes as a command
            r = TaskControl.CancelTasks(store, [tid], () => _c.Seams.Claude(store.Root), () => _c.Seams.Gh(store.Root),
                note: note, clock: _c.Clock, withDependents: withDependents, confirmed: confirmed, lockWaitSeconds: 3,
                claudeAt: root => _c.Seams.Claude(root), ghAt: root => _c.Seams.Gh(root));
        }
        catch (QueueBusyError)
        {
            if (!Open(store, tid))
            {
                return Error(400, L("задача уже завершена", "the task is already finished"));
            }

            var cmd = new JsonObject
            {
                ["cmd"] = "cancel",
                ["id"] = tid,
                ["with_dependents"] = withDependents,
                ["confirmed"] = new JsonArray([.. (confirmed ?? []).Select(x => (JsonNode?)x)]),
                ["note"] = note,
                ["source"] = "panel",
            };
            _c.QueueOrApply(store, cmd); // wakes the service: the pass right after the current one applies it
            return Ok(new JsonObject { ["cancelled"] = new JsonArray(), ["warnings"] = new JsonArray(), ["queued"] = true });
        }

        if (r.FreedSlot)
        {
            _c.Hurry(store); // a session or a review place is free: the queue can start another task
        }

        return Ok(new JsonObject
        {
            ["cancelled"] = new JsonArray([.. r.Cancelled.Select(x => (JsonNode?)x)]),
            ["warnings"] = new JsonArray([.. r.Warnings.Select(w => (JsonNode?)w)]),
            ["queued"] = false,
        });
    }

    /// <summary>
    /// <c>cancel_preview</c>: the open tasks that a cancel of the task would take with it (also in other projects), for
    /// the confirm dialog. Read only, no lock.
    /// </summary>
    private static (int, JsonObject) CancelPreview(Store store, JsonObject body)
    {
        var tid = Id(body);
        if (tid is null)
        {
            return Unknown();
        }

        var list = TaskControl.Dependents(store, tid).Select(d => (JsonNode?)new JsonObject
        {
            ["project"] = d.Project,
            ["id"] = d.Id,
            ["title"] = d.Title,
            ["label"] = d.Label,
        });
        return Ok(new JsonObject { ["dependents"] = new JsonArray([.. list]) });
    }

    /// <summary><c>hold</c>: the pause of one task (<c>hold</c>) or its end (<c>unhold</c>); a queue pass applies it.</summary>
    private (int, JsonObject) Hold(Store store, JsonObject body, string origin)
    {
        var tid = Id(body);
        if (tid is null)
        {
            return Unknown();
        }

        if (!Open(store, tid))
        {
            return Error(400, L("задача уже завершена", "the task is already finished"));
        }

        var on = Py.AsString(body["action"]) == "hold";
        return Command(store, new JsonObject
        {
            ["cmd"] = on ? "hold" : "unhold",
            ["id"] = tid,
            ["reason"] = on ? ActionTexts.By(origin) : string.Empty,
        });
    }

    private (int, JsonObject) Amend(Store store, JsonObject body, string origin)
    {
        var tid = Id(body);
        if (tid is null)
        {
            return Unknown();
        }

        var text = Value(body).Trim();
        if (!Open(store, tid))
        {
            return Error(400, L("задача уже завершена — поставьте новую", "the task is already finished — give a new one"));
        }

        if (text.Length == 0 || text.Length > 20000)
        {
            return Error(400, L("пустое или слишком длинное дополнение", "the amendment is empty or too long"));
        }

        var cmd = new JsonObject { ["cmd"] = "amend", ["id"] = tid, ["text"] = text, ["source"] = "panel" };
        if (ActionTexts.RemoteUser(origin) is { } user)
        {
            cmd["author"] = $"remote: {user}";
        }

        return Command(store, cmd);
    }

    /// <summary>
    /// <c>add_files</c>: files of the user's computer to the task (<see cref="TaskControl.AttachFiles"/>). The value is
    /// <c>{files: [{name, data}], note}</c>, data in base64. The local panel only: the files land on this machine.
    /// </summary>
    private (int, JsonObject) AddFiles(Store store, JsonObject body)
    {
        var tid = Id(body);
        if (tid is null)
        {
            return Unknown();
        }

        var value = body["value"] as JsonObject ?? [];
        var items = value["files"] as JsonArray ?? [];
        var files = new List<(string Name, byte[] Data)>();
        try
        {
            foreach (var f in items.OfType<JsonObject>())
            {
                var name = Py.Truthy(f["name"]) ? Py.Str(f["name"]) : "file";
                files.Add((name, Convert.FromBase64String(Py.Truthy(f["data"]) ? Py.Str(f["data"]) : string.Empty)));
            }
        }
        catch (FormatException)
        {
            return Error(400, L("файл повреждён при передаче", "a file was damaged in transfer"));
        }

        var note = Py.Truthy(value["note"]) ? Py.Str(value["note"]) : string.Empty;
        var paths = TaskControl.AttachFiles(store, tid, files, note.Length > 20000 ? note[..20000] : note, source: "panel");
        var (code, output) = Done(store);
        output["files"] = new JsonArray([.. paths.Select(p => (JsonNode?)Path.GetFileName(p))]);
        return (code, output);
    }

    private (int, JsonObject) AllowPaths(Store store, JsonObject body)
    {
        var tid = Id(body);
        if (tid is null)
        {
            return Unknown();
        }

        var paths = body["value"] is JsonArray list
            ? list.Select(x => Py.Str(x)).ToList()
            : ListSplitRegex().Split(Value(body)).ToList();
        TaskControl.AllowPaths(store, tid, paths.Where(p => p.Trim().Length > 0), cmd => _c.QueueOrApply(store, cmd), _c.Clock);
        return Done(store);
    }

    private (int, JsonObject) After(Store store, JsonObject body)
    {
        var tid = Id(body);
        if (tid is null)
        {
            return Unknown();
        }

        var value = Value(body).Trim();
        var dep = value.TrimStart('-').Trim();
        if (dep.Length == 0)
        {
            return Error(400, L("впишите id задачи или проект/id", "enter a task id or project/id"));
        }

        Prompts.SetAfter(store, tid, dep, remove: value.StartsWith('-'), clock: _c.Clock);
        return Done(store);
    }

    private static (int, JsonObject) SetDescription(Store store, JsonObject body, string origin)
    {
        var value = OneLine(Value(body), 160);
        var (ru, en) = ActionTexts.Source(origin);
        store.SetConfig("description", value);
        store.Event("config", null, L("описание проекта: " + (value.Length > 0 ? value : "убрано") + $" ({ru})",
            "project description: " + (value.Length > 0 ? value : "removed") + $" ({en})"));
        return Ok(new JsonObject { ["description"] = value });
    }

    private (int, JsonObject) SetTestCommand(Store store, JsonObject body, string origin)
    {
        var value = OneLine(Value(body), 1000);
        var (ru, en) = ActionTexts.Source(origin);
        store.SetConfig("test_command", value);
        store.Event("config", null, L("команда тестов: " + (value.Length > 0 ? value : "убрана — тесты как обычно") + $" ({ru})",
            "test command: " + (value.Length > 0 ? value : "removed — tests as usual") + $" ({en})"));
        _c.Hurry(store); // the session list of the hook is updated at the next pass
        return Ok(new JsonObject { ["test_command"] = value });
    }

    private static (int, JsonObject) SetExplorer(Store store, JsonObject body, string origin)
    {
        var value = Value(body);
        if (!Prompts.Explorers.Contains(value))
        {
            return Error(400, L("агент поиска: aiflow или project", "search agent: aiflow or project"));
        }

        var (ru, en) = ActionTexts.Source(origin);
        store.SetConfig("explorer", value);
        store.Event("config", null, L("поиск по коду: " + (value == "project" ? "агент проекта" : "aiflow:explorer") + $" ({ru})",
            "code search: " + (value == "project" ? "the project's agents" : "aiflow:explorer") + $" ({en})"));
        return Ok(new JsonObject { ["explorer"] = value });
    }

    /// <summary>
    /// <c>set_coordinator_model</c>: the model and effort of the "Give a task" chat. From the next click: the open chat is
    /// replaced by a new one.
    /// </summary>
    private static (int, JsonObject) SetCoordinatorModel(Store store, JsonObject body, string origin)
    {
        var model = Models.CheckModelField("coordinator_model", body["model"]);
        var effort = Models.CheckModelField("coordinator_effort", body["effort"]);
        var (ru, en) = ActionTexts.Source(origin);
        var m = string.IsNullOrEmpty(model) ? "sonnet" : model;
        var e = effort ?? string.Empty;
        store.SetConfig("coordinator_model", m);
        store.SetConfig("coordinator_effort", e);
        var what = m + (e.Length > 0 ? $", effort {e}" : string.Empty);
        store.Event("config", null, L($"модель координатора: {what} ({ru})", $"coordinator model: {what} ({en})"));
        return Ok(new JsonObject { ["coordinator_model"] = m, ["coordinator_effort"] = e });
    }

    private (int, JsonObject) SetReviewerModel(Store store, JsonObject body, string origin)
    {
        var value = body["value"] is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : null;
        if (value is null || value.Length > 200 || (value.Length > 0 && !OpencodeModels.ModelRegex().IsMatch(value)))
        {
            return Error(400, L("модель указывается как provider/model, например deepseek/deepseek-chat",
                "give the model as provider/model, e.g. deepseek/deepseek-chat"));
        }

        if (value.Length > 0)
        {
            // a typo in the name costs two failed reviews: checked against the opencode list when there is one
            var note = Models.UnknownModelNote(value, _c.Models(store).Get().Items);
            if (note.Length > 0)
            {
                return Error(400, note);
            }
        }

        var (ru, en) = ActionTexts.Source(origin);
        store.SetConfig("reviewer_model", value);
        store.Event("config", null, L($"модель ревьюера: {(value.Length > 0 ? value : "по умолчанию opencode")} ({ru})",
            $"reviewer model: {(value.Length > 0 ? value : "opencode default")} ({en})"));
        return Ok(new JsonObject { ["reviewer_model"] = value });
    }

    /// <summary>
    /// <c>goal_rounds</c>: more rounds for a goal; the value is their number (1 to 100). A goal whose rounds ran out goes
    /// on; the queue pass applies the command.
    /// </summary>
    private (int, JsonObject) GoalRounds(Store store, JsonObject body)
    {
        var tid = Id(body);
        if (tid is null)
        {
            return Unknown();
        }

        if (store.Task(tid) is not { } t || Py.AsString(t["kind"]) != "goal")
        {
            return Error(400, L("это не цель", "this is not a goal"));
        }

        if (!Open(store, tid))
        {
            return Error(400, L("цель уже завершена", "the goal is already finished"));
        }

        if (body["value"] is not JsonValue v || Py.Int(v) is not { } n || n is < 1 or > 100 || v.TryGetValue<bool>(out _))
        {
            return Error(400, L("число кругов — от 1 до 100", "the number of rounds is 1 to 100"));
        }

        return Command(store, new JsonObject { ["cmd"] = "goal_rounds", ["id"] = tid, ["n"] = n, ["source"] = "panel" });
    }

    /// <summary>
    /// <c>enqueue</c>: the value is <c>{title, text}</c>: a new task with an id from the title. <c>kind</c> (<c>task</c>
    /// by default, or <c>goal</c>) and, for a goal, <c>goal_rounds</c> go to the intake as they are.
    /// </summary>
    private (int, JsonObject) Enqueue(Store store, JsonObject body, string origin)
    {
        if (body["value"] is not JsonObject value)
        {
            return Error(400, L("нужны название и текст задачи", "a task title and text are needed"));
        }

        var title = OneLine(Py.Truthy(value["title"]) ? Py.Str(value["title"]) : string.Empty, 200);
        var text = (Py.Truthy(value["text"]) ? Py.Str(value["text"]) : string.Empty).Trim();
        if (text.Length == 0 || text.Length > 20000)
        {
            return Error(400, L("пустой или слишком длинный текст задачи", "the task text is empty or too long"));
        }

        var kind = Py.Truthy(value["kind"]) ? Py.Str(value["kind"]) : "task";
        if (kind is not ("task" or "goal"))
        {
            return Error(400, L("тип задачи: task или goal", "task type: task or goal"));
        }

        long? goalRounds = null;
        if (kind == "goal" && value["goal_rounds"] is { } gr)
        {
            if (gr is not JsonValue grv || Py.Int(grv) is not { } g || g is < 1 or > 100 || grv.TryGetValue<bool>(out _))
            {
                return Error(400, L("число кругов — от 1 до 100", "the number of rounds is 1 to 100"));
            }

            goalRounds = g;
        }

        var tickLock = new FileLock(Path.Combine(store.Runs, "tick.lock"), staleMinutes: 15, _c.Clock);
        if (!tickLock.Acquire(120))
        {
            return Error(400, L("очередь занята дольше 2 минут, повторите позже", "the queue is busy for more than 2 minutes, try again later"));
        }

        string tid;
        try
        {
            tid = ActionTexts.TaskIdFor(store, title.Length > 0 ? title : Py.SplitLines(text)[0]);
            var raw = new JsonObject
            {
                ["id"] = tid,
                ["title"] = title.Length > 0 ? title : tid,
                ["text"] = text,
            };
            if (kind == "goal")
            {
                raw["kind"] = kind;
                if (goalRounds is { } g)
                {
                    raw["goal_rounds"] = g;
                }
            }

            store.SaveTask(TaskIntake.NormalizeTask(raw, _c.Clock));
            var (ru, en) = ActionTexts.Source(origin);
            store.Event("enqueued", tid, L($"{tid}: поставлена в очередь ({ru})", $"{tid}: queued ({en})"));
        }
        finally
        {
            tickLock.Release();
        }

        _c.Hurry(store);
        return Ok(new JsonObject { ["id"] = tid });
    }

    /// <summary>
    /// <c>rerun_ci</c>: the failed jobs of the task's CI again: <c>gh run rerun &lt;run&gt; --failed</c> for each run with a
    /// failed job. Only the runs of the PR the queue already leads, like "Retry".
    /// </summary>
    private (int, JsonObject) RerunCi(Store store, JsonObject body)
    {
        var tid = Id(body);
        var t = tid is null ? null : store.Task(tid);
        if (t is null)
        {
            return Unknown();
        }

        var runs = new List<JsonNode>();
        foreach (var j in ((t["ci_checks"] as JsonObject)?["jobs"] as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            if (Ci.RerunStatuses.Contains(Py.AsString(j["status"]) ?? string.Empty) && Py.Truthy(j["run_id"])
                && !runs.Any(r => Py.Str(r) == Py.Str(j["run_id"])))
            {
                runs.Add(j["run_id"]!.DeepClone());
            }
        }

        if (runs.Count == 0)
        {
            return Error(409, L("нет упавших заданий, которые можно перезапустить", "no failed jobs that can be rerun"));
        }

        var gh = _c.Seams.Gh(store.Root);
        foreach (var runId in runs)
        {
            var p = gh.Call(["run", "rerun", Py.Str(runId), "--failed"]);
            if (p.ExitCode != 0)
            {
                var msg = (string.IsNullOrEmpty(p.Stderr) ? p.Stdout ?? string.Empty : p.Stderr).Trim();
                return Error(502, msg.Length > 0 ? (msg.Length > 300 ? msg[..300] : msg) : $"gh run rerun {Py.Str(runId)}");
            }
        }

        _c.Hurry(store);
        return Ok(new JsonObject { ["runs"] = new JsonArray([.. runs]) });
    }

    /// <summary>
    /// <c>rerun_script</c>: the scripts of a step again from the chosen one (now <c>after_merge</c> at the Merge step).
    /// The conditions are checked here for the answer of the panel and again by the queue pass that applies the command.
    /// </summary>
    private (int, JsonObject) RerunScript(Store store, JsonObject body)
    {
        var tid = Id(body);
        var t = tid is null ? null : store.Task(tid);
        if (t is null)
        {
            return Unknown();
        }

        if (Py.AsString(body["hook"]) != "after_merge")
        {
            return Error(400, L("неизвестный скрипт шага", "unknown step script"));
        }

        var cmds = (store.Config()["after_merge"] as JsonArray ?? []).Select(c => Py.Str(c)).Where(c => c.Trim().Length > 0).ToList();
        var (why, _) = AfterMerge.AfterMergeRerun(t, cmds, body["index"], _c.Clock);
        if (why.Length > 0)
        {
            return Error(409, why switch
            {
                "state" => L("повторить можно только после мержа, и только если заданы команды after_merge",
                    "a rerun is possible only after the merge, and only when after_merge commands are set"),
                "busy" => L("команды after_merge уже ждут запуска или идут", "the after_merge commands are already wanted or running"),
                _ => L("нет скрипта с таким номером", "there is no script with this number"),
            });
        }

        return Command(store, new JsonObject
        {
            ["cmd"] = "rerun_script",
            ["id"] = tid,
            ["hook"] = "after_merge",
            ["index"] = body["index"]?.DeepClone(),
        });
    }

    /// <summary><c>get_settings</c>: the settings of the project for the form; the test command only for the local panel.</summary>
    private (int, JsonObject) GetSettings(Store store, JsonObject body, string origin)
    {
        var (items, error) = _c.Models(store).Get(Py.Truthy(body["refresh"]));
        var cfg = store.Config();
        var output = new JsonObject
        {
            ["reviewer_model"] = Py.Truthy(cfg["reviewer_model"]) ? cfg["reviewer_model"]!.DeepClone() : string.Empty,
            ["explorer"] = Prompts.ExplorerMode(cfg),
            ["coordinator_model"] = Py.Truthy(cfg["coordinator_model"]) ? cfg["coordinator_model"]!.DeepClone() : "sonnet",
            ["coordinator_effort"] = Py.Truthy(cfg["coordinator_effort"]) ? cfg["coordinator_effort"]!.DeepClone() : string.Empty,
            ["description"] = Py.Truthy(cfg["description"]) ? cfg["description"]!.DeepClone() : string.Empty,
        };
        if (origin == LocalActions.Panel)
        {
            output["test_command"] = Prompts.TestCommand(cfg);
            output["node"] = _c.Seams.NodeView();
            MachineSettings(output);
        }

        output["models"] = new JsonArray([.. items.Select(x => (JsonNode?)x)]);
        output["models_error"] = error;
        output["version"] = Version(origin);
        return (200, output);
    }

    /// <summary>
    /// The settings of the whole machine into <paramref name="output"/> (<c>get_settings</c> of the local panel and
    /// <c>get_machine_settings</c>, which needs no project); the opencode key only as "is set".
    /// </summary>
    private static JsonObject MachineSettings(JsonObject output)
    {
        var global = GlobalSettings.Read();
        output[GlobalSettings.UiPort] = global.UiPort;
        output[GlobalSettings.TickSeconds] = global.TickSeconds;
        output[GlobalSettings.SessionOpen] = global.SessionOpen;
        output[GlobalSettings.ConsoleKeepTabs] = global.ConsoleKeepTabs;
        output[GlobalSettings.LimitsWarnPercent] = global.WarnPercent;
        output[GlobalSettings.LimitsPaceNotify] = global.PaceNotify;
        output[GlobalSettings.LimitsOnExhausted] = global.OnExhausted;
        output[GlobalSettings.ClaudeUsagePoll] = global.ClaudeUsagePoll;
        output[GlobalSettings.UpdateChannel] = global.UpdateChannel;
        output["opencode_key_set"] = GlobalSettings.KeySet();
        return output;
    }

    /// <summary><c>_version</c>: the app of this machine; only the local panel may update it.</summary>
    private JsonObject Version(string origin)
    {
        var info = _c.Seams.VersionInfo();
        var panel = origin == LocalActions.Panel;
        var can = panel && Py.Truthy(info["can_update"]);
        var reason = panel ? Py.Str(Py.Or(info["reason"], string.Empty))
            : L("обновление — только в локальной панели", "updating is only in the local panel");
        // the harnesses of this machine: only the local panel updates their plugins
        var harnesses = panel
            ? new JsonArray([.. new Harness.Harnesses(_c.Seams.PanelHarnessEnv).All.Select(h => (JsonNode)new JsonObject
            {
                ["name"] = h.Name,
                ["title"] = h.Title,
                ["installed"] = h.IsInstalled(),
                ["plugin"] = h.SupportsPluginUpdate,
            })])
            : [];
        return new JsonObject
        {
            ["build"] = info["build"]?.DeepClone(),
            ["release_url"] = info["release_url"]?.DeepClone(),
            ["channel"] = info["channel"]?.DeepClone(),
            ["can_update"] = can,
            ["reason"] = can ? string.Empty : reason,
            ["harnesses"] = harnesses,
        };
    }

    /// <summary>
    /// <c>update_plugin</c> <c>{harness}</c>: the plugin of one harness, as <c>aiflow plugin update --harness</c>; only
    /// the local panel. → <c>{output}</c>, or the error with the text the CLI prints.
    /// </summary>
    private (int, JsonObject) UpdatePlugin(JsonObject body, string origin) =>
        PluginStep(body, origin, Harness.Harnesses.PluginUpdate, h => h.UpdatePlugin());

    /// <summary>
    /// <c>install_plugin</c> <c>{harness}</c>: installs the plugin of one harness, as <c>aiflow plugin install --harness</c>;
    /// only the local panel. → <c>{output}</c>, or the error with the text the CLI prints.
    /// </summary>
    private (int, JsonObject) InstallPlugin(JsonObject body, string origin) =>
        PluginStep(body, origin, Harness.Harnesses.PluginInstall, h => h.InstallPlugin());

    private (int, JsonObject) PluginStep(JsonObject body, string origin, string operation, Func<Harness.IHarness, Harness.HarnessStep> run)
    {
        if (origin != LocalActions.Panel)
        {
            return Error(403, L("обновление — только в локальной панели", "updating is only in the local panel"));
        }

        try
        {
            var name = Py.Truthy(body["harness"]) ? Py.Str(body["harness"]) : string.Empty;
            var harness = new Harness.Harnesses(_c.Seams.PanelHarnessEnv).Resolve(name.Length > 0 ? [name] : [], operation)[0];
            var step = run(harness);
            return step.Ok ? Ok(new JsonObject { ["output"] = step.Text() }) : Error(400, step.Text());
        }
        catch (AiflowError e)
        {
            return Error(400, e.Message);
        }
    }

    /// <summary><c>check_update</c>: whether GitHub has an app release newer than this one.</summary>
    private (int, JsonObject) CheckUpdate()
    {
        try
        {
            return (200, _c.Seams.CheckUpdate());
        }
        catch (AiflowError e)
        {
            return Error(502, e.Message);
        }
    }

    /// <summary><c>update_app</c>: installs the newest release (Windows; the app restarts) or gives the Linux command.</summary>
    private (int, JsonObject) UpdateApp(string origin)
    {
        if (origin != LocalActions.Panel)
        {
            return Error(403, L("обновление — только в локальной панели", "updating is only in the local panel"));
        }

        try
        {
            return Ok(new JsonObject { ["output"] = _c.Seams.ApplyUpdate() });
        }
        catch (AiflowError e)
        {
            return Error(400, e.Message);
        }
    }

    /// <summary>The task is there and not finished.</summary>
    private static bool Open(Store store, string tid) =>
        store.Task(tid) is { } t && !TaskStates.Terminal.Contains(Py.AsString(t["state"]) ?? string.Empty);

    private static string ProjectName(string root) => Path.GetFileName(Path.TrimEndingDirectorySeparator(root));

    [GeneratedRegex(@"[,\n]+")]
    private static partial Regex ListSplitRegex();
}
