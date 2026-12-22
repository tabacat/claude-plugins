using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools.Holder;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// An agent CLI whose sessions run in <c>aiflow-holder</c>: one detached holder per session owns the CLI's own server
/// (opencode, codex) or its stdio process (agy, Cursor CLI, Qwen Code; <c>launch.harness</c> names which),
/// writes the unified event log (<see cref="HolderEvents"/>) and the status into the record, and takes commands over its
/// channel (<see cref="HolderChannel"/>). The service writes <c>launch</c> (what the holder starts) and
/// <c>pending_prompt</c> (the first message, which the holder sends and clears); the holder writes <c>holder</c>,
/// <c>server_pid</c>, <c>status</c> (with <c>waiting</c> and <c>waiting_for</c>), <c>thread_id</c>, <c>turn_at</c>,
/// <c>ended_at</c> and <c>error</c>. A message to a live holder goes into its session at once (also mid-turn; while
/// the session waits for an answer, the message answers it); to a session without a holder it starts one on the same
/// thread. An idle holder closes itself after <c>session_idle_minutes</c>.
/// </summary>
public abstract class HolderCli(string root, HostedSeams? seams = null) : HostedCli(root, seams)
{
    /// <summary>The runner a record of a holder session names.</summary>
    public const string Runner = "holder";

    /// <summary>The idle minutes after which a holder closes, when the project does not say.</summary>
    public const int DefaultIdleMinutes = 30;

    /// <summary>The project setting of <see cref="DefaultIdleMinutes"/>.</summary>
    public const string IdleSetting = "session_idle_minutes";

    /// <summary>
    /// What the holder starts for the session of <paramref name="record"/>: <c>serve_argv</c>, <c>cwd</c>, <c>env</c>,
    /// <c>model</c>, <c>agent</c>, <c>variant</c>, <c>major</c>, <c>harness</c> (none: <c>opencode</c>) and what the
    /// harness needs (<c>codex</c>); an <see cref="AiflowError"/> says why it cannot. <see cref="Start"/> adds
    /// <c>idle_minutes</c>.
    /// </summary>
    protected abstract JsonObject LaunchOf(JsonObject record);

    /// <summary>
    /// The launch of a read-only reviewer session of this CLI, with its files written into the job folder of
    /// <see cref="ReviewerSpec.Sid"/>; null: this CLI has no reviewer in a holder (the reviewer runs one-shot). The record
    /// keeps it with <c>launch_fixed</c>: every later start of the holder (a panel message, a continue) reuses it as is.
    /// </summary>
    public virtual JsonObject? ReviewerLaunch(ReviewerSpec spec) => null;

    /// <summary>
    /// The launch of an agent that speaks the Agent Client Protocol on stdio (<c>harness</c> <c>acp</c>);
    /// <paramref name="dialect"/> names its extensions and login in the holder.
    /// </summary>
    protected static JsonObject AcpLaunch(string dialect, IEnumerable<string> argv, string cwd, JsonObject env, string? model) => new()
    {
        ["harness"] = "acp",
        ["dialect"] = dialect,
        ["serve_argv"] = new JsonArray([.. argv.Select(a => (JsonNode?)a)]),
        ["cwd"] = cwd,
        ["env"] = env,
        ["model"] = model is { Length: > 0 } ? model : null,
        ["effort"] = null,
    };

    /// <summary>The record has a launch of its own (<c>launch_fixed</c>): a start does not build one from the record.</summary>
    public static bool FixedLaunch(JsonObject record) => Py.Truthy(record["launch_fixed"]) && record["launch"] is JsonObject;

    /// <summary>
    /// The agent takes a message in the middle of its turn (opencode, codex). False: a message to a running turn would wait for
    /// its end, so the dispatcher leaves an amendment to the inbox hook and the wake after the turn.
    /// </summary>
    public virtual bool SteersMidTurn => true;

    /// <summary>The first message of a new thread (a session without <c>thread_id</c>); by default the text itself.</summary>
    protected virtual string FirstMessage(JsonObject record, string text) => text;

