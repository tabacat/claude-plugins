using System.Diagnostics;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Tools.Sessions;

/// <summary>What a hosted CLI reaches outside itself; tests pass their own.</summary>
public sealed record HostedSeams
{
    /// <summary>The aiflow home; null: <see cref="AiflowPaths.Home"/>.</summary>
    public string? Home { get; init; }

    /// <summary>The running aiflow (program and first arguments); null when there is none.</summary>
    public Func<IReadOnlyList<string>?> Aiflow { get; init; } = AiflowExe.Command;

    /// <summary>
    /// Starts the process of a session (the holder, <c>aiflow agent-host &lt;sid&gt;</c>) in a folder, apart from this one;
    /// its pid, null when it did not start.
    /// </summary>
    public Func<IReadOnlyList<string>, string, ProcessWatch, long?> Spawn { get; init; } = DetachedProcess.Start;

    /// <summary>This process hears of the end of a process it started: nobody else tells it from the pid.</summary>
    public Func<long, bool> Watched { get; init; } = DetachedProcess.Watches;

    /// <summary>
    /// One line for the log of this process, which it alone writes: the service gives its own log, a command writes to its
    /// stderr.
    /// </summary>
    public Action<string> Log { get; init; } = line => Console.Error.WriteLine($"{Time.Iso()} {line}");

    /// <summary>Runs with the project root when a process of its sessions died: the service passes the queue at once.</summary>
    public Action<string>? Crashed { get; init; }

    public Func<long, bool> Alive { get; init; } = ProcessInfo.PidAlive;

    public Action<long> Kill { get; init; } = AiflowExe.KillTree;

    /// <summary>Runs a short command (<c>git worktree add</c>).</summary>
    public RunProcess Run { get; init; } = ProcessRunner.Default;

    public Func<string, string?> Which { get; init; } = name => ProcessRunner.Which(name);

    /// <summary>The opencode aiflow runs; null: <see cref="Opencode.Exe"/> with <see cref="Which"/>.</summary>
    public Func<string?>? OpencodeExe { get; init; }

    /// <summary>The CLIs the user added (the <c>tools</c> key of the service file); null: <see cref="GlobalSettings.ReadTools"/>.</summary>
    public Func<IReadOnlyList<Aiflow.Core.CliTools.CustomCli>>? Customs { get; init; }

    /// <summary>The registry of the panel consoles; null: <see cref="PanelAttaches.DefaultPath"/>.</summary>
    public string? PanelRegistry { get; init; }

    /// <summary>The copy of <c>aiflow-holder</c> for a home, or the error; null: <see cref="Holder.HolderInstall.Ensure"/>.</summary>
    public Func<string, (string? Path, string? Error)>? Holder { get; init; }

    /// <summary>Sends a command to the holder of a record; null: <see cref="Holder.HolderChannel.Call"/>.</summary>
    public Func<JsonObject, JsonObject, JsonObject>? Channel { get; init; }

    /// <summary>How long a change waits for a busy session record; only the tests of a busy record wait less.</summary>
    public double LockWaitSeconds { get; init; } = HostedSessions.LockWaitSeconds;

    /// <summary>How long a change of the model waits for the end of the holder that has agreed to close; the tests wait less.</summary>
    public double CloseWaitSeconds { get; init; } = 15;
}

/// <summary>
/// An agent CLI whose sessions aiflow hosts (<see cref="HostedSessions"/>): every turn is one run of the CLI in
/// <c>aiflow agent-host &lt;sid&gt;</c>, a detached process that appends the JSON events of the CLI to the event log,
/// keeps the thread id and on exit sets the status and wakes the queue. The next turn resumes the thread. The CLI gives
/// the program, the arguments of a turn and the interactive command.
/// </summary>
public abstract class HostedCli(string root, HostedSeams? seams = null) : IAgentCli
{
    /// <summary>The prompt of the opening turn of a session started without a task (the coordinators).</summary>
    public const string OpeningPrompt =
        "Read your instructions. Answer in one line that you are ready, then wait for the user's message.";

    public string Root { get; } = root;

    /// <summary>The compaction threshold of a session whose launch names none (the coordinators).</summary>
    public const long DefaultWindow = 500_000;

    /// <summary>
    /// The compaction threshold of this CLI in every role, whatever the project settings say; null: the one of the launch.
    /// </summary>
    protected virtual long? OwnWindow => null;

    public HostedSeams Seams { get; } = seams ?? new HostedSeams();

    public abstract string Tool { get; }

    protected string Home => Seams.Home ?? AiflowPaths.Home();

    /// <summary>The program of the CLI (with the first arguments); null when it is not installed.</summary>
    protected abstract IReadOnlyList<string>? Program();

    /// <summary>
    /// The arguments of a turn of <paramref name="record"/> for <paramref name="prompt"/>: on stdin, or in the arguments
    /// when <see cref="PromptInArgs"/>.
    /// </summary>
    public abstract IReadOnlyList<string> TurnArgs(JsonObject record, string prompt);

