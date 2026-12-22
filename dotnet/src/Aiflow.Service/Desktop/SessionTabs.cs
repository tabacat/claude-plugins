using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;
using Aiflow.Tools;
using Aiflow.Tools.Sessions;
using static Aiflow.Core.Lang;

namespace Aiflow.Service.Desktop;

/// <summary>
/// The sessions of a task in terminal tabs (<c>_task_session</c>, <c>continued_by</c>, <c>session_dir</c>,
/// <c>_resume_id</c>, <c>session_title</c>, <c>task_tab_title</c>, <c>open_task_tab</c>, <c>open_terminal</c>,
/// <c>_open_tab</c> of <c>aiflow_ui.py</c>). On Windows a tab of the shared Windows Terminal window <see cref="WtWindow"/>
/// named after the task, else a <c>cmd</c> window; Terminal on macOS; the first terminal found on Linux. Programs,
/// windows and the platform come from <paramref name="seams"/>.
/// </summary>
public sealed partial class SessionTabs(ServiceSeams seams)
{
    /// <summary><c>WT_WINDOW</c>: the name of the Windows Terminal window the sessions open in as tabs.</summary>
    public const string WtWindow = "aiflow";

    private static readonly (string Name, string Arg)[] LinuxTerminals =
        [("x-terminal-emulator", "-e"), ("gnome-terminal", "--"), ("konsole", "-e"), ("xterm", "-e")];

    /// <summary><c>_task_session</c>: the last session of the task: the worker once there was one, else the planner.</summary>
    public static string? TaskSession(JsonObject t)
    {
        foreach (var role in (string[])["worker", "planner"])
        {
            var list = (t["sessions"] as JsonObject)?[role] as JsonArray;
            if (list is { Count: > 0 } && list[^1] is JsonObject last && Py.Truthy(last["id"]))
            {
                return Py.Str(last["id"]);
            }
        }

        return null;
    }

    /// <summary>
    /// <c>continued_by</c>: the record of the session in which the conversation of <paramref name="sid"/> went on, or
    /// that record itself. The queue wakes a session with <c>claude --resume</c>: a new session with a copy of the
    /// conversation, the old one stopped. Writing into the old one goes nowhere: it does not know what the new one did.
    /// Records without <c>continues</c> (older versions): the next session of the role with a wake reason.
    /// A self-executed task has the planner session in the planner and the worker list, and only one of them goes on:
    /// the continuation is looked for in every list that has the session.
    /// </summary>
    public static JsonObject? ContinuedBy(JsonObject? t, string sid)
    {
        if ((t?["sessions"]) is not JsonObject sessions)
        {
            return null;
        }

        JsonObject? found = null;
        foreach (var (_, node) in sessions)
        {
            var cur = ContinuedIn(node as JsonArray, sid);
            if (cur is not null && Py.AsString(cur["id"]) != sid)
            {
                return cur;
            }

            found ??= cur;
        }

        return found;
    }

    // the continuation of sid in one role list, the record of sid itself when it did not go on there, null without it
    private static JsonObject? ContinuedIn(JsonArray? node, string sid)
    {
        var list = node?.OfType<JsonObject>().ToList() ?? [];
        var i = list.FindIndex(e => Py.AsString(e["id"]) == sid);
        if (i < 0)
        {
            return null;
        }

        var cur = list[i];
        foreach (var e in list.Skip(i + 1))
        {
            var continues = e["continues"];
            if ((continues is not null && Py.AsString(continues) == Py.AsString(cur["id"]))
                || (!e.ContainsKey("continues") && Py.Truthy(e["why"])))
            {
                cur = e;
            }
            else
            {
                break;
            }
        }

        return cur;
    }

    /// <summary>
    /// <c>session_dir</c>: the folder in which the conversation of a task session goes on: its worktree while it is
    /// there, else the project root.
    /// </summary>
    public static string SessionDir(string root, JsonObject t, JsonObject entry)
    {
        foreach (var p in new[] { Py.AsString(entry["cwd"]), Path.Combine(root, ".claude", "worktrees", Py.Str(Py.Or(t["id"], string.Empty))) })
        {
            if (!string.IsNullOrEmpty(p) && Directory.Exists(p))
            {
                return p;
            }
        }

        return root;
    }

    /// <summary>
    /// <c>_resume_id</c>: the full id of the conversation when the session must be opened with
    /// <c>claude --resume</c> and not <c>claude attach</c>: aiflow removed the worktree of the finished task. The
    /// background session belongs to the removed folder; the conversation goes on from the root by its full id.
    /// </summary>
    public static string? ResumeId(JsonObject t, string sid)
    {
        var dropped = t["worktree_dropped"];
        if (!Py.Truthy(dropped) || Py.AsString(dropped) == "kept" || t["sessions"] is not JsonObject sessions)
        {
            return null;
        }

        foreach (var (_, node) in sessions)
        {
            foreach (var e in (node as JsonArray)?.OfType<JsonObject>() ?? [])
            {
                if (Py.AsString(e["id"]) == sid && Py.Truthy(e["session_id"]))
                {
                    return Py.Str(e["session_id"]);
                }
            }
        }

        return null;
    }