    // a record field: the live holder was opened without a message on a session without a thread, so the next message
    // sent to it is the first message of the thread
    private const string FirstMessageDue = "first_message_due";

    /// <summary>
    /// A record field: the event log began in the format of the CLI (a session of <c>aiflow agent-host</c>) and goes on
    /// in the unified format (<see cref="MixedEvents"/>).
    /// </summary>
    public const string LegacyLog = "legacy_log";

    // a holder session has no command per turn and no TUI of aiflow
    public override IReadOnlyList<string> TurnArgs(JsonObject record, string prompt) => [];

    public override IReadOnlyList<string>? InteractiveArgs(JsonObject record) => null;

    /// <summary><c>aiflow session-events &lt;sid&gt; --follow</c>: the events of the session as text, read-only.</summary>
    public override IReadOnlyList<string> AttachCommand(string sid, bool running) =>
        [.. Seams.Aiflow() ?? ["aiflow"], "session-events", sid, "--follow"];

    protected override void Stamp(JsonObject record)
    {
        record["runner"] = Runner;
        record["format"] = HolderEvents.Format;
    }

    /// <summary>The holder of <paramref name="record"/> runs.</summary>
    public bool Live(JsonObject record) =>
        record["holder"] is JsonObject holder && Py.Int(holder["pid"]) is { } pid && Seams.Alive(pid);

    protected override (string? Sid, string Output) Turn(string sid, string prompt) => Send(sid, prompt, "queue");

    public override (string? Sid, string Output) Resume(string sessionId, string? prompt, LaunchSpec spec)
    {
        if (HostedSessions.Read(sessionId, Home) is null)
        {
            return (null, Lang.L($"нет сессии {sessionId}", $"there is no session {sessionId}"));
        }

        HostedSessions.Update(sessionId, r => Apply(r, spec), Home);
        return prompt is null ? Continue(sessionId, refuseRunning: false) : Send(sessionId, prompt, "queue");
    }

    /// <summary>
    /// A message of the user (<paramref name="source"/> <c>queue</c>, <c>panel</c>): to a live holder at once, else a
    /// new holder with the message as its first turn.
    /// </summary>
    public (string? Sid, string Output) Send(string sid, string text, string source)
    {
        if (HostedSessions.Read(sid, Home) is not { } record)
        {
            return (null, Lang.L($"нет сессии {sid}", $"there is no session {sid}"));
        }

        if (Live(record))
        {
            // a holder opened without a message on a session without a thread: its first message opens the thread (agy
            // names the conversation at start, so the thread id of the record does not tell it)
            var first = Py.Truthy(record[FirstMessageDue]);
            if (first)
            {
                text = FirstMessage(record, text);
            }

            var reply = Call(record, new JsonObject { ["cmd"] = "send", ["text"] = text, ["source"] = source });
            if (!Ok(reply))
            {
                return (null, ErrorOf(reply)); // the flag stays: the next message is still the first one
            }

            if (first)
            {
                HostedSessions.Update(sid, r => r[FirstMessageDue] = null, Home);
            }

            return (sid, string.Empty);
        }

        return Start(record, text, source);
    }

    /// <summary>The answer to the pending ask <paramref name="askId"/>: <c>once</c>, <c>always</c>, <c>reject</c> or labels.</summary>
    public (bool Ok, string? Error) Answer(string sid, string askId, JsonNode? reply, string? text)
    {
        if (HostedSessions.Read(sid, Home) is not { } record || !Live(record))
        {
            return (false, Lang.L("сессия не ждёт ответа", "the session does not wait for an answer"));
        }

        var command = new JsonObject { ["cmd"] = "answer", ["ask_id"] = askId, ["reply"] = reply?.DeepClone() };
        if (text is { Length: > 0 })
        {
            command["text"] = text;
        }

        var answer = Call(record, command);
        return Ok(answer) ? (true, null) : (false, ErrorOf(answer));
    }

