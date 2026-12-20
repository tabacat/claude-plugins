using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;
using Aiflow.Queue.Dispatch;
using Aiflow.Tools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Queue;

/// <summary>
/// The coordinator chat of the project ("Give a task"): <c>ORCHESTRATOR_NAME</c>, <c>ORCHESTRATOR_REV</c>,
/// <c>orchestrator_prompt</c> and <c>open_orchestrator</c> of <c>aiflow.py</c>.
/// </summary>
public static class Coordinator
{
    /// <summary><c>ORCHESTRATOR_NAME</c>: the name of the chat in <c>claude agents</c>.</summary>
    public const string Name = "aiflow";

    /// <summary>
    /// <c>ORCHESTRATOR_REV</c>: changes with the rules of the coordinator (the agent, the greeting). A chat started by
    /// the old rules is replaced at the next "Give a task"; so is a chat of an older plugin version, because Claude
    /// Code reads the plugin once when the process starts.
    /// </summary>
    public const int Rev = 6;

    /// <summary>
    /// <c>orchestrator_prompt</c>: the rules of the chat. They go into the system prompt, not into the first message:
    /// a first message is a model turn, and the chat was ready only 6–10 seconds after the click.
    /// </summary>
    public static string Prompt(string projectName) =>
        $"You are the task chat of the project {projectName}. The user opens you to give tasks and does not type "
        + "/aiflow:intake: every message of the user is a task for the queue, unless it is a question about the "
        + "queue or a reply to your question. A request to look into something or find a cause is a task: you do not "
        + "investigate it yourself. Before you queue, run `aiflow status --intake-rules` and obey what it prints "
        + "(these are the rules of /aiflow:intake; the user's message is the task text).";

    /// <summary>
    /// <c>open_orchestrator</c>: the coordinator chat of the project, ready to take tasks: the one already started from
    /// here or a new one. The chat is known by the mark <c>orchestrator_chat.json</c>, not by its name: Claude Code
    /// changes the name itself. Returns the short id and whether a new chat was started.
    /// </summary>
    public static (string Sid, bool Started) Open(Store store, IClaude claude) =>
        Open(store, new SessionClis(claude, [new CodexCli(store.Root)]));

    /// <summary>
    /// <see cref="Open(Store, IClaude)"/> on the CLI of <c>coordinator_tool</c>: a chat of another CLI is replaced like
    /// a chat of another model.
    /// </summary>
    public static (string Sid, bool Started) Open(Store store, SessionClis clis)
    {
        var sessions = clis.Sessions();
        var markPath = Path.Combine(store.Runs, "orchestrator_chat.json");
        var mark = PyJson.Read(markPath) as JsonObject ?? [];
        var markSession = Py.AsString(Py.Or(mark["session_id"], null));
        // a hosted chat is known by its short id (its thread id comes with the first turn)
        var mine = markSession is null
            ? null
            : sessions.FirstOrDefault(kv => (Py.AsString(kv.Value["sessionId"]) == markSession || kv.Key == markSession)
                && Py.AsString(kv.Value["state"]) != "stopped").Key;
        var cfg = store.Config();
        var model = Setting(cfg, "coordinator_model");
        var effort = Setting(cfg, "coordinator_effort");
        var tool = Setting(cfg, "coordinator_tool") ?? CliCatalog.Claude;
        var markTool = Py.AsString(Py.Or(mark["tool"], null)) ?? CliCatalog.Claude;
        // the model of the chat comes from the project setting, not from the agent: a setting changed, the open
        // chat is replaced by a new one
        if (mine is not null && Py.Int(mark["rev"]) == Rev && Py.AsString(mark["version"]) == BuildInfo.Version
            && Py.AsString(mark["model"]) == model && Py.AsString(mark["effort"]) == effort && markTool == tool)
        {
            Usage.TrackCoordinator(store, markSession, mine);
            return (mine, false);
        }

        var root = Folder(store.Root);
        var stale = new List<string>();
        foreach (var (sid, s) in sessions) // the old coordinator chats: two chats of one name only confuse
        {
            var old = sid == mine || (Py.AsString(s["name"]) == Name
                && Folder(Py.Truthy(s["cwd"]) ? Py.Str(s["cwd"]) : string.Empty) is var cwd && (cwd.Length == 0 || cwd == root));
            if (old)
            {
                Usage.TrackCoordinator(store, Py.AsString(s["sessionId"]), sid); // the usage of the old chats is not lost
            }

            if (old && Py.AsString(s["state"]) is not ("stopped" or "working"))
            {
                stale.Add(sid);
            }
        }

        // the old chats stop while the new one starts: each `claude stop` takes almost a second
        var stops = stale.Select(x => Task.Run(() => clis.Of(x).Stop(x))).ToArray();
        string? newSid;
        string output;
        try
        {
            (newSid, output) = clis.For(tool).Launch(new LaunchSpec
            {
                Agent = "aiflow:orchestrator",
                Name = Name,
                Model = model,
                Effort = effort,
                Mode = Py.AsString(Py.Or(cfg["permission_mode"], null)),
                System = Prompt(Path.GetFileName(store.Root)),
            });
        }
        catch (AiflowError e)
        {
            (newSid, output) = (null, e.Message);
        }

        try
        {
            Task.WaitAll(stops, TimeSpan.FromSeconds(60));
        }
        catch (AggregateException)
        {
            // a chat that could not be stopped stays as it is, as the thread of Python ends with its error
        }

        if (string.IsNullOrEmpty(newSid))
        {
            throw new AiflowError(Lang.L("не удалось запустить сессию координатора: ", "could not start the coordinator session: ")
                + Dispatcher.Tail(output, 200));
        }

        var sessionId = HostedSessions.ToolOf(newSid) is not null ? newSid
            : clis.Claude.Agents().TryGetValue(newSid, out var started) ? Py.AsString(started["sessionId"]) : null;
        var written = new JsonObject
        {
            ["sid"] = newSid,
            ["session_id"] = sessionId,
            ["rev"] = Rev,
            ["version"] = BuildInfo.Version,
            ["model"] = model,
            ["effort"] = effort,
            ["at"] = Time.Iso(TimeProvider.System),
        };
        if (tool != CliCatalog.Claude)
        {
            written["tool"] = tool;
        }

        PyJson.Write(markPath, written);
        Usage.TrackCoordinator(store, sessionId, newSid);
        return (newSid, true);
    }

    // str(cfg.get(key) or "").strip() or None
    private static string? Setting(JsonObject cfg, string key)
    {
        var value = Py.Truthy(cfg[key]) ? Py.Str(cfg[key]).Trim() : string.Empty;
        return value.Length > 0 ? value : null;
    }

    // a folder as the chats are compared by: forward slashes, no slash at the end, lower case
    private static string Folder(string path) => path.Replace('\\', '/').TrimEnd('/').ToLowerInvariant();
}