    /// <summary>
    /// <c>session_title</c>: the title of a session tab: the task id and its title, without the characters a terminal or
    /// a command line reads its own way (<c>;</c> separates the commands of <c>wt</c>); at most 60 characters.
    /// </summary>
    public static string SessionTitle(JsonObject? t, string sid)
    {
        var tid = Py.Str(Py.Or(t?["id"], string.Empty));
        var name = Py.Str(Py.Or(t?["title"], string.Empty));
        var text = tid.Length > 0 ? tid + (name.Length > 0 && name != tid ? $": {name}" : string.Empty) : $"aiflow {sid}";
        text = UnsafeTitleRegex().Replace(text, " ");
        text = BlankRegex().Replace(text, " ").Trim();
        text = text.Length <= 60 ? text : text[..59].TrimEnd() + "…";
        return text.Length > 0 ? text : $"aiflow {sid}";
    }

    /// <summary>
    /// <c>task_tab_title</c>: the session title and the start of the session id: a task has several sessions (the queue
    /// wakes the worker with a new one), and by the task title alone the tab of an old, finished one was found.
    /// </summary>
    public static string TaskTabTitle(JsonObject t, string sid)
    {
        var title = SessionTitle(t, sid);
        return $"{(title.Length > 52 ? title[..52] : title)} · {(sid.Length > 6 ? sid[..6] : sid)}";
    }

    /// <summary>
    /// <c>open_task_tab</c>: the tab of a task session opened by the queue, not by the person: the window the person works
    /// in stays in the foreground. The <c>open_tab</c> of the Dispatcher.
    /// </summary>
    public string OpenTaskTab(string root, JsonObject t, string sid)
    {
        var where = OpenTerminal(root, sid, TaskTabTitle(t, sid), focus: false);
        LogOpen(PanelLinks.ProjectKey(root), Py.Str(t["id"]), sid, "attach", "queue-handoff external-terminal");
        return where;
    }

    /// <summary>
    /// One line of the service log: a session was opened in an external terminal (<paramref name="by"/> says by what),
    /// so that an attach that ends as <c>elsewhere</c> can be matched with the attach that opened before it. Never throws.
    /// </summary>
    public void LogOpen(string project, string? task, string sid, string kind, string by)
    {
#pragma warning disable CA1031 // a failing log never stops the opening of a tab
        try
        {
            lock (seams.Log)
            {
                seams.Log.Write($"{Time.Iso(seams.Clock)} attach open: project={project} task={task ?? "-"} sid={sid} kind={kind} by={by}\n");
                seams.Log.Flush();
            }
        }
        catch (Exception)
        {
        }
#pragma warning restore CA1031
    }

    /// <summary>
    /// <c>open_terminal</c>: the session in a terminal: <c>claude attach</c>, <c>claude --resume</c> (<paramref name="tool"/>
    /// <c>resume</c>: the conversation of a stopped session, in <paramref name="cwd"/>) or <c>opencode -s</c> (the
    /// reviewer). When the tab of the session is already open, its window comes forward. <paramref name="reuse"/> false:
    /// the session was just started, a tab with the same title belongs to the old one. → where it was opened.
    /// </summary>
    public string OpenTerminal(string root, string sid, string? title = null, string tool = "claude", bool exact = false,
        bool focus = true, bool reuse = true, string? cwd = null)
    {
        if (!SessionIdRegex().IsMatch(sid))
        {
            throw new AiflowError(L("некорректный id сессии", "invalid session id"));
        }

        if (tool == "opencode")
        {
            var exe = seams.OpencodeExe();
            if (string.IsNullOrEmpty(exe))
            {
                throw new AiflowError(L("opencode не найден", "opencode is not found"));
            }

            return OpenTab(root, [exe, "-s", sid], title ?? L($"ревьюер {sid}", $"reviewer {sid}"), $"opencode -s {sid}");
        }

        var claude = seams.Which("claude") ?? "claude";
        if (tool == "resume")
        {
            return OpenTab(cwd ?? root, [claude, "--settings", SettingsArg(), "--resume", sid], title ?? $"aiflow {sid}",
                $"claude --resume {sid}", exact);
        }

        return OpenTab(root, [claude, "attach", sid], title ?? $"aiflow {sid}", $"claude attach {sid}", exact, focus, reuse);
    }