    /// <summary>Ends the running turn; the session stays open.</summary>
    public (bool Ok, string? Error) Interrupt(string sid)
    {
        if (HostedSessions.Read(sid, Home) is not { } record || !Live(record))
        {
            return (false, Lang.L("у сессии нет идущего хода", "the session has no running turn"));
        }

        var reply = Call(record, new JsonObject { ["cmd"] = "interrupt" });
        return Ok(reply) ? (true, null) : (false, ErrorOf(reply));
    }

    /// <summary>
    /// The compaction threshold of this session in tokens: a live holder takes it for the next turn end, else it goes into
    /// the record and the next holder reads it there.
    /// </summary>
    public (bool Ok, string? Error) Window(string sid, long tokens)
    {
        if (HostedSessions.Read(sid, Home) is not { } record)
        {
            return (false, Lang.L($"нет сессии {sid}", $"there is no session {sid}"));
        }

        if (!Py.Truthy(record["compact"]))
        {
            return (false, Lang.L("порог сжатия этой сессии задаёт сам CLI",
                "the CLI itself sets the compaction threshold of this session"));
        }

        if (Live(record))
        {
            var reply = Call(record, new JsonObject { ["cmd"] = "window", ["tokens"] = tokens });
            return Ok(reply) ? (true, null) : (false, ErrorOf(reply));
        }

        HostedSessions.Update(sid, r =>
        {
            r["window"] = tokens;
            r["window_source"] = "session";
        }, Home);
        return (true, null);
    }

    /// <summary>
    /// Opens a closed, stopped or failed session again without a turn: a holder on the same thread, status idle. With
    /// <paramref name="refuseRunning"/> a session whose turn runs is an error; an open idle one is left as it is.
    /// </summary>
    public (string? Sid, string Output) Continue(string sid, bool refuseRunning = true)
    {
        if (HostedSessions.Read(sid, Home) is not { } record)
        {
            return (null, Lang.L($"нет сессии {sid}", $"there is no session {sid}"));
        }

        if (Live(record))
        {
            return refuseRunning && Py.AsString(record["status"]) is HostedSessions.Running or HostedSessions.Waiting
                ? (null, Lang.L("ход сессии ещё идёт", "a turn of the session is still running"))
                : (sid, string.Empty);
        }

        return Start(record, null, null);
    }

    /// <summary>Closes the live holder of the session (the session stays, a later message opens it again).</summary>
    public (bool Ok, string? Error) Close(string sid)
    {
        if (HostedSessions.Read(sid, Home) is not { } record || !Live(record))
        {
            return (true, null);
        }

        var reply = Call(record, new JsonObject { ["cmd"] = "close" });
        return Ok(reply) ? (true, null) : (false, ErrorOf(reply));
    }

    public override bool Stop(string sid)
    {
        if (HostedSessions.Read(sid, Home) is not { } record)
        {
            return false;
        }

        var pids = new[] { Py.Int((record["holder"] as JsonObject)?["pid"]), Py.Int(record["pid"]), Py.Int(record["server_pid"]) };
        foreach (var pid in pids.OfType<long>().Distinct())
        {
            if (Seams.Alive(pid))
            {
                Seams.Kill(pid);
            }
        }

        HostedSessions.Update(sid, r =>
        {
            r["status"] = HostedSessions.Stopped;
            r["holder"] = null;
            r["server_pid"] = null;
            r["waiting_for"] = null;
        }, Home);
        return true;
    }