    /// <summary>The arguments of a turn whose prompt goes on stdin.</summary>
    public IReadOnlyList<string> TurnArgs(JsonObject record) => TurnArgs(record, string.Empty);

    /// <summary>The prompt is one word of the arguments (<c>-p &lt;prompt&gt;</c>) and stdin stays empty.</summary>
    protected virtual bool PromptInArgs => false;

    /// <summary>The arguments of the interactive conversation of <paramref name="record"/>; null without a thread.</summary>
    public abstract IReadOnlyList<string>? InteractiveArgs(JsonObject record);

    /// <summary>The instructions of the session added to the CLI's own.</summary>
    protected abstract string Instructions(LaunchSpec spec, string sid);

    /// <summary>
    /// The environment of a turn and of the interactive conversation, from the record (the turn itself is gone after
    /// it ends): the session for the hooks and the job folder; a CLI adds its own.
    /// </summary>
    public virtual JsonObject TurnEnv(JsonObject record)
    {
        var sid = JsonRead.Str(record["sid"]);
        return new JsonObject
        {
            ["AIFLOW_SESSION"] = sid,
            ["CLAUDE_JOB_DIR"] = HostedSessions.JobDir(sid, Home),
            [HeadlessBrowser] = "true",
        };
    }

    /// <summary>
    /// The variable of the Playwright MCP server for a browser without a window. Its default is a visible one, and nobody
    /// looks at the browser of a session: the user has the preview of <c>aiflow serve</c>.
    /// </summary>
    public const string HeadlessBrowser = "PLAYWRIGHT_MCP_HEADLESS";

    /// <summary>Writes the files of the session (settings, rules, hooks) before a turn and before the interactive conversation.</summary>
    protected virtual void Prepare(JsonObject record)
    {
    }

    /// <summary>Why a new session cannot start on this CLI, or null: by default, its program is not found.</summary>
    protected virtual string? LaunchError() => Program() is null ? Lang.L($"{Tool} не найден", $"{Tool} is not found") : null;

    /// <summary>Why the next turn of the session of <paramref name="record"/> cannot run, or null: by default, <see cref="LaunchError"/>.</summary>
    protected virtual string? TurnError(JsonObject record) => LaunchError();

    /// <summary>Adds what the CLI keeps in a new record (a CLI the user added: its commands).</summary>
    protected virtual void Stamp(JsonObject record)
    {
    }

    /// <summary>Removes what the session left outside its job folder; the record is still there.</summary>
    protected virtual void Removing(JsonObject record)
    {
    }

    /// <summary>
    /// The program of an npm package's CLI. An npm shim on Windows runs through <c>cmd</c>, whose command line is 8 KB: the
    /// script of the package (its <c>bin</c> in <c>package.json</c>, else <paramref name="script"/>) runs with node
    /// instead, so long arguments fit.
    /// </summary>
    protected IReadOnlyList<string>? NpmProgram(string exeName, string package, string script) =>
        Seams.Which(exeName) is { } exe ? NpmScript(exe, exeName, package, script, Seams.Which) : null;

    /// <summary>
    /// The program of the npm package's CLI found at <paramref name="exe"/>: node and the script of the package for a
    /// Windows shim (<c>.cmd</c>, <c>.bat</c>, <c>.ps1</c>), or the native program of the package; else
    /// <paramref name="exe"/> itself.
    /// </summary>
    public static IReadOnlyList<string> NpmScript(string exe, string exeName, string package, string script, Func<string, string?> which)
    {
        if (OperatingSystem.IsWindows() && Path.GetExtension(exe).ToLowerInvariant() is ".cmd" or ".bat" or ".ps1")
        {
            var dir = Path.GetDirectoryName(exe)!;
            var packageDir = Path.Combine([dir, "node_modules", .. package.Split('/')]);
            var path = Path.Combine(packageDir, BinOf(packageDir, exeName) ?? script);
            if (File.Exists(path) && Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return [Path.GetFullPath(path)]; // the package brings a native program (Claude Code)
            }

            var node = File.Exists(Path.Combine(dir, "node.exe")) ? Path.Combine(dir, "node.exe") : which("node");
            if (File.Exists(path) && node is not null)
            {
                return [node, Path.GetFullPath(path)];
            }
        }

        return [exe];
    }