    /// <summary>
    /// The command of a session in a terminal of the panel: <c>claude attach</c>, or <c>claude --resume</c>
    /// (<paramref name="resume"/>: <paramref name="sid"/> is then the id of the conversation). The same check of the id
    /// as <see cref="OpenTerminal"/>. A resume carries the settings of the queue sessions (the aiflow status line);
    /// <c>claude attach</c> takes no options.
    /// </summary>
    public IReadOnlyList<string> PanelCommand(string sid, bool resume)
    {
        if (!SessionIdRegex().IsMatch(sid))
        {
            throw new AiflowError(L("некорректный id сессии", "invalid session id"));
        }

        var claude = seams.Which("claude") ?? "claude";
        return resume ? [claude, "--settings", SettingsArg(), "--resume", sid] : [claude, "attach", sid];
    }

    /// <summary>
    /// The command of a session aiflow hosts (<c>codex-…</c>). In a holder: <c>aiflow session-events &lt;sid&gt; --chat</c>,
    /// its events and the input of the user; a <paramref name="reviewer"/> session: <c>--follow</c>, read only. A session
    /// of <c>aiflow agent-host</c>: <c>aiflow session-view &lt;sid&gt;</c>, the running turn, then the conversation of its CLI.
    /// </summary>
    public IReadOnlyList<string> HostedCommand(string sid, bool reviewer = false) =>
        HostedSessions.ToolOf(sid) is null
            ? throw new AiflowError(L("некорректный id сессии", "invalid session id"))
            : [.. AiflowExe.Command() ?? [seams.Which("aiflow") ?? "aiflow"], .. ViewArgs(sid, reviewer)];

    private static string[] ViewArgs(string sid, bool reviewer)
    {
        var record = HostedSessions.Read(sid);
        if (reviewer || (record is not null && HolderCli.FixedLaunch(record)))
        {
            return ["session-events", sid, "--follow"];
        }

        return record is null || HolderEvents.IsFormat(record) ? ["session-events", sid, "--chat"] : ["session-view", sid];
    }

    /// <summary>
    /// The command a person types to open a hosted session by hand (<see cref="HostedCommand"/>): it keeps the settings of
    /// the session (the sandbox, the instructions, the aiflow MCP server and hooks), which a bare <c>codex resume</c>
    /// would not have.
    /// </summary>
    public static string HostedManual(string sid, bool reviewer = false) =>
        HostedSessions.ToolOf(sid) is null
            ? throw new AiflowError(L("некорректный id сессии", "invalid session id"))
            : "aiflow " + string.Join(' ', ViewArgs(sid, reviewer));

    /// <summary>A hosted session in an external terminal, in its working folder. → where it was opened.</summary>
    public string OpenHosted(string root, string sid, string? title = null, bool exact = false, bool reuse = true)
    {
        var cwd = Py.AsString(HostedSessions.Read(sid)?["cwd"]) is { Length: > 0 } c && Directory.Exists(c) ? c : root;
        return OpenTab(cwd, HostedCommand(sid), title ?? $"aiflow {sid}", HostedManual(sid), exact, true, reuse);
    }