    // a new holder for the record: the launch and the first message into the record, then the holder
    private (string? Sid, string Output) Start(JsonObject current, string? prompt, string? source)
    {
        var sid = Py.Str(current["sid"]);
        if (TurnError(current) is { } turnError)
        {
            return (null, turnError);
        }

        var (exe, holderError) = Seams.Holder is { } holder ? holder(Home) : HolderInstall.Ensure(Home);
        if (exe is null)
        {
            return (null, holderError ?? Lang.L("нет программы aiflow-holder", "the aiflow-holder program is missing"));
        }

        JsonObject launch;
        if (FixedLaunch(current))
        {
            // a reviewer: its launch and files were made for it, the session files of the CLI are never written
            launch = (JsonObject)current["launch"]!.DeepClone();
        }
        else
        {
            try
            {
                Prepare(current);
                launch = LaunchOf(current);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return (null, Lang.L("не удалось записать файлы сессии: ", "could not write the files of the session: ") + e.Message);
            }
            catch (AiflowError e)
            {
                return (null, e.Message);
            }
        }

        launch["harness"] ??= "opencode";
        launch["idle_minutes"] = IdleMinutes();
        // a holder that closed before its first message can leave a thread id, but the thread has no message yet
        var threadless = Py.AsString(current["thread_id"]) is not { Length: > 0 } || Py.Truthy(current[FirstMessageDue]);
        if (prompt is not null && threadless)
        {
            prompt = FirstMessage(current, prompt);
        }

        // the log of an older session in the format of its CLI: the holder goes on after its turns
        var legacyTurns = !HolderEvents.IsFormat(current) && File.Exists(HostedSessions.EventLog(sid, Home))
            ? HostedSessions.Events(sid, Home).Count(e => Py.AsString(e["aiflow"]) == "turn")
            : (int?)null;
        var record = HostedSessions.Update(sid, r =>
        {
            if (legacyTurns is not null && !HolderEvents.IsFormat(r))
            {
                r[LegacyLog] = true;
            }

            Stamp(r);
            r[FirstMessageDue] = prompt is null && threadless ? true : null;
            r["launch"] = launch;
            r["pending_prompt"] = prompt;
            r["pending_source"] = source;
            r["status"] = prompt is null ? HostedSessions.Idle : HostedSessions.Running;
            r["error"] = null;
            r["waiting_for"] = null;
            r["holder"] = null;
            r["pid"] = null;
            if (prompt is not null)
            {
                r["turn_at"] = Time.Iso();
                r["ended_at"] = null;
            }
        }, Home);
        if (record is null)
        {
            return (null, Lang.L("нет такой сессии", "there is no such session"));
        }

        if (legacyTurns is { } turns)
        {
            // the holder takes seq and turn from the last line of the log: its turns follow the old ones
            HostedSessions.Append(sid, PyJson.Line(new JsonObject
            {
                ["v"] = 1,
                ["seq"] = 1,
                ["at"] = Time.Iso(),
                ["turn"] = turns,
                ["kind"] = "system",
                ["code"] = "format",
                ["text"] = Lang.L("сессия продолжается в держателе сессий", "the session goes on in the session holder"),
            }), Home);
        }

        var pid = Seams.Spawn([exe, "--home", Home, "--sid", sid], Py.Str(record["cwd"]), HostedSessions.Dir(Home));
        HostedSessions.Update(sid, r =>
        {
            if (pid is null)
            {
                r["status"] = HostedSessions.Failed;
                r["error"] = Lang.L("держатель сессии не запустился", "the session holder did not start");
                r[FirstMessageDue] = threadless ? true : null; // the message did not reach the agent
            }
            else if (!Py.Truthy(r["pid"]))
            {
                r["pid"] = pid; // the holder writes its own pid when it is up
            }
        }, Home);
        return pid is null ? (null, Lang.L("держатель сессии не запустился", "the session holder did not start")) : (sid, string.Empty);
    }

    /// <summary>The minutes after which an idle holder of this project closes (<see cref="IdleSetting"/>).</summary>
    public int IdleMinutes()
    {
        try
        {
            return (int)(Py.Int(new Store(Root, home: Seams.Home).Config()[IdleSetting]) ?? DefaultIdleMinutes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or AiflowError)
        {
            return DefaultIdleMinutes;
        }
    }

    private JsonObject Call(JsonObject record, JsonObject command) =>
        (Seams.Channel ?? ((r, c) => HolderChannel.Call(r, c)))(record, command);

    private static bool Ok(JsonObject reply) => reply["ok"] is JsonValue v && v.GetValueKind() == JsonValueKind.True;

    private static string ErrorOf(JsonObject reply) =>
        Py.AsString(reply["error"]) ?? Lang.L("держатель не принял команду", "the holder refused the command");
}