    // the script of the command `name` in package.json: "bin": "x.js" or { "name": "x.js" }
    private static string? BinOf(string packageDir, string name)
    {
        try
        {
            var bin = (AiflowJson.Read(Path.Combine(packageDir, "package.json")) as JsonObject)?["bin"];
            return bin is JsonObject map ? JsonRead.AsString(map[name]) : JsonRead.AsString(bin);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>The project of this client as the records keep it.</summary>
    protected string NormRoot => ClaudeEnv.NormCase(Path.GetFullPath(Root));

    /// <summary>
    /// A session whose process died in a turn is <c>failed</c> for the queue (it is resumed as a lost one), not blocked.
    /// </summary>
    protected virtual bool ResumesCrashed => false;

    /// <summary>The conversation id of a new session when aiflow chooses it; null: the CLI makes it at its first turn.</summary>
    protected virtual string? NewThread() => null;

    public virtual string? SessionId(string sid) => sid;

    public IReadOnlyDictionary<string, JsonObject> Sessions()
    {
        var map = new Dictionary<string, JsonObject>();
        foreach (var record in HostedSessions.All(Home))
        {
            // a reviewer session (a fixed launch) is not a session of a task: its usage is counted from reviewer.json
            if (JsonRead.AsString(record["tool"]) != Tool || JsonRead.AsString(record["root"]) != NormRoot || JsonRead.Truthy(record["launch_fixed"]))
            {
                continue;
            }

            var current = Crashed(record) ?? record;
            map[JsonRead.Str(current["sid"])] = HostedSessions.Entry(current);
        }

        return map;
    }

    // a running (or waiting) record whose host is gone: the host died without writing the end of the turn
    private JsonObject? Crashed(JsonObject record)
    {
        // a start that ended before it had a process leaves only its claim
        long? Dead(JsonObject r) =>
            JsonRead.AsString(r["status"]) is HostedSessions.Running or HostedSessions.Waiting
            && (JsonRead.Int(r["pid"]) ?? HolderStart.Pid(r)) is { } pid && pid != Environment.ProcessId && !Seams.Alive(pid) && !Seams.Watched(pid) ? pid : null;

        if (Dead(record) is not { } dead)
        {
            return null;
        }

        var sid = JsonRead.Str(record["sid"]);
        var tail = string.Join("\n", HostedSessions.Shown(sid, Home).TakeLast(3));
        // a busy record is looked at again in the next pass
        return HostedSessions.TryUpdate(sid, r =>
        {
            if (Dead(r) == dead)
            {
                Fail(r, Lang.L("процесс хода завершился без результата", "the turn process ended without a result")
                    + (tail.Length > 0 ? ": " + tail : string.Empty));
            }
        }, Home, waitSeconds: 0);
    }

    // the process of the session died
    private void Fail(JsonObject r, string error)
    {
        r["holder"] = null;
        r["starting"] = null;
        r["waiting_for"] = null;
        r["status"] = HostedSessions.Failed;
        r["error"] = error;
        r["ended_at"] = Time.Iso();
        if (ResumesCrashed)
        {
            r[HostedSessions.CrashedMark] = true;
        }
    }

    /// <summary>What the end of a process means for the record it was started for.</summary>
    protected enum Left
    {
        /// <summary>Nothing: the process wrote its end, or the session is not its any more.</summary>
        Done,

        /// <summary>It was up and had no work: the next message starts another one.</summary>
        Idle,

        /// <summary>It died before it was up, or in a turn: the session is failed.</summary>
        Broken,
    }

    /// <summary>
    /// Starts <paramref name="cmd"/> as the process of the session of <paramref name="record"/>. Its output goes to the log
    /// of this process. When it ends while this process runs, <paramref name="left"/> (the record now, the pid) says what it
    /// left, and a broken session is failed at once with the exit code and the last lines.
    /// </summary>
    protected long? Spawn(IReadOnlyList<string> cmd, JsonObject record, Func<JsonObject, long, Left> left)
    {
        var sid = JsonRead.Str(record["sid"]);
        var last = new Queue<string>();
        void Line(string text)
        {
            lock (last)
            {
                last.Enqueue(text);
                while (last.Count > 5)
                {
                    last.Dequeue();
                }
            }

            Seams.Log($"{sid}: {text}");
        }

        void Ended(long pid, int code)
        {
            string tail;
            lock (last)
            {
                tail = string.Join("\n", last);
            }

            var error = Lang.L($"процесс сессии завершился с кодом {code}", $"the session process ended with code {code}")
                + (tail.Length > 0 ? ": " + tail[Math.Max(0, tail.Length - 600)..] : string.Empty);
            var broken = false;
            try
            {
                HostedSessions.UpdateIf(sid, r =>
                {
                    var found = JsonRead.AsString(r["status"]) == HostedSessions.Stopped ? Left.Done : left(r, pid);
                    broken = found == Left.Broken;
                    if (broken)
                    {
                        Fail(r, error);
                    }
                    else if (found == Left.Idle)
                    {
                        r["holder"] = null;
                        r["ended_at"] = Time.Iso();
                    }

                    return found != Left.Done;
                }, Home, Seams.LockWaitSeconds);
            }
            catch (AiflowError e)
            {
                Seams.Log($"{sid}: {error}; {e.Message}"); // the session map finds the dead process
                return;
            }

            if (broken)
            {
                Seams.Log($"{sid}: {error}");
                Seams.Crashed?.Invoke(Root);
            }
        }

        var cwd = JsonRead.Str(record["cwd"]);
        return Seams.Spawn(cmd, Directory.Exists(cwd) ? cwd : HostedSessions.Dir(Home), new ProcessWatch(Line, Ended));
    }

    public (string? Sid, string Output) Launch(LaunchSpec spec)
    {
        if (LaunchError() is { } launchError)
        {
            return (null, launchError);
        }

        var (cwd, error) = spec.Worktree is { Length: > 0 } id ? EnsureWorktree(id) : (spec.Cwd ?? Root, null);
        if (cwd is null)
        {
            return (null, error ?? string.Empty);
        }

        var record = NewRecord(spec, cwd);
        var sid = JsonRead.Str(record["sid"]);
        HostedSessions.Write(record, Home);
        Directory.CreateDirectory(HostedSessions.JobDir(sid, Home));
        return spec.Prompt is { } prompt ? Turn(sid, prompt) : OpenIdle(sid);
    }

    /// <summary>The record of a new session in <paramref name="cwd"/>, not written yet.</summary>
    protected JsonObject NewRecord(LaunchSpec spec, string cwd)
    {
        var sid = HostedSessions.NewSid(Tool);
        var record = new JsonObject
        {
            ["sid"] = sid,
            ["tool"] = Tool,
            ["thread_id"] = NewThread(),
            ["name"] = spec.Name,
            ["agent"] = spec.Agent,
            ["root"] = NormRoot,
            ["cwd"] = cwd,
            ["pid"] = null,
            ["status"] = HostedSessions.Idle,
            ["error"] = null,
            ["started_at"] = Time.Iso(),
            ["turn_at"] = null,
        };
        Apply(record, spec);
        Stamp(record);
        record["instructions"] = Instructions(spec, sid);
        return record;
    }

    /// <summary>Starts the new session without a task: by default a short turn, so that it has a conversation.</summary>
    protected virtual (string? Sid, string Output) OpenIdle(string sid) => Turn(sid, OpeningPrompt);

    /// <summary>
    /// The CLI runs <paramref name="model"/>. A model of Claude Code (left in a role row whose tool changed) is not passed
    /// to another CLI: it keeps its default model.
    /// </summary>
    protected virtual bool Runs(string model) => !Models.IsClaudeModel(model);

    // the settings of the turns: a resume may change the model, the effort, the window, the folders and the mode. The
    // model with its effort and the window that the user chose for the session stay; of the window only its default
    // follows the settings.
    protected void Apply(JsonObject record, LaunchSpec spec)
    {
        if (JsonRead.AsString(record["model_source"]) != "session")
        {
            if (spec.Model is { Length: > 0 } && Runs(spec.Model))
            {
                record["model"] = spec.Model;
            }

            if (spec.Effort is { Length: > 0 })
            {
                record["effort"] = spec.Effort;
            }

            record["model_source"] = "project";
        }

        if (spec.Mode is { Length: > 0 })
        {
            record["mode"] = spec.Mode;
        }

        if ((OwnWindow ?? spec.Window) is > 0 and var window && JsonRead.AsString(record["window_source"]) != "session")
        {
            record["window"] = window;
            record["window_source"] = "project";
        }

        if ((OwnWindow ?? spec.WindowDefault ?? (record["window_default"] is null ? DefaultWindow : null)) is { } fallback)
        {
            record["window_default"] = fallback;
            record["window_setting"] = OwnWindow is null ? spec.WindowSetting ?? string.Empty : string.Empty;
        }

        if (spec.CacheSetting is not null)
        {
            record["cache_setting"] = spec.CacheSetting;
        }

        if (spec.Dirs is not null)
        {
            record["dirs"] = new JsonArray([.. spec.Dirs.Select(d => (JsonNode?)d)]);
        }
    }

    /// <summary>A turn: the command into the record, then the host.</summary>
    protected virtual (string? Sid, string Output) Turn(string sid, string prompt)
    {
        var current = HostedSessions.Read(sid, Home);
        if ((current is null ? LaunchError() : TurnError(current)) is { } turnError)
        {
            return (null, turnError);
        }

        var program = Program() ?? [];
        var aiflow = Seams.Aiflow();
        if (aiflow is null || aiflow.Count == 0)
        {
            return (null, Lang.L("не найден исполняемый файл aiflow", "the aiflow executable is not found"));
        }

        if (current is not null)
        {
            if (RestoreFolder(current) is { } folderError)
            {
                return (null, folderError);
            }

            try
            {
                Prepare(current);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return (null, Lang.L("не удалось записать файлы сессии: ", "could not write the files of the session: ") + e.Message);
            }
        }

        JsonObject? record;
        try
        {
            record = HostedSessions.Update(sid, r =>
            {
                r["turn"] = new JsonObject
                {
                    ["argv"] = new JsonArray([.. program.Concat(TurnArgs(r, prompt)).Select(a => (JsonNode?)a)]),
                    ["prompt"] = prompt,
                    ["stdin"] = PromptInArgs ? string.Empty : prompt,
                    ["env"] = TurnEnv(r),
                };
                r["status"] = HostedSessions.Running;
                r["error"] = null;
                r["turn_at"] = Time.Iso();
                r["pid"] = null;
            }, Home, Seams.LockWaitSeconds);
        }
        catch (AiflowError e)
        {
            return (null, e.Message);
        }

        if (record is null)
        {
            return (null, Lang.L("нет такой сессии", "there is no such session"));
        }

        var at = JsonRead.AsString(record["turn_at"]);
        // the host removes the turn from the record when it writes the end
        var pid = Spawn([.. aiflow, "agent-host", sid], record, (r, _) =>
            JsonRead.AsString(r["status"]) == HostedSessions.Running && r["turn"] is JsonObject && JsonRead.AsString(r["turn_at"]) == at
                ? Left.Broken : Left.Done);
        // a busy record does not change the result: the host runs and writes its own pid
        HostedSessions.TryUpdate(sid, r =>
        {
            if (pid is null)
            {
                r["status"] = HostedSessions.Failed;
                r["error"] = Lang.L("процесс хода не запустился", "the turn process did not start");
            }
            else if (JsonRead.AsString(r["status"]) == HostedSessions.Running && !JsonRead.Truthy(r["pid"]))
            {
                r["pid"] = pid; // the host may have written its own pid already
            }
        }, Home, Seams.LockWaitSeconds);
        return pid is null ? (null, Lang.L("процесс хода не запустился", "the turn process did not start")) : (sid, string.Empty);
    }

    public virtual (string? Sid, string Output) Resume(string sessionId, string? prompt, LaunchSpec spec)
    {
        var sid = sessionId;
        var record = HostedSessions.Read(sid, Home);
        if (record is null)
        {
            return (null, Lang.L($"нет сессии {sid}", $"there is no session {sid}"));
        }

        if (JsonRead.AsString(record["status"]) == HostedSessions.Running && JsonRead.Int(record["pid"]) is { } pid && Seams.Alive(pid))
        {
            return (null, Lang.L("ход сессии ещё идёт", "a turn of the session is still running"));
        }

        if (Attached(sid) != Attachment.None)
        {
            return (null, Lang.L("сессия открыта в консоли: очередь её не возобновляет",
                "the session is open in a console: the queue does not resume it"));
        }

        // a CLI the user added whose output had no session id goes on with a new run and a short history
        if (!JsonRead.Truthy(record["thread_id"]) && !JsonRead.Truthy(record["history"]))
        {
            HostedSessions.TryUpdate(sid, r =>
            {
                r["status"] = HostedSessions.Failed;
                r["error"] = Lang.L("у сессии нет разговора CLI: следующий запуск начнёт новую",
                    "the session has no conversation of the CLI: the next launch starts a new one");
            }, Home, Seams.LockWaitSeconds);
            return (null, Lang.L("у сессии нет разговора CLI", "the session has no conversation of the CLI"));
        }

        try
        {
            HostedSessions.Update(sid, r =>
            {
                Apply(r, spec);
                if (prompt is null)
                {
                    r["status"] = HostedSessions.Idle; // brought back without a turn: the console opens the conversation
                }
            }, Home, Seams.LockWaitSeconds);
        }
        catch (AiflowError e)
        {
            return (null, e.Message);
        }

        return prompt is null ? (sid, string.Empty) : Turn(sid, prompt);
    }

    /// <summary>Kills the processes of the session and marks it stopped; false without a record, or when it stayed busy.</summary>
    public virtual bool Stop(string sid)
    {
        var record = HostedSessions.Read(sid, Home);
        if (record is null)
        {
            return false;
        }

        // first the record: the end of the process is then not a crash
        var stopped = HostedSessions.TryUpdate(sid, r => r["status"] = HostedSessions.Stopped, Home, Seams.LockWaitSeconds) is not null;
        if (JsonRead.AsString(record["status"]) == HostedSessions.Running && JsonRead.Int(record["pid"]) is { } pid && Seams.Alive(pid))
        {
            Seams.Kill(pid);
        }

        return stopped;
    }

    public Attachment Attached(string sid)
    {
        if (PanelAttaches.Pids(Seams.PanelRegistry ?? PanelAttaches.DefaultPath(), sid, Seams.Alive).Count > 0)
        {
            return Attachment.Panel;
        }

        try
        {
            return AiflowJson.Read(HostedSessions.ViewMarker(sid, Home)) is JsonObject marker && JsonRead.Int(marker["pid"]) is { } pid
                && Seams.Alive(pid) ? Attachment.External : Attachment.None;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return Attachment.None;
        }
    }

    public virtual bool Rm(string sid)
    {
        Stop(sid);
        if (HostedSessions.Read(sid, Home) is { } record)
        {
            try
            {
                Removing(record);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // the session goes anyway
            }
        }

        return HostedSessions.Remove(sid, Home);
    }

    /// <summary><c>aiflow session-view &lt;sid&gt;</c>: the live turn, then the interactive conversation, in one console.</summary>
    public virtual IReadOnlyList<string> AttachCommand(string sid, bool running) =>
        [.. Seams.Aiflow() ?? ["aiflow"], "session-view", sid];

    /// <summary>
    /// The interactive command of the session (program and arguments), with the files of the session written; null
    /// without a thread or a program.
    /// </summary>
    public IReadOnlyList<string>? Interactive(string sid)
    {
        if (HostedSessions.Read(sid, Home) is not { } record || Program() is not { } program || InteractiveArgs(record) is not { } args)
        {
            return null;
        }

        try
        {
            Prepare(record);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // the files of the last turn are still there
        }

        return [.. program, .. args];
    }

    /// <summary>
    /// The instructions of the session: the preamble of the CLI (<c>AppFiles/cli/&lt;tool&gt;.md</c>), the rules of the
    /// aiflow agent and the text of the launch, also written to <c>&lt;home&gt;/app/&lt;version&gt;/cli/&lt;tool&gt;/&lt;role&gt;.md</c>.
    /// </summary>
    protected string AgentInstructions(LaunchSpec spec)
    {
        var parts = new List<string> { AppFiles.Text(AppFiles.CliPreamble(Tool)).Trim() };
        var agent = spec.Agent is { Length: > 0 } a ? a[(a.IndexOf(':', StringComparison.Ordinal) + 1)..] : null;
        if (agent is not null && AppFiles.AgentRules(agent) is { } rules)
        {
            parts.Add(rules);
        }

        if (spec.System is { Length: > 0 } system)
        {
            parts.Add(system.Trim());
        }

        var text = string.Join("\n\n", parts) + "\n";
        try
        {
            AppFiles.CliInstructions(Tool, agent ?? "coordinator", text, Seams.Home);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // the copy is for reading only: the session gets the text itself
        }

        return text;
    }

    /// <summary>The project tracks <paramref name="file"/> (relative to the working copy <paramref name="cwd"/>).</summary>
    public bool Tracked(string cwd, string file) =>
        Seams.Run(["git", "-C", cwd, "ls-files", "--error-unmatch", file], cwd, 30, null).ExitCode == 0;

    /// <summary>
    /// Keeps <paramref name="file"/> (relative to the working copy <paramref name="cwd"/>) out of the commits: a line in
    /// <c>info/exclude</c> of the repository, unless the project tracks the file (then the preamble tells the agent not to
    /// stage its change).
    /// </summary>
    public void Exclude(string cwd, string file)
    {
        if (Tracked(cwd, file))
        {
            return;
        }

        var common = Seams.Run(["git", "-C", cwd, "rev-parse", "--git-common-dir"], cwd, 30, null);
        if (common.ExitCode != 0 || common.Stdout.Trim() is not { Length: > 0 } dir)
        {
            return; // not a repository: nothing is committed
        }

        var exclude = Path.Combine(Path.GetFullPath(Path.Combine(cwd, dir)), "info", "exclude");
        var line = "/" + file;
        var lines = File.Exists(exclude) ? File.ReadAllLines(exclude) : [];
        if (lines.Any(l => l.Trim() == line))
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(exclude)!);
        var text = File.Exists(exclude) ? File.ReadAllText(exclude) : string.Empty;
        File.WriteAllText(exclude, text + (text.Length > 0 && !text.EndsWith('\n') ? "\n" : string.Empty) + line + "\n");
    }

    /// <summary>The rules of the session as a file of its job folder, written from the record.</summary>
    protected string WriteRules(JsonObject record, string name)
    {
        var job = HostedSessions.JobDir(JsonRead.Str(record["sid"]), Home);
        Directory.CreateDirectory(job);
        var path = Path.Combine(job, name);
        File.WriteAllText(path, JsonRead.Str(JsonRead.Or(record["instructions"], JsonValue.Create(string.Empty))));
        return path;
    }

    /// <summary>
    /// A file of the job folder with the message of a turn, for a CLI that cannot take it on stdin; a new name each turn,
    /// so the file of a running turn is never overwritten.
    /// </summary>
    protected string PromptFile(JsonObject record, string text)
    {
        var job = HostedSessions.JobDir(JsonRead.Str(record["sid"]), Home);
        Directory.CreateDirectory(job);
        var path = Path.Combine(job, $"prompt-{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}"[..40] + ".md");
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>The folders attached to the session (<c>dirs</c> of the record).</summary>
    protected static IEnumerable<string> Dirs(JsonObject record) =>
        (record["dirs"] as JsonArray ?? []).Select(d => JsonRead.Str(d)).Where(d => d.Length > 0);

    /// <summary>The command of an aiflow hook for this CLI: <c>aiflow hook &lt;name&gt; --cli &lt;tool&gt;</c>, quoted for a shell.</summary>
    protected string HookCommand(IReadOnlyList<string> aiflow, string name) =>
        string.Join(' ', aiflow.Select(a => a.Contains(' ', StringComparison.Ordinal) ? $"\"{a}\"" : a)) + $" hook {name} --cli {Tool}";

    /// <summary>
    /// The working copy of the task <paramref name="id"/>, <c>.claude/worktrees/&lt;id&gt;</c>, the folder that Claude Code
    /// itself uses; created with <c>git worktree add --detach</c> when it is missing (the session switches to the task
    /// branch itself), on the base branch as origin has it now (<see cref="FreshBase"/>), with the ignored files that the
    /// project wants there (<see cref="CopyIgnored"/>). The main checkout follows origin too, when nothing of the user is
    /// in the way (<see cref="UpdateMainCheckout"/>).
    /// </summary>
    public (string? Path, string? Error) EnsureWorktree(string id)
    {
        var path = Path.Combine(Root, ".claude", "worktrees", id);
        if (Directory.Exists(path))
        {
            return (path, null);
        }

        List<string> add = ["git", "-C", Root, "worktree", "add", "--detach", path];
        if (FreshBase() is { } start)
        {
            add.Add(start);
            UpdateMainCheckout(start);
        }

        var r = Seams.Run(add, Root, 120, null);
        if (r.ExitCode != 0 || !Directory.Exists(path))
        {
            return (null, Lang.L("не удалось создать рабочую копию: ", "could not create the worktree: ") + (r.Stderr + r.Stdout).Trim());
        }

        CopyIgnored(path);
        return (path, null);
    }

    /// <summary>
    /// The folder of the session of <paramref name="record"/> is there, or is made again; the error when it cannot be.
    /// The queue removes the working copy of a finished task, and a process cannot start in a missing folder (Windows
    /// then names the program, not the folder). A working copy of a task comes back on its branch, else as
    /// <see cref="EnsureWorktree"/> makes it. No other folder is replaced: the agent would edit the main checkout, and
    /// a conversation is found by its folder. Runs git: call it outside the record lock.
    /// </summary>
    protected string? RestoreFolder(JsonObject record)
    {
        var cwd = JsonRead.Str(record["cwd"]);
        if (cwd.Length == 0 || Directory.Exists(cwd))
        {
            return null;
        }

        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cwd));
        var worktrees = Path.GetFullPath(Path.Combine(Root, ".claude", "worktrees"));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!string.Equals(Path.GetDirectoryName(path), worktrees, comparison))
        {
            return Lang.L($"нет папки сессии: {cwd}", $"the folder of the session is missing: {cwd}");
        }