    /// <summary>
    /// The value of <c>--settings</c> of a resumed session: the file <c>&lt;home&gt;/session-settings.json</c> with
    /// <see cref="ClaudeEnv.SessionSettings"/> (a path passes through <c>wt</c>, <c>cmd</c> and a shell line without the
    /// quoting of JSON); the JSON itself when the file cannot be written.
    /// </summary>
    public static string SettingsArg()
    {
        var path = Path.Combine(AiflowPaths.Home(), "session-settings.json");
        try
        {
            if (!File.Exists(path) || File.ReadAllText(path) != ClaudeEnv.SessionSettings)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, ClaudeEnv.SessionSettings);
            }

            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return ClaudeEnv.SessionSettings;
        }
    }

    /// <summary>
    /// The command of a reviewer session in a terminal of the panel. A holder session (<c>opencode-…</c>, the reviewer
    /// of today): <see cref="HostedCommand"/>, its events read only (<c>aiflow session-events &lt;sid&gt; --follow</c>).
    /// A session of the old <c>opencode run</c>: <c>opencode -s</c>, with the same checks as <see cref="OpenTerminal"/>
    /// with <c>tool</c> <c>opencode</c>.
    /// </summary>
    public IReadOnlyList<string> ReviewerCommand(string sid)
    {
        if (HostedSessions.ToolOf(sid) is not null)
        {
            return HostedCommand(sid, reviewer: true);
        }

        if (!SessionIdRegex().IsMatch(sid))
        {
            throw new AiflowError(L("некорректный id сессии", "invalid session id"));
        }

        var exe = seams.OpencodeExe();
        if (string.IsNullOrEmpty(exe))
        {
            throw new AiflowError(L("opencode не найден", "opencode is not found"));
        }

        return [exe, "-s", sid];
    }

    /// <summary>
    /// A program with its arguments in an external terminal, in <paramref name="cwd"/> (the login of an agent CLI); the
    /// window of the same title comes forward when it is open. → where it was opened.
    /// </summary>
    public string OpenCommand(string cwd, IReadOnlyList<string> command, string title) =>
        command.Count == 0
            ? throw new AiflowError(L("нет команды", "no command"))
            : OpenTab(cwd, command, title, string.Join(' ', command.Select(ShQuote)));

    /// <summary>The command of an interactive <c>claude</c> in a terminal of the panel (it asks to trust the folder).</summary>
    public IReadOnlyList<string> InteractiveCommand() => [seams.Which("claude") ?? "claude"];

    /// <summary>
    /// The environment of a session in a terminal of the panel: the one of a terminal tab; Claude Code does not set
    /// the title (the tab of the panel has its own). The fullscreen renderer repaints the whole frame: it normally
    /// sends only the changed cells, and ConPTY merges those positioned writes wrongly, so a scroll in a long session
    /// left rows shifted sideways and pieces of the old frame on the screen.
    /// </summary>
    public static Dictionary<string, string> PanelEnv()
    {
        var env = ClaudeEnv.Env();
        env["CLAUDE_CODE_DISABLE_TERMINAL_TITLE"] = "1";
        env["CLAUDE_CODE_ALT_SCREEN_FULL_REPAINT"] = "1";
        return env;
    }

    /// <summary>
    /// <c>_open_tab</c>: <paramref name="focus"/> false: the queue opens it, the foreground stays with the window the person
    /// works in. <paramref name="reuse"/> false: an open tab with this title is not looked for.
    /// </summary>
    private string OpenTab(string root, IReadOnlyList<string> command, string title, string manual, bool exact = false,
        bool focus = true, bool reuse = true)
    {
        if (seams.Platform == "windows")
        {
            nint previous = 0;
            if (!focus)
            {
                previous = seams.Windows.Foreground();
            }
            else if (reuse && seams.Windows.Focus(title, exact: exact))
            {
                return L("уже открытой вкладке", "the tab that was already open");
            }

            string where;
            var wt = seams.Which("wt.exe") ?? seams.Which("wt");
            if (wt is not null)
            {
                // -w aiflow: a tab in the window of this name (created when there is none).
                // --suppressApplicationTitle: Claude Code changes the title, and the tab is found by it next time.
                var env = ClaudeEnv.Env();
                env["CLAUDE_CODE_DISABLE_TERMINAL_TITLE"] = "1";
                seams.Launch(new DesktopLaunch(
                    [wt, "-w", WtWindow, "new-tab", "-d", root, "--title", title, "--suppressApplicationTitle", .. command],
                    root, env));
                where = L("вкладке Windows Terminal", "a Windows Terminal tab");
            }
            else
            {
                seams.Launch(new DesktopLaunch(["cmd", "/c", "start", title, "/D", root, .. command], root, ClaudeEnv.Env()));
                where = "cmd";
            }

            if (focus)
            {
                seams.Background(() => seams.Windows.Focus(title, 8, exact));
            }
            else
            {
                seams.Background(() => seams.Windows.KeepFocus(previous, title));
            }

            return where;
        }

        var shell = $"cd {ShQuote(root)} && {string.Join(' ', command.Select(ShQuote))}";
        if (seams.Platform == "macos")
        {
            var esc = shell.Replace("\\", "\\\\").Replace("\"", "\\\"");
            List<string> args = ["osascript", "-e", $"tell application \"Terminal\" to do script \"{esc}\""];
            if (focus)
            {
                args.AddRange(["-e", "tell application \"Terminal\" to activate"]);
            }

            seams.Launch(new DesktopLaunch(args, root));
            return "Terminal";
        }

        foreach (var (name, arg) in LinuxTerminals)
        {
            if (seams.Which(name) is { } exe)
            {
                seams.Launch(new DesktopLaunch([exe, arg, "sh", "-c", shell], root));
                return name;
            }
        }

        throw new AiflowError(L("не нашёл терминал; выполните вручную: ", "no terminal found; run it yourself: ") + manual);
    }

    /// <summary><c>shlex.quote</c>.</summary>
    public static string ShQuote(string s) =>
        s.Length == 0 ? "''" : ShellSafeRegex().IsMatch(s) ? s : "'" + s.Replace("'", "'\"'\"'") + "'";

    [GeneratedRegex(@"^[A-Za-z0-9][\w\-]{0,100}\z")]
    private static partial Regex SessionIdRegex();

    [GeneratedRegex(@"[^\w .,:()#№+\-—]")]
    private static partial Regex UnsafeTitleRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex BlankRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_@%+=:,./\-]+\z")]
    private static partial Regex ShellSafeRegex();
}
