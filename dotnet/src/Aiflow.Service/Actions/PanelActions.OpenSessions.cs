using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Queue;
using Aiflow.Server.Modes;
using Aiflow.Service.Desktop;
using Aiflow.Tools;
using Aiflow.Tools.Sessions;
using Aiflow.View;
using static Aiflow.Core.Lang;
using static Aiflow.Service.Actions.ActionReplies;

namespace Aiflow.Service.Actions;

/// <summary>The opening of sessions: of a task, of the reviewer and of the coordinators, in the panel or in an external terminal.</summary>
public sealed partial class PanelActions
{
    private static readonly string[] Alive = ["working", "done", "blocked"];

    private (int, JsonObject) OpenSession(Store store, JsonObject body)
    {
        var tid = Id(body);
        if (tid is null)
        {
            return Unknown();
        }

        var t = store.Task(tid);
        var want = JsonRead.Truthy(body["sid"]) ? JsonRead.Str(body["sid"]) : null;
        JsonObject moved = [];
        JsonObject? entry;
        if (want is not null)
        {
            // a session of a step: it must belong to the task
            entry = SessionEntry(t, want);
            if (t is null || entry is null)
            {
                return Error(400, L("такой сессии у задачи нет", "the task has no such session"));
            }

            IReadOnlyDictionary<string, JsonObject> agents;
            try
            {
                agents = _c.Seams.Sessions(store.Root).Sessions();
            }
            catch (AiflowError)
            {
                agents = new Dictionary<string, JsonObject>();
            }

            if (!agents.TryGetValue(want, out var a) || !Alive.Contains(JsonRead.AsString(a["state"]))) // failed, stopped, unknown
            {
                // the conversation of a stopped session went on in a new one (the queue woke it): the new one opens. The
                // page may not know the new one yet and send the id of the old one
                var last = SessionTabs.ContinuedBy(t, want) ?? entry;
                if (!ReferenceEquals(last, entry))
                {
                    entry = last;
                    moved["moved"] = JsonRead.Str(last["id"]);
                }
            }
        }
        else
        {
            var last = t is null ? null : SessionTabs.TaskSession(t);
            if (t is not null && last is null && InPanel(body))
            {
                // the tab waits for the session: the page calls again once the state shows one. The first session of a
                // task is the planner's, or the designer's when the interface comes first: when its CLI runs in the
                // holder the tab is an empty chat already
                var first = DesignStage.Pending(t) && DesignStage.Available(store.Config()) ? DesignStage.Role : "planner";
                return Ok(NextInHolder(store, t, first)
                    ? new JsonObject { ["kind"] = "chat", ["sid"] = null, ["task"] = tid, ["role"] = first }
                    : new JsonObject { ["terminal"] = null, ["kind"] = "none" });
            }

            entry = last is null ? null : SessionEntry(t, last);
            if (t is null || entry is null)
            {
                return Error(400, L("у задачи ещё нет сессии", "the task has no session yet"));
            }
        }

        var sid = JsonRead.Str(entry["id"]);
        if (HostedSessions.ToolOf(sid) is not null)
        {
            return OpenHostedSession(store, body, tid, t, sid, moved);
        }

        // a background session of an older aiflow, which the queue did not wake since: its conversation in Claude Code
        if (JsonRead.AsString(entry["session_id"]) is not { Length: > 0 } conversation)
        {
            return Error(400, L("сессию нельзя открыть", "the session cannot be opened"));
        }

        var cwd = SessionTabs.SessionDir(store.Root, t, entry);
        JsonObject answer;
        if (InPanel(body))
        {
            var info = Terminals().Open(new TerminalRequest("resume", PanelLinks.ProjectKey(store.Root), tid, sid, cwd,
                _c.Tabs.PanelCommand(conversation))
            {
                Environment = SessionTabs.PanelEnv(),
            });
            answer = new JsonObject { ["terminal"] = info.Id, ["kind"] = "resume", ["sid"] = sid };
        }
        else
        {
            var command = $"claude --resume {conversation}";
            if (!Outside(() => _c.Tabs.OpenTerminal(store.Root, conversation, SessionTabs.TaskTabTitle(t, sid), cwd: cwd), command, out answer))
            {
                return (400, answer);
            }

            // after the tab opened: a refused launch is not logged as an open; sid is the session of the task, as in the console lines
            _c.Tabs.LogOpen(PanelLinks.ProjectKey(store.Root), tid, sid, "resume", "external-terminal");
        }

        foreach (var (k, v) in moved)
        {
            answer[k] = v?.DeepClone();
        }

        return Ok(answer);
    }