        var id = Path.GetFileName(path);
        var branch = "ai/" + id;
        if (Git(30, "rev-parse", "--verify", "--quiet", BranchName.FullRef(branch)) is null)
        {
            // a folder removed by hand stays registered, and git refuses to add it again
            _ = Git(30, "worktree", "remove", "--force", path);
            if (Git(120, "worktree", "add", path, branch) is null && Directory.Exists(path))
            {
                CopyIgnored(path);
                Seams.Log($"worktree {path}: restored on {branch}");
                return null;
            }
        }

        try
        {
            var (made, error) = EnsureWorktree(id);
            if (made is null)
            {
                return error;
            }
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or RunTimeoutException)
        {
            return Lang.L("не удалось создать рабочую копию: ", "could not create the worktree: ") + e.Message;
        }

        Seams.Log($"worktree {path}: restored");
        return null;
    }

    // the base branch of origin, fetched now: the branch of the main checkout can be far behind it. Without a network the
    // last known one; null when the repository has none (the working copy is then made of the current commit)
    private string? FreshBase()
    {
        string? name;
        try
        {
            name = JsonRead.AsString(new Store(Root, home: Seams.Home).Config()["base_branch"]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or AiflowError)
        {
            return null;
        }

        if (!BranchName.IsValid(name))
        {
            return null;
        }

        var remote = OriginRefs + name;
        var why = Git(60, "fetch", "-q", "origin", $"+{BranchName.FullRef(name!)}:{remote}");
        if (Git(30, "rev-parse", "--verify", "--quiet", remote) is not null)
        {
            return null;
        }

        if (why is not null)
        {
            Seams.Log($"{Root}: origin/{name} is not updated, a new worktree gets the last known one: {why}");
        }

        return remote;
    }

    private const string OriginRefs = "refs/remotes/origin/";

    // the coordinator reads the files of the main checkout: its base branch is moved forward to origin, only when it is
    // checked out without uncommitted changes and has no commits of its own. Otherwise the folder stays as it is, with a
    // line in the log. It never stops the launch
    private void UpdateMainCheckout(string remote)
    {
        var name = remote[OriginRefs.Length..];
        var local = BranchName.FullRef(name);
        if (Git(30, "merge-base", "--is-ancestor", remote, local) is null)
        {
            return; // it has everything that origin has
        }

        string? why;
        if (Ask(30, "symbolic-ref", "--quiet", "HEAD").Text != local)
        {
            why = "another branch is checked out";
        }
        else
        {
            var (error, changes) = Ask(60, "status", "--porcelain", "--untracked-files=no");
            why = error ?? (changes.Length > 0 ? "it has uncommitted changes" : Git(120, "merge", "--ff-only", "--quiet", remote));
        }

        if (why is not null)
        {
            Seams.Log($"{Root}: the local {name} is behind origin and is not updated: {why}");
        }
    }

    // a git command in the main checkout: null when it succeeded, else why not
    private string? Git(int timeout, params string[] args) => Ask(timeout, args).Error;

    // the same with its output
    private (string? Error, string Text) Ask(int timeout, params string[] args)
    {
        try
        {
            var r = Seams.Run(["git", "-C", Root, .. args], Root, timeout, null);
            var error = r.ExitCode == 0 ? null : r.Stderr.Trim() is { Length: > 0 } text ? text : $"git {args[0]}: {r.ExitCode}";
            return (error, r.Stdout.Trim());
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or RunTimeoutException)
        {
            return (e.Message, string.Empty);
        }
    }

    /// <summary>The list of the ignored files that a new working copy gets, in the syntax of <c>.gitignore</c>.</summary>
    public const string WorktreeInclude = ".worktreeinclude";

    // as `claude --worktree`: the files of the main checkout that .worktreeinclude names, and the local settings of Claude
    // Code (its permission rules), only when git ignores them. A file that cannot be copied does not stop the launch.
    private void CopyIgnored(string path)
    {
        try
        {
            const string LocalSettings = ".claude/settings.local.json";
            var files = new HashSet<string>(StringComparer.Ordinal);
            if (File.Exists(Path.Combine(Root, LocalSettings)))
            {
                files.UnionWith(Ignored("--exclude-standard", LocalSettings));
            }

            if (File.Exists(Path.Combine(Root, WorktreeInclude)))
            {
                var wanted = Ignored("--exclude-from=" + WorktreeInclude);
                if (wanted.Length > 0)
                {
                    files.UnionWith(wanted.Intersect(Ignored("--exclude-standard"), StringComparer.Ordinal));
                }
            }

            foreach (var file in files.Where(f => !f.EndsWith('/') && !f.StartsWith(".claude/worktrees/", StringComparison.Ordinal)))
            {
                CopyFile(file, path);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception
            or RunTimeoutException or AiflowError)
        {
            NotCopied(path, e.Message);
        }
    }

    private void CopyFile(string file, string path)
    {
        try
        {
            var target = Path.Combine(path, file);
            if (!File.Exists(target))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(Path.Combine(Root, file), target);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            NotCopied(path, $"{file}: {e.Message}");
        }
    }

    // the untracked files of the main checkout that the patterns of `exclude` ignore (all of them, or one path)
    private string[] Ignored(string exclude, string? only = null)
    {
        IEnumerable<string> argv = ["git", "-C", Root, "ls-files", "--others", "--ignored", "-z", exclude];
        var r = Seams.Run([.. only is null ? argv : argv.Append("--").Append(only)], Root, 120, null);
        return r.ExitCode == 0
            ? r.Stdout.Split('\0', StringSplitOptions.RemoveEmptyEntries)
            : throw new AiflowError("git ls-files: " + r.Stderr.Trim());
    }

    private void NotCopied(string path, string why)
    {
        Seams.Log($"worktree {path}: not copied: {why}");
    }
}

/// <summary>The running aiflow and process trees.</summary>
public static class AiflowExe
{
    /// <summary>
    /// The running <c>aiflow</c>: its apphost (or single file), or <c>dotnet aiflow.dll</c> when the process is the
    /// <c>dotnet</c> host. Null when this process is not <c>aiflow</c> and none is next to it (a test host).
    /// </summary>
    public static IReadOnlyList<string>? Command()
    {
        var host = Environment.ProcessPath;
        if (host is null)
        {
            return null;
        }

        if (string.Equals(Path.GetFileNameWithoutExtension(host), "aiflow", StringComparison.OrdinalIgnoreCase))
        {
            return [host];
        }

        var dir = AppContext.BaseDirectory;
        var apphost = Path.Combine(dir, OperatingSystem.IsWindows() ? "aiflow.exe" : "aiflow");
        if (File.Exists(apphost))
        {
            return [apphost];
        }

        var dll = Path.Combine(dir, "aiflow.dll");
        return File.Exists(dll) && string.Equals(Path.GetFileNameWithoutExtension(host), "dotnet",
            StringComparison.OrdinalIgnoreCase) ? [host, dll] : null;
    }

    /// <summary>Kills the process <paramref name="pid"/> with its children; a process that is gone is no error.</summary>
    public static void KillTree(long pid)
    {
        try
        {
            using var process = Process.GetProcessById((int)pid);
            process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }
}
