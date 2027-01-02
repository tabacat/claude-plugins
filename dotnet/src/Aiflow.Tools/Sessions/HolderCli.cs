using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools.Holder;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// An agent CLI whose sessions run in <c>takt-holder</c>: one detached holder per session owns the CLI's own server
/// (opencode, codex) or its stdio process (agy, Cursor CLI, Qwen Code, Claude Code; <c>launch.harness</c> names which),
/// writes the unified event log (<see cref="HolderEvents"/>) and the status into the record, and takes commands over its
/// channel (<see cref="HolderChannel"/>). The service writes <c>launch</c> (what the holder starts), the claim of the
/// start and the messages for it (<see cref="HolderStart"/>); the holder writes <c>holder</c> once the agent has accepted
/// those messages, <c>server_pid</c>, <c>status</c> (with <c>waiting</c> and <c>waiting_for</c>), <c>thread_id</c>,
/// <c>turn_at</c>, <c>ended_at</c> and <c>error</c>. A message to a live holder goes into its session at once (also
/// mid-turn; while the session waits for an answer, the message answers it); during a start it joins the messages of the
/// record; to a session without a holder it starts one on the same thread, but while the usage limit is not reset a
/// message of the user only joins those that wait (<see cref="HolderStart.SendAt"/>). An idle holder closes itself after
/// <c>session_idle_minutes</c>.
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
    /// What the holder starts for the session of <paramref name="record"/>: <c>harness</c> (<c>adapter</c> or
    /// <c>acp</c>, default <c>adapter</c>), <c>cwd</c>, <c>env</c>, <c>model</c>, <c>effort</c>, and what the harness
    /// needs (<c>adapter_argv</c> or <c>serve_argv</c> / <c>acp</c>); an <see cref="AiflowError"/> says why it cannot.
    /// <see cref="Start"/> adds <c>idle_minutes</c>, and for the harness <c>acp</c> the server of a run
    /// (<c>mcp_servers</c>).
    /// </summary>
    protected abstract JsonObject LaunchOf(JsonObject record);

    /// <summary>
    /// The launch of a read-only reviewer session of this CLI, with its files written into the job folder of
    /// <see cref="ReviewerSpec.Sid"/>; null: this CLI has no reviewer in a holder (the reviewer runs one-shot). The record
    /// keeps it with <c>launch_fixed</c>: every later start of the holder (a panel message, a continue) reuses it as is.
    /// </summary>
    public virtual JsonObject? ReviewerLaunch(ReviewerSpec spec) => null;

    /// <summary>
    /// Builds the reviewer launch via <see cref="ReviewerLaunch"/> and, when the project configures <c>gh_account</c>,
    /// writes the <c>gh</c> shim into <c>&lt;jobDir&gt;/bin</c> and prepends it to <c>launch.env.PATH</c>.
    /// </summary>
    public JsonObject? PrepareReviewerLaunch(ReviewerSpec spec)
    {
        var launch = ReviewerLaunch(spec);
        if (launch is null)
        {
            return null;
        }

        if (PrepareGhShim(spec.Sid, spec.Cwd) is { } binDir)
        {
            if (launch["env"] is not JsonObject env)
            {
                env = [];
                launch["env"] = env;
            }

            PrependGhShimPath(env, binDir);
        }

        return launch;
    }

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

    // the servers as `session/new` of the Agent Client Protocol takes them; it has no time limit of a call
    private static JsonArray AcpServers(RunServer server) => new(new JsonObject
    {
        ["name"] = AgentRun.Server,
        ["command"] = server.Argv[0],
        ["args"] = server.Args(),
        ["env"] = new JsonArray([.. server.Env.Select(e => (JsonNode?)new JsonObject { ["name"] = e.Key, ["value"] = e.Value })]),
    });

    /// <summary>The record has a launch of its own (<c>launch_fixed</c>): a start does not build one from the record.</summary>
    public static bool FixedLaunch(JsonObject record) => JsonRead.Truthy(record["launch_fixed"]) && record["launch"] is JsonObject;

    /// <summary>
    /// The agent takes a message in the middle of its turn (opencode, codex, agy). False: a message to a running turn would wait for
    /// its end, so the dispatcher leaves an amendment to the inbox hook and the wake after the turn.
    /// </summary>
    public virtual bool SteersMidTurn => true;

    /// <summary>
    /// A record field: the event log began in the format of the CLI (a session of <c>aiflow agent-host</c>) and goes on
    /// in the unified format (<see cref="MixedEvents"/>).
    /// </summary>
    public const string LegacyLog = "legacy_log";

    // a holder session has no command per turn and no TUI of aiflow
    public override IReadOnlyList<string> TurnArgs(JsonObject record, string prompt) => [];

    public override IReadOnlyList<string>? InteractiveArgs(JsonObject record) => null;

    /// <summary>
    /// <c>takt session-events &lt;sid&gt; --chat</c>: the events of the session as text, and the lines typed go to it.
    /// </summary>
    public override IReadOnlyList<string> AttachCommand(string sid, bool running) =>
        [.. Seams.Aiflow() ?? ["takt"], "session-events", sid, "--chat"];

    protected override void Stamp(JsonObject record)
    {
        record["runner"] = Runner;
        record["format"] = HolderEvents.Format;
    }

    /// <summary>The holder of <paramref name="record"/> runs.</summary>
    public bool Live(JsonObject record) =>
        record["holder"] is JsonObject holder && JsonRead.Int(holder["pid"]) is { } pid && Seams.Alive(pid);

    /// <summary>A holder of <paramref name="record"/> is being started: it takes the messages from the record.</summary>
    public bool Starting(JsonObject record) => !Live(record) && HolderStart.Valid(record, Seams.Alive);

    protected override (string? Sid, string Output) Turn(string sid, string prompt) => Send(sid, prompt, "queue");

    // the coordinators: the chat is ready without a turn of the model
    protected override (string? Sid, string Output) OpenIdle(string sid) => Continue(sid, refuseRunning: false);

    public override (string? Sid, string Output) Resume(string sessionId, string? prompt, LaunchSpec spec)
    {
        if (HostedSessions.Read(sessionId, Home) is { } known && SessionRun.Mismatch(known, spec.Run) is { } mismatch)
        {
            return (null, mismatch);
        }

        try
        {
            if (HostedSessions.Update(sessionId, r => Apply(r, spec), Home, Seams.LockWaitSeconds) is null)
            {
                return (null, Lang.L($"нет сессии {sessionId}", $"there is no session {sessionId}"));
            }
        }
        catch (AiflowError e)
        {
            return (null, e.Message);
        }

        return prompt is null ? Continue(sessionId, refuseRunning: false) : Send(sessionId, prompt, "queue");
    }

    /// <summary>
    /// A message of the user (<paramref name="source"/> <c>queue</c>, <c>panel</c>): to a live holder at once, to a holder
    /// that is being started through the record, else a new holder with the message in its first turn. While the usage limit
    /// is not reset, a message of the panel waits in the record and starts nothing.
    /// </summary>
    public (string? Sid, string Output) Send(string sid, string text, string source) =>
        Open(sid, new PendingMessage(HolderStart.NewId(), text, source), refuseRunning: false);

    /// <summary>
    /// An amendment of the task, a message of the queue that leaves an open question of the agent open and waits for its end.
    /// <c>Held</c>: the message with the id <c>Id</c> waits in the record, and <see cref="HolderStart.StateOf"/> tells later
    /// what became of it. False: the agent has it; so says also a holder of an older aiflow, which withdraws the question.
    /// </summary>
    public (string? Sid, string Output, string Id, bool Held) SendAmendment(string sid, string text)
    {
        var message = new PendingMessage(HolderStart.NewId(), text, "queue", WithAnswer: true);
        var (sent, output) = Open(sid, message, refuseRunning: false, out var held);
        if (sent is null && HostedSessions.Read(sid, Home) is { } record && HolderStart.StateOf(record, message.Id) == WaitState.Waits)
        {
            return (sid, string.Empty, message.Id, true); // only the reply is lost: a second send would give it twice
        }

        return (sent, output, message.Id, held);
    }

    /// <summary>
    /// The messages that wait go to the agent at once: a live holder withdraws the open question or stops the turn for them,
    /// without one the session is continued.
    /// </summary>
    public (string? Sid, string Output) SendNow(string sid)
    {
        if (HostedSessions.Read(sid, Home) is not { } record || !Live(record))
        {
            return Continue(sid);
        }

        var reply = Call(record, new JsonObject { ["cmd"] = "send_now" });
        if (Ok(reply))
        {
            return (sid, string.Empty);
        }

        if ((JsonRead.AsString(reply["error"]) ?? string.Empty).StartsWith("unknown command", StringComparison.Ordinal) && HolderStart.AnyWaits(record))
        {
            // a holder of an older aiflow: the end of the turn also closes the question, and the messages start the next turn
            var (stopped, error) = Interrupt(sid);
            return stopped ? (sid, string.Empty) : (null, error ?? string.Empty);
        }

        return (null, ErrorOf(reply));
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

    /// <summary>Takes back a message of the user that waits for a pause of the agent; returns its text.</summary>
    public (string? Text, string? Error) Unsend(string sid, string id)
    {
        if (HostedSessions.Read(sid, Home) is { } record && Live(record))
        {
            var reply = Call(record, new JsonObject { ["cmd"] = "unsend", ["id"] = id });
            return Ok(reply) ? (JsonRead.Str(reply["text"]), null) : (null, ErrorOf(reply));
        }

        PendingMessage? message = null;
        try
        {
            HostedSessions.UpdateIf(sid, r => !Live(r) && (message = HolderStart.Remove(r, id)) is not null, Home,
                Seams.LockWaitSeconds);
        }
        catch (AiflowError e)
        {
            return (null, e.Message);
        }

        return message is null
            ? (null, Lang.L("сообщение уже у агента", "the agent has this message already"))
            : (message.Text, null);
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

        if (!JsonRead.Truthy(record["compact"]))
        {
            return (false, Lang.L("порог сжатия этой сессии задаёт сам CLI",
                "the CLI itself sets the compaction threshold of this session"));
        }

        if (Live(record))
        {
            var reply = Call(record, new JsonObject { ["cmd"] = "window", ["tokens"] = tokens });
            return Ok(reply) ? (true, null) : (false, ErrorOf(reply));
        }

        try
        {
            HostedSessions.Update(sid, r =>
            {
                r["window"] = tokens;
                r["window_source"] = "session";
            }, Home, Seams.LockWaitSeconds);
        }
        catch (AiflowError e)
        {
            return (false, e.Message);
        }

        return (true, null);
    }

    /// <summary>
    /// The model and the effort of this session from its next turn on (empty: the default of the CLI), whatever the
    /// project settings say later. Only when idle or waiting for a user reply: during a turn, a compaction or a start it is refused
    /// and nothing is interrupted. A CLI takes its model at the start, so a live holder is closed first; none is started
    /// here, the next message starts it on the same thread. <paramref name="why"/>: what the feed says about that close.
    /// </summary>
    public (bool Ok, string? Error) Model(string sid, string model, string effort, string why)
    {
        if (HostedSessions.Read(sid, Home) is not { } record)
        {
            return (false, NoSession(sid));
        }

        if (AtWork(record, allowWaiting: true))
        {
            return (false, AtWorkError());
        }

        if ((JsonRead.AsString(record["model"]) ?? string.Empty) == model && (JsonRead.AsString(record["effort"]) ?? string.Empty) == effort)
        {
            return (true, null);
        }

        if (CloseIdle(sid, record, why, AtWorkError(), allowWaiting: true) is { } refused)
        {
            return (false, refused);
        }

        var written = false;
        try
        {
            // a message may have started a new holder since: it already runs with the old model
            record = HostedSessions.UpdateIf(sid, r =>
            {
                if (Live(r) || AtWork(r, allowWaiting: true))
                {
                    return false;
                }

                Set(r, "model", model);
                Set(r, "effort", effort);
                r["model_source"] = "session";
                if (JsonRead.AsString(r["status"]) == HostedSessions.Waiting)
                {
                    r["status"] = HostedSessions.Idle;
                    r["waiting_for"] = null;
                }

                HolderStart.EndWait(r);
                return written = true;
            }, Home, Seams.LockWaitSeconds);
        }
        catch (AiflowError e)
        {
            return (false, e.Message);
        }

        return written ? (true, null) : (false, record is null ? NoSession(sid) : AtWorkError());
    }

    private static void Set(JsonObject r, string key, string? value)
    {
        if (value is { Length: > 0 })
        {
            r[key] = value;
        }
        else
        {
            r.Remove(key);
        }
    }

    /// <summary>Why a new session cannot start on this CLI; null: it can.</summary>
    public string? StartError() => LaunchError();

    /// <summary>
    /// The record of a session that goes on with the chat of <paramref name="old"/>, a session of another CLI: like that of
    /// a launch with <paramref name="spec"/>, whose model and effort are the choice of the user for this chat, but nothing
    /// starts. The first message does it, and brings the conversation along (<see cref="Handover"/>).
    /// </summary>
    public (string? Sid, string Output) Receive(JsonObject old, LaunchSpec spec)
    {
        var record = NewRecord(spec, spec.Cwd ?? Root);
        var sid = JsonRead.Str(record["sid"]);
        Set(record, "model", spec.Model);
        Set(record, "effort", spec.Effort);
        record["model_source"] = "session";
        Set(record, "previous", HostedSessions.Past(JsonRead.Str(old["sid"]), Home));
        try
        {
            Directory.CreateDirectory(HostedSessions.JobDir(sid, Home));
            if (Handover.Write(old, sid, Home) is { } handover)
            {
                record[Handover.Field] = handover;
            }

            HostedSessions.Write(record, Home);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Rm(sid);
            return (null, Lang.L("не удалось записать файлы сессии: ", "could not write the files of the session: ") + e.Message);
        }

        return (sid, string.Empty);
    }

    /// <summary>
    /// Why the chat of the session cannot go to another CLI now: the agent is at work, or a message waits for it, which
    /// would stay behind. Never for a session of a run: its rights belong to this CLI. Null: it can.
    /// </summary>
    public string? LeaveError(string sid) =>
        HostedSessions.Read(sid, Home) is { } record ? LeaveError(record) : NoSession(sid);

    /// <summary>Why the chat of the session can never go to another CLI; null: it is not a session of a run.</summary>
    public string? BoundError(string sid) => HostedSessions.Read(sid, Home) is { } record ? BoundError(record) : null;

    private static string? BoundError(JsonObject record) => SessionRun.Of(record) is null ? null
        : Lang.L("харнесс агента плагина не меняется: его права и инструменты заданы при запуске",
            "the harness of an agent of a plugin does not change: its rights and tools are set at the start");

    private string? LeaveError(JsonObject record) =>
        BoundError(record) is { } bound ? bound
        : AtWork(record, allowWaiting: true) ? Lang.L("агент сейчас работает: харнесс меняется только между ходами",
            "the agent is at work: the harness changes only between turns")
        : HolderStart.AnyWaits(record) ? Lang.L("сообщение ещё ждёт отправки: отзовите его или продолжите сессию",
            "a message still waits to be sent: take it back or continue the session")
        : null;

    /// <summary>
    /// Closes the idle or waiting holder of a session whose chat goes to another CLI; the error, null: no holder is left.
    /// <paramref name="why"/>: what the feed says about the close.
    /// </summary>
    public string? CloseToLeave(string sid, string why)
    {
        if (HostedSessions.Read(sid, Home) is not { } record)
        {
            return NoSession(sid);
        }

        return LeaveError(record) ?? CloseIdle(sid, record, why, LeaveBusyError(), allowWaiting: true);
    }

    /// <summary>
    /// Marks the session stopped: its chat goes on in another one. Refused, with the error, when a message came or a holder
    /// started since <see cref="CloseToLeave"/>.
    /// </summary>
    public string? Retire(string sid)
    {
        string? late = null;
        try
        {
            var record = HostedSessions.UpdateIf(sid, r =>
            {
                late = LeaveError(r) ?? (Live(r) ? LeaveBusyError() : null);
                if (late is not null)
                {
                    return false;
                }

                HolderStart.Clear(r);
                r["status"] = HostedSessions.Stopped;
                r["holder"] = null;
                r["server_pid"] = null;
                r["waiting_for"] = null;
                return true;
            }, Home, Seams.LockWaitSeconds);
            return record is null ? NoSession(sid) : late;
        }
        catch (AiflowError e)
        {
            return e.Message;
        }
    }

    private static string LeaveBusyError() => Lang.L("сессия только что получила сообщение: дождитесь ответа и повторите",
        "the session has just got a message: wait for the answer and try again");

    /// <summary>
    /// The user changed the message of the stopped turn number <paramref name="turn"/>: <paramref name="text"/> takes its
    /// place. When the agent can forget the old message, a new holder opens the conversation before it (an idle holder is
    /// closed first), with a note of the files that the old turn changed. Else the text goes as a correction, to a live
    /// holder at once. Refused, and nothing is sent, when the agent is at work, another turn has begun since or another
    /// message waits for the next turn.
    /// </summary>
    public (string? Sid, string Output) Edit(string sid, long turn, string text)
    {
        if (HostedSessions.Read(sid, Home) is not { } record)
        {
            return (null, NoSession(sid));
        }

        if (EditError(record, turn) is { } early)
        {
            return (null, early);
        }

        var canRewind = record["rewind"] is null || JsonRead.Truthy(record["rewind"]);
        var rewind = canRewind && HolderStart.Edit(record)!.Ref is not null;
        if (!rewind && Live(record))
        {
            var reply = Call(record, new JsonObject
            {
                ["cmd"] = "send",
                ["text"] = text,
                ["source"] = "panel",
                ["edits"] = new JsonObject { ["turn"] = turn },
            });
            return Ok(reply) ? (sid, string.Empty) : (null, JsonRead.Truthy(reply["busy"]) ? EditAtWorkError() : ErrorOf(reply));
        }

        if (CloseIdle(sid, record, Lang.L("Сообщение изменено", "The message was changed"), EditAtWorkError()) is { } refused)
        {
            return (null, refused);
        }

        var (ready, error) = Prepare(sid, record);
        if (ready is null)
        {
            return (null, error);
        }

        var note = rewind ? RewindNote(HostedSessions.Events(sid, Home), turn) : null;
        var claim = HolderStart.NewId();
        PendingMessage? message = null;
        try
        {
            // a message may have started a turn since: the edit must not go after it
            string? late = null;
            record = HostedSessions.UpdateIf(sid, r =>
            {
                late = Live(r) ? EditAtWorkError() : EditError(r, turn);
                if (late is not null)
                {
                    return false;
                }

                var edits = HolderStart.Edit(r)!;
                var effectiveEdits = canRewind ? edits : edits with { Ref = null };
                message = new PendingMessage(HolderStart.NewId(), text, "panel", effectiveEdits.Ref is null ? null : note, effectiveEdits);
                // only earlier edits of this turn wait here (`EditError`), left by a start or a holder that has failed
                r["queued"] = new JsonArray();
                HolderStart.SetPending(r, []);
                Claim(r, ready, claim, message);
                return true;
            }, Home, Seams.LockWaitSeconds);
            if (record is null || late is not null)
            {
                return (null, late ?? NoSession(sid));
            }
        }
        catch (AiflowError e)
        {
            return (null, e.Message);
        }

        return Spawn(record, ready, claim, message);
    }

    // why the message of this turn cannot be changed now; null: it can
    private string? EditError(JsonObject record, long turn) =>
        AtWork(record) ? EditAtWorkError()
        : HolderStart.Edit(record)?.Turn != turn
            ? Lang.L("это сообщение уже нельзя изменить: после него в разговоре был другой ход",
                "this message cannot be changed any more: another turn came after it")
        : HolderStart.AnotherWaits(record, turn)
            ? Lang.L("после этого сообщения уже ждёт отправки другое: отзовите его или продолжите сессию",
                "another message already waits to be sent after this one: take it back or continue the session")
        : null;

    private static string EditAtWorkError() => Lang.L("агент сейчас работает: сообщение можно изменить после остановки ответа",
        "the agent is at work: a message can be changed after its answer is stopped");

    // the paths that a note names; the agent sees the rest in git
    private const int NotedFiles = 30;

    // the tools whose changes of files are not in the log: commands and subagents
    private static readonly HashSet<string> Opaque = new(["bash", "shell", "powershell", "agent", "task"], StringComparer.OrdinalIgnoreCase);

    // what the agent must know of the work it forgets: the files of the turn, and of the versions it replaced itself, are
    // still changed on disk; null: there is nothing to say
    private static string? RewindNote(IEnumerable<JsonObject> events, long turn)
    {
        var log = events.Where(e => JsonRead.AsString(e["kind"]) is "turn_start" or "tool").ToList();
        var edits = log.Where(e => JsonRead.AsString(e["kind"]) == "turn_start" && JsonRead.Int(e["replaces"]) is not null)
            .ToLookup(e => JsonRead.Int(e["turn"]), e => (Turn: JsonRead.Int(e["replaces"])!.Value, Rewound: JsonRead.Truthy(e["rewound"])));
        var first = turn;
        while (edits[first].FirstOrDefault() is { Rewound: true } earlier && earlier.Turn < first)
        {
            first = earlier.Turn;
        }

        // the forgotten message was itself a correction: the agent still has the message before it
        var corrects = edits[first].Any(e => !e.Rewound);

        var tools = log.Where(e => JsonRead.AsString(e["kind"]) == "tool" && JsonRead.Int(e["turn"]) >= first).ToList();
        var paths = tools.SelectMany(e => (e["diff"] as JsonArray ?? []).OfType<JsonObject>())
            .Select(d => JsonRead.AsString(d["path"])).OfType<string>().Where(p => p.Length > 0).Distinct().ToList();
        var opaque = tools.Exists(e => Opaque.Contains(JsonRead.AsString(e["name"]) ?? string.Empty));
        var lines = new List<string>();
        if (corrects)
        {
            lines.Add("[takt] This message replaces the user's previous message, whose answer they stopped. Follow this version instead of that one.");
        }

        if (paths.Count > 0 || opaque)
        {
            lines.Add("[takt] An earlier version of this message and the work on it were removed from the conversation. "
                + "The changes of files that this work made are still on disk" + (paths.Count > 0 ? ":" : "."));
        }

        lines.AddRange(paths.Take(NotedFiles).Select(p => "- " + p));
        if (paths.Count > NotedFiles)
        {
            lines.Add($"- and {paths.Count - NotedFiles} more");
        }

        if (opaque)
        {
            lines.Add("It also ran commands or subagents, which may have changed more.");
        }

        return lines.Count > 0 ? string.Join("\n", lines) : null;
    }

    // closes a live holder that does nothing (or waits on a user reply when `allowWaiting` is true), and waits until it
    // has left the record; the error, null: no holder is left. `why`: what the feed says about the close; `atWork`: the
    // error for a holder that is busy
    private string? CloseIdle(string sid, JsonObject record, string why, string atWork, bool allowWaiting = false)
    {
        if (!Live(record))
        {
            return null;
        }

        var command = new JsonObject { ["cmd"] = "close", ["if_idle"] = true, ["why"] = why };
        if (allowWaiting)
        {
            command["allow_waiting"] = true;
        }

        var reply = Call(record, command);
        if (!Ok(reply))
        {
            return JsonRead.Truthy(reply["busy"]) ? atWork : ErrorOf(reply);
        }

        // the reply comes before the end: the holder still stops the agent and then leaves the record
        var waited = Stopwatch.StartNew();
        while (HostedSessions.Read(sid, Home) is { } closing && Live(closing))
        {
            if (waited.Elapsed.TotalSeconds >= Seams.CloseWaitSeconds)
            {
                return Lang.L("сессия ещё закрывается, повторите", "the session is still closing, try again");
            }

            Thread.Sleep(50);
        }

        return null;
    }

    // a turn, a question (unless `allowWaiting`), a compaction or a start of the holder is in progress
    private bool AtWork(JsonObject record, bool allowWaiting = false) =>
        (JsonRead.AsString(record["status"]) is HostedSessions.Running || (!allowWaiting && JsonRead.AsString(record["status"]) == HostedSessions.Waiting))
        || (Live(record) && JsonRead.Truthy(record["compacting"])) || Starting(record);

    private static string AtWorkError() => Lang.L("агент сейчас работает: модель меняется только между ходами",
        "the agent is at work: the model changes only between turns");

    private static string NoSession(string sid) => Lang.L($"нет сессии {sid}", $"there is no session {sid}");

    /// <summary>
    /// Opens a closed, stopped or failed session again: a holder on the same thread, status idle, or a turn with the
    /// messages that the last holder did not deliver, also before the usage limit is reset. With <paramref name="refuseRunning"/> a session whose turn runs is an
    /// error; an open idle one is left as it is.
    /// </summary>
    public (string? Sid, string Output) Continue(string sid, bool refuseRunning = true) => Open(sid, null, refuseRunning);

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

        var pids = new[] { JsonRead.Int((record["holder"] as JsonObject)?["pid"]), JsonRead.Int(record["pid"]), JsonRead.Int(record["server_pid"]) };
        // first the record: the end of the holder is then not a crash, and one that is being started finds no claim and
        // ends without a turn
        var stopped = HostedSessions.TryUpdate(sid, r =>
        {
            HolderStart.Clear(r);
            r["status"] = HostedSessions.Stopped;
            r["holder"] = null;
            r["server_pid"] = null;
            r["waiting_for"] = null;
        }, Home, Seams.LockWaitSeconds) is not null;
        foreach (var pid in pids.OfType<long>().Distinct())
        {
            if (Seams.Alive(pid))
            {
                Seams.Kill(pid);
            }
        }

        return stopped;
    }

    private enum Found
    {
        /// <summary>No holder, and the launch of one is not made yet.</summary>
        Nothing,
        Holder,
        Start,

        /// <summary>No holder: the claim of a new one is in the record now.</summary>
        Claimed,

        /// <summary>No holder, and the usage limit is not reset: the message waits in the record.</summary>
        Limit,

        /// <summary>A moved chat without a message for its new agent: the session is idle, the first message starts it.</summary>
        Early,
    }

    // what a holder start needs; made before the claim, because it takes time and writes files
    private sealed record Prepared(string Exe, JsonObject Launch, int? LegacyTurns);

    // delivers the message (null: only opens the session): one locked change of the record decides whether it goes to the
    // holder, to a start in progress or to a new holder
    private (string? Sid, string Output) Open(string sid, PendingMessage? message, bool refuseRunning) =>
        Open(sid, message, refuseRunning, out _);

    // `held`: the message waits in the record, the agent has not accepted it yet
    private (string? Sid, string Output) Open(string sid, PendingMessage? message, bool refuseRunning, out bool held)
    {
        held = false;
        Prepared? ready = null;
        var claim = HolderStart.NewId();
        while (true)
        {
            var found = Found.Nothing;
            JsonObject? record;
            try
            {
                record = HostedSessions.UpdateIf(sid, r =>
                {
                    found = Live(r) ? Found.Holder : Starting(r) ? Found.Start : Limited(r) ? Found.Limit : Early(r) ? Found.Early : ready is null ? Found.Nothing : Found.Claimed;
                    if (found == Found.Early)
                    {
                        r["status"] = HostedSessions.Idle;
                        r["error"] = null;
                        r.Remove(HostedSessions.CrashedMark);
                        return true;
                    }

                    if (found == Found.Claimed)
                    {
                        Claim(r, ready!, claim, message);
                        return true;
                    }

                    if (found is not (Found.Start or Found.Limit) || message is null)
                    {
                        return false;
                    }

                    HolderStart.SetPending(r, [.. HolderStart.Pending(r), message]);
                    if (found == Found.Start && JsonRead.AsString(r["status"]) == HostedSessions.Idle)
                    {
                        Working(r); // the start was without a turn
                    }

                    return true;
                }, Home, Seams.LockWaitSeconds);
            }
            catch (AiflowError e)
            {
                return (null, e.Message);
            }

            if (record is null)
            {
                return (null, Lang.L($"нет сессии {sid}", $"there is no session {sid}"));
            }

            switch (found)
            {
                case Found.Claimed:
                    held = message is not null;
                    return Spawn(record, ready!, claim, message);
                case Found.Nothing:
                    (ready, var error) = Prepare(sid, record);
                    if (ready is null)
                    {
                        return (null, error);
                    }

                    continue;
                case Found.Holder when message is not null:
                    // the lock is free: the holder writes the record while it takes the message
                    var command = new JsonObject { ["cmd"] = "send", ["text"] = message.Text, ["source"] = message.Source };
                    if (message.WithAnswer)
                    {
                        command["id"] = message.Id;
                        command["with_answer"] = true;
                    }

                    var reply = Call(record, command);
                    held = JsonRead.Truthy(reply["held"]);
                    return Ok(reply) ? (sid, string.Empty) : (null, ErrorOf(reply));
                default:
                    held = message is not null;
                    return message is null && refuseRunning && JsonRead.AsString(record["status"]) is HostedSessions.Running or HostedSessions.Waiting
                        ? (null, Lang.L("ход сессии ещё идёт", "a turn of the session is still running"))
                        : (sid, string.Empty);
            }
        }

        bool Limited(JsonObject r) => message?.Source == "panel" && HolderStart.Waits(r, DateTimeOffset.UtcNow, Home);

        // only the message that starts a holder can bring the conversation of the old session: a holder without a message
        // would get the first one over its channel
        bool Early(JsonObject r) => message is null && HolderStart.Pending(r).Count == 0 && Handover.Due(r, Home);
    }

    private (Prepared? Ready, string Error) Prepare(string sid, JsonObject current)
    {
        // an update of aiflow can change what a CLI may run
        if ((RunError(SessionRun.Of(current)) ?? TurnError(current)) is { } turnError)
        {
            return (null, turnError);
        }

        if (RestoreFolder(current) is { } folderError)
        {
            return (null, folderError);
        }

        var (exe, holderError) = Seams.Holder is { } holder ? holder(Home) : HolderInstall.Ensure(Home);
        if (exe is null)
        {
            return (null, holderError ?? Lang.L("нет программы takt-holder", "the takt-holder program is missing"));
        }

        JsonObject launch;
        if (FixedLaunch(current))
        {
            // a reviewer: its launch and files were made for it, the session files of the CLI are never written
            try
            {
                PrepareGhShim(current);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return (null, Lang.L("не удалось записать файлы сессии: ", "could not write the files of the session: ") + e.Message);
            }

            launch = (JsonObject)current["launch"]!.DeepClone();
            HolderInstall.StageAdapterArgv(launch, Seams.Aiflow(), SessionAiflow());
        }
        else
        {
            try
            {
                EnsureCoAuthorHooks(current);
                Prepare(current);
                PrepareGhShim(current);
                launch = LaunchOf(current);
                if (JsonRead.AsString(launch["harness"]) == "acp" && ServerOf(current) is { } server && launch["mcp_servers"] is null)
                {
                    launch["mcp_servers"] = AcpServers(server);
                }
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

        launch["harness"] ??= "adapter";
        launch["idle_minutes"] = IdleMinutes();
        // the log of an older session in the format of its CLI: the holder goes on after its turns
        var legacyTurns = !HolderEvents.IsFormat(current) && File.Exists(HostedSessions.EventLog(sid, Home))
            ? HostedSessions.Events(sid, Home).Count(e => JsonRead.AsString(e["aiflow"]) == "turn")
            : (int?)null;
        return (new Prepared(exe, launch, legacyTurns), string.Empty);
    }

    // the record of a session whose holder is about to start; the messages of an earlier start that failed stay
    private void Claim(JsonObject r, Prepared ready, string claim, PendingMessage? message)
    {
        if (ready.LegacyTurns is not null && !HolderEvents.IsFormat(r))
        {
            r[LegacyLog] = true;
        }

        // written by an older aiflow: this thread has no message yet, so it does not know the rules of the agent
        if (r.Remove("first_message_due", out var due) && JsonRead.Truthy(due))
        {
            r["thread_id"] = null;
        }

        Stamp(r);
        HolderStart.Claim(r, claim);
        HolderStart.Attempt(r);
        var messages = HolderStart.Pending(r);
        if (message is not null)
        {
            messages.Add(message);
        }

        Handover.Attach(r, messages, Home);
        HolderStart.SetPending(r, messages);
        r["launch"] = ready.Launch;
        r["error"] = null;
        r.Remove(HostedSessions.CrashedMark);
        r["waiting_for"] = null;
        r["holder"] = null;
        r["pid"] = null;
        if (messages.Count > 0)
        {
            Working(r);
        }
        else
        {
            r["status"] = HostedSessions.Idle;
        }
    }

    private static void Working(JsonObject r)
    {
        r["status"] = HostedSessions.Running;
        r["turn_at"] = Time.Iso();
        r["ended_at"] = null;
    }

    private (string? Sid, string Output) Spawn(JsonObject record, Prepared ready, string claim, PendingMessage? message)
    {
        var sid = JsonRead.Str(record["sid"]);
        long? pid = null;
        var error = Lang.L("держатель сессии не запустился", "the session holder did not start");
        try
        {
            if (ready.LegacyTurns is { } turns)
            {
                // the holder takes seq and turn from the last line of the log: its turns follow the old ones
                HostedSessions.Append(sid, AiflowJson.Line(new JsonObject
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

            pid = Spawn([ready.Exe, "--home", Home, "--start", claim, "--sid", sid], record, (r, p) =>
                HolderStart.Is(r, claim) ? Left.Broken
                : JsonRead.Int((r["holder"] as JsonObject)?["pid"]) != p ? Left.Done
                : JsonRead.AsString(r["status"]) is HostedSessions.Running or HostedSessions.Waiting ? Left.Broken
                : Left.Idle);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            error += ": " + e.Message;
        }

        var stopped = false;
        // a busy record does not change the result: the holder runs, and it has its claim
        HostedSessions.TryUpdate(sid, r =>
        {
            stopped = JsonRead.AsString(r["status"]) == HostedSessions.Stopped;
            if (!HolderStart.Is(r, claim))
            {
                return; // stopped, or the holder is up or has failed already
            }

            if (pid is null)
            {
                // the caller sees the error and sends its message again; the messages of others wait for the next start
                r["starting"] = null;
                HolderStart.SetPending(r, HolderStart.Pending(r).Where(m => m.Id != message?.Id));
                r["status"] = HostedSessions.Failed;
                r["error"] = error;
                return;
            }

            r["starting"]!["pid"] = pid;
            if (!JsonRead.Truthy(r["pid"]))
            {
                r["pid"] = pid; // the holder writes its own pid when it is up
            }
        }, Home, Seams.LockWaitSeconds);
        if (pid is null)
        {
            return (null, error);
        }

        if (stopped)
        {
            Seams.Kill(pid.Value); // Stop did not know this process
            return (null, Lang.L("сессию остановили во время запуска", "the session was stopped during the start"));
        }

        return (sid, string.Empty);
    }

    /// <summary>The minutes after which an idle holder of this project closes (<see cref="IdleSetting"/>).</summary>
    public int IdleMinutes()
    {
        try
        {
            return (int)(JsonRead.Int(new Store(Root, home: Seams.Home).Config()[IdleSetting]) ?? DefaultIdleMinutes);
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
        JsonRead.AsString(reply["error"]) ?? Lang.L("держатель не принял команду", "the holder refused the command");
}