    // a session in an external terminal: where it opened and the command to type by hand; a terminal that did not open
    // gives the error with the same command, which the panel copies
    private static bool Outside(Func<string> open, string command, out JsonObject answer)
    {
        try
        {
            answer = new JsonObject { ["where"] = open(), ["command"] = command };
            return true;
        }
        catch (Exception e) when (e is AiflowError or IOException or System.ComponentModel.Win32Exception)
        {
            answer = new JsonObject { ["error"] = e.Message, ["command"] = command };
            return false;
        }
    }

    private static JsonObject? SessionEntry(JsonObject? t, string sid) =>
        TaskStates.SessionRoles
            .SelectMany(r => ((t?["sessions"] as JsonObject)?[r] as JsonArray)?.OfType<JsonObject>() ?? [])
            .FirstOrDefault(e => JsonRead.AsString(e["id"]) == sid);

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
            if (!Outside(() => _c.Tabs.OpenHosted(store.Root, sid, SessionTabs.TaskTabTitle(t, sid)), SessionTabs.HostedManual(sid), out answer))
            {
                return (400, answer);
            }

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
        TaskStates.SessionRoles.FirstOrDefault(r =>
            ((t["sessions"] as JsonObject)?[r] as JsonArray)?.OfType<JsonObject>().Any(e => JsonRead.AsString(e["id"]) == sid) == true)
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
        JsonRead.AsString(HostedSessions.Read(sid)?["cwd"]) is { Length: > 0 } cwd && Directory.Exists(cwd) ? cwd : fallback;

    /// <summary>
    /// <c>target</c> of <c>open_session</c> and <c>open_orchestrator</c>: <c>panel</c> opens the session in a terminal
    /// of the panel, another value in an external terminal. Without <c>target</c> the global <c>session_open</c>
    /// decides (<paramref name="followSetting"/>; else an external terminal); a panel without terminals always opens an
    /// external one.
    /// </summary>
    private bool InPanel(JsonObject body, bool followSetting = true) => body["target"] is null
        ? followSetting && _c.Terminals is not null && GlobalSettings.Read().SessionOpen == "panel"
        : JsonRead.AsString(body["target"]) == "panel";

    private ITerminalHost Terminals() =>
        _c.Terminals ?? throw new AiflowError(L("эта панель не открывает консоли", "this panel opens no consoles"));

