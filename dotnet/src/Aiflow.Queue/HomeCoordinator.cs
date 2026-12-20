using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;
using Aiflow.Queue.Dispatch;
using Aiflow.Tools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Queue;

/// <summary>
/// The aiflow coordinator: one Claude Code chat in the aiflow home folder for work that belongs to no project (queue
/// tasks in any project, ask about the queues, find the cause of an aiflow error). The panel opens it in its own tab.
/// The chat is known by the mark <c>&lt;home&gt;/coordinator_chat.json</c>; it keeps its conversation: a stopped chat
/// is resumed, not replaced.
/// </summary>
public static class HomeCoordinator
{
    /// <summary>The name of the chat in <c>claude agents</c>.</summary>
    public const string Name = "aiflow-home";

    /// <summary>
    /// The launch was refused because Claude Code does not trust the home folder: a background session cannot ask, the
    /// user answers the trust prompt in an interactive <c>claude</c>.
    /// </summary>
    public sealed class NotTrustedError(string message) : AiflowError(message);

    /// <summary>The mark file of the chat in the home folder.</summary>
    public const string MarkFile = "coordinator_chat.json";

    /// <summary>
    /// The rules of the chat, in its system prompt: short, the rest is in the skill <c>aiflow-home</c>.
    /// <paramref name="skillPath"/> is the skill file, for a session that does not find the skill by itself.
    /// </summary>
    public static string Prompt(string skillPath) =>
        "You are the aiflow coordinator for all projects of this machine. Before your first answer, load the skill "
        + $"aiflow-home (if it is not listed, read {skillPath}): it describes the aiflow files, commands and errors. "
        + "Change task queues only with `aiflow` commands; never edit the aiflow state files. Approving plans and "
        + "protected paths belongs to the user: they do it in the panel or with `! aiflow approve <id>`. Answer in the "
        + "user's language.";

    /// <summary>
    /// The coordinator chat, ready for the user: the running chat of the mark, the stopped one resumed, or a new one.
    /// Writes the skill <c>aiflow-home</c> into the home folder first. Returns the short id and whether a session was
    /// started (a resume or a launch).
    /// </summary>
    public static (string Sid, bool Started) Open(string home, IClaude claude) =>
        Open(home, new SessionClis(claude, [new CodexCli(home, new HostedSeams { Home = home })]));

    /// <summary>
    /// <see cref="Open(string, IClaude)"/> on the CLI of <c>coordinator_tool</c> of the defaults: the chat of the mark
    /// keeps its CLI while that setting stays; another CLI starts a new chat.
    /// </summary>
    public static (string Sid, bool Started) Open(string home, SessionClis clis)
    {
        var skill = AppFiles.HomeSkillPath(home);
        var gate = new FileLock(Path.Combine(home, "coordinator_chat.lock"));
        if (!gate.Acquire(30))
        {
            throw new AiflowError(Lang.L("координатор aiflow уже открывается, попробуйте ещё раз",
                "the aiflow coordinator is already being opened, try again"));
        }

        try
        {
            return OpenLocked(home, skill, clis);
        }
        finally
        {
            gate.Release();
        }
    }

    private static (string Sid, bool Started) OpenLocked(string home, string skill, SessionClis clis)
    {
        var markPath = Path.Combine(home, MarkFile);
        var mark = PyJson.Read(markPath) as JsonObject ?? [];
        var markSession = Py.AsString(Py.Or(mark["session_id"], null));
        var tool = Py.Truthy(Store.Defaults(home)["coordinator_tool"])
            ? Py.Str(Store.Defaults(home)["coordinator_tool"]).Trim() : CliCatalog.Claude;
        var markTool = HostedSessions.ToolOf(markSession) ?? CliCatalog.Claude;
        if (markSession is not null && markTool == tool)
        {
            var sessions = clis.Sessions();
            var live = sessions.FirstOrDefault(kv => (Py.AsString(kv.Value["sessionId"]) == markSession || kv.Key == markSession)
                && Py.AsString(kv.Value["state"]) != "stopped").Key;
            if (live is not null)
            {
                return (live, false);
            }

            // stopped or gone from the list: the conversation is in its transcript, resume it
            var (resumed, _) = clis.Of(markSession).Resume(markSession, null, new LaunchSpec { Cwd = home, Name = Name });
            if (!string.IsNullOrEmpty(resumed))
            {
                Write(markPath, resumed, SessionId(clis, resumed) ?? markSession);
                return (resumed, true);
            }
        }

        // a hosted CLI finds no skills: the text of the skill goes into its instructions
        var system = tool == CliCatalog.Claude ? Prompt(skill) : Prompt(skill) + "\n\n" + AppFiles.Text(AppFiles.HomeSkill);
        string? sid;
        string output;
        try
        {
            (sid, output) = clis.For(tool).Launch(new LaunchSpec { Name = Name, Cwd = home, System = system });
        }
        catch (AiflowError e)
        {
            (sid, output) = (null, e.Message);
        }

        if (string.IsNullOrEmpty(sid))
        {
            if (ClaudeTrust.NotTrusted(output))
            {
                throw new NotTrustedError(Lang.L("Claude Code не доверяет папке aiflow: ", "Claude Code does not trust the aiflow folder: ")
                    + Dispatcher.Tail(output, 200));
            }

            throw new AiflowError(Lang.L("не удалось запустить сессию координатора aiflow: ",
                "could not start the aiflow coordinator session: ") + Dispatcher.Tail(output, 200));
        }

        Write(markPath, sid, SessionId(clis, sid));
        return (sid, true);
    }

    // the full id of the mark: of a hosted chat its short id (the thread id comes with the first turn)
    private static string? SessionId(SessionClis clis, string sid) =>
        HostedSessions.ToolOf(sid) is not null ? sid
            : clis.Claude.Agents().TryGetValue(sid, out var s) ? Py.AsString(s["sessionId"]) : null;

    private static void Write(string markPath, string sid, string? sessionId) =>
        PyJson.Write(markPath, new JsonObject
        {
            ["sid"] = sid,
            ["session_id"] = sessionId,
            ["version"] = BuildInfo.Version,
            ["model"] = null,
            ["effort"] = null,
            ["at"] = Time.Iso(TimeProvider.System),
        });
}