    // the aiflow coordinator: one chat in the home folder for every project, only in a terminal of the panel
    private (int, JsonObject) OpenHomeCoordinator(JsonObject body)
    {
        if (!InPanel(body))
        {
            return Error(400, L("координатор aiflow открывается только в панели", "the aiflow coordinator opens only in the panel"));
        }

        var terminals = Terminals();
        var home = AiflowPaths.Home();

        // the user is still answering the trust prompt: no session starts until the folder is trusted
        var waiting = TrustTerminals(terminals).FirstOrDefault(t => t.State == TerminalInfo.Running);
        if (waiting is not null && !ClaudeTrust.Accepted(home))
        {
            return TrustStep(waiting, home);
        }

        string sid;
        bool started;
        try
        {
            (sid, started) = HomeCoordinator.Open(home, _c.Seams.Sessions(home), JsonRead.Truthy(body["fresh"]));
        }
        catch (Coordinator.BusyError e)
        {
            return Error(409, e.Message);
        }
        catch (HomeCoordinator.NotTrustedError)
        {
            // a session in the holder cannot ask: an interactive claude shows the trust prompt in the tab
            return TrustStep(terminals.Open(new TerminalRequest("trust", HomeProject, null, TrustSid, home, _c.Tabs.InteractiveCommand())
            {
                Environment = SessionTabs.PanelEnv(),
            }), home);
        }

        if (HostedSessions.Chat(sid, home))
        {
            foreach (var trust in TrustTerminals(terminals))
            {
                terminals.Kill(trust.Id);
            }

            return Ok(new JsonObject { ["kind"] = "chat", ["sid"] = sid, ["role"] = "coordinator", ["started"] = started });
        }

        var info = terminals.Open(new TerminalRequest("coordinator", HomeProject, null, sid, home, _c.Tabs.HostedCommand(sid))
        {
            Environment = SessionTabs.PanelEnv(),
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
        string sid;
        bool started;
        try
        {
            (sid, started) = Coordinator.Open(store, _c.Seams.Sessions(store.Root), JsonRead.Truthy(body["fresh"]));
        }
        catch (Coordinator.BusyError e)
        {
            return Error(409, e.Message);
        }

        if (InPanel(body) && HostedSessions.Chat(sid, _c.HostedSeams?.Home))
        {
            return Ok(new JsonObject { ["kind"] = "chat", ["sid"] = sid, ["role"] = "coordinator", ["started"] = started });
        }

        if (InPanel(body))
        {
            // a new chat has a new sid and so a new terminal
            var info = Terminals().Open(new TerminalRequest("coordinator", PanelLinks.ProjectKey(store.Root), null, sid, store.Root,
                _c.Tabs.HostedCommand(sid))
            {
                Environment = SessionTabs.PanelEnv(),
            });
            return Ok(new JsonObject { ["terminal"] = info.Id, ["kind"] = "coordinator", ["sid"] = sid, ["started"] = started });
        }

        // A new chat (after a plugin update or a model change) replaces the old one with the same tab title. The tab of
        // the old one may still be open: looking for the tab by its title would find it, and the new chat would open
        // only at the second click.
        var title = SessionTabs.SessionTitle(new JsonObject { ["id"] = ProjectName(store.Root) }, sid);
        if (!Outside(() => _c.Tabs.OpenHosted(store.Root, sid, title, exact: true, reuse: !started), SessionTabs.HostedManual(sid), out var answer))
        {
            return (400, answer);
        }

        answer["started"] = started;
        return Ok(answer);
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
        var want = JsonRead.Truthy(body["sid"]) ? JsonRead.Str(body["sid"]) : null;
        if (want is not null && t is not null)
        {
            // a reviewer session of a step, by the CLI's own id or by its holder session (a running first turn is in
            // phase.json only); the folder is the one of the run where it went
            var entry = ViewState.ReviewerSessions(store, tid)
                .FirstOrDefault(s => JsonRead.AsString(s["id"]) == want || JsonRead.AsString(s["hosted_sid"]) == want);
            if (entry is null)
            {
                return Error(400, L("такой сессии ревьюера у задачи нет", "the task has no such reviewer session"));
            }

            var mine = Usage.ReviewerRuns(store, tid)
                .Where(r => JsonRead.AsString(r["session"]) == want || JsonRead.AsString(r["hosted_sid"]) == want).ToList();
            var dirs = mine.Where(r => JsonRead.Truthy(r["dir"])).Select(r => JsonRead.Str(r["dir"])).ToList();
            run = new JsonObject
            {
                ["session"] = entry["id"]?.DeepClone(),
                ["dir"] = dirs.Count > 0 ? dirs[^1] : run?["dir"]?.DeepClone(),
                ["hosted_sid"] = mine.Select(r => JsonRead.AsString(r["hosted_sid"])).LastOrDefault(s => s is { Length: > 0 })
                    ?? JsonRead.AsString(entry["hosted_sid"]),
            };
        }

        if (run is null)
        {
            return Error(400, L("у задачи ещё нет сессии ревьюера", "the task has no reviewer session yet"));
        }

        var hosted = JsonRead.AsString(run["hosted_sid"]) is { Length: > 0 } h ? h : null;
        // session_open covers the Claude sessions only: the opencode reviewer keeps its own default
        var inPanel = InPanel(body, followSetting: false);
        if (inPanel && hosted is not null && HostedSessions.Chat(hosted, _c.HostedSeams?.Home))
        {
            // the chat of the panel is read only for it: the queue leads the reviewer
            return Ok(new JsonObject { ["kind"] = "chat", ["sid"] = hosted, ["task"] = tid, ["role"] = "reviewer" });
        }

        // opencode finds the session by the project where it went
        var dir = JsonRead.Truthy(run["dir"]) ? JsonRead.Str(run["dir"]) : string.Empty;
        var where = dir.Length > 0 && Directory.Exists(dir) ? dir : store.Root;
        // a reviewer in a holder: its events, read only; a run of the old `opencode run`: `opencode -s`
        var session = hosted ?? JsonRead.Str(run["session"]);
        if (inPanel)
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

    private static string ProjectName(string root) => Path.GetFileName(Path.TrimEndingDirectorySeparator(root));
}
