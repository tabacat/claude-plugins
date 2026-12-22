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

    /// <summary>Starts <c>aiflow agent-host &lt;sid&gt;</c> detached in a folder; its pid, null when it did not start.</summary>
    public Func<IReadOnlyList<string>, string, string, long?> Spawn { get; init; } = AiflowExe.SpawnDetached;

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
        };
    }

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
            && (JsonRead.Int(r["pid"]) ?? HolderStart.Pid(r)) is { } pid && pid != Environment.ProcessId && !Seams.Alive(pid) ? pid : null;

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
                r["holder"] = null;
                r["starting"] = null;
                r["waiting_for"] = null;
                r["status"] = HostedSessions.Failed;
                r["error"] = Lang.L("процесс хода завершился без результата", "the turn process ended without a result")
                    + (tail.Length > 0 ? ": " + tail : string.Empty);
                if (ResumesCrashed)
                {
                    r[HostedSessions.CrashedMark] = true;
                }
            }
        }, Home, waitSeconds: 0);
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
        HostedSessions.Write(record, Home);
        Directory.CreateDirectory(HostedSessions.JobDir(sid, Home));
        return spec.Prompt is { } prompt ? Turn(sid, prompt) : OpenIdle(sid);
    }

    /// <summary>Starts the new session without a task: by default a short turn, so that it has a conversation.</summary>
    protected virtual (string? Sid, string Output) OpenIdle(string sid) => Turn(sid, OpeningPrompt);

    /// <summary>
    /// The CLI runs <paramref name="model"/>. A model of Claude Code (left in a role row whose tool changed) is not passed
    /// to another CLI: it keeps its default model.
    /// </summary>
    protected virtual bool Runs(string model) => !Models.IsClaudeModel(model);

    // the settings of the turns: a resume may change the model, the effort, the window, the folders and the mode. A
    // window that the user chose for the session stays, only its default follows the settings.
    protected void Apply(JsonObject record, LaunchSpec spec)
    {
        if (spec.Model is { Length: > 0 } && Runs(spec.Model))
        {
            record["model"] = spec.Model;
        }

        if (spec.Effort is { Length: > 0 })
        {
            record["effort"] = spec.Effort;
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
            }, Home);
        }
        catch (AiflowError e)
        {
            return (null, e.Message);
        }

        if (record is null)
        {
            return (null, Lang.L("нет такой сессии", "there is no such session"));
        }

        var pid = Seams.Spawn([.. aiflow, "agent-host", sid], JsonRead.Str(record["cwd"]), HostedSessions.Dir(Home));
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
        }, Home);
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
            }, Home);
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
            }, Home);
        }
        catch (AiflowError e)
        {
            return (null, e.Message);
        }

        return prompt is null ? (sid, string.Empty) : Turn(sid, prompt);
    }

    public string Logs(string sid)
    {
        var lines = HostedSessions.Shown(sid, Home).TakeLast(60).ToList();
        if (JsonRead.AsString(HostedSessions.Read(sid, Home)?["error"]) is { Length: > 0 } error)
        {
            lines.Add("! " + error);
        }

        return string.Join("\n", lines);
    }

    /// <summary>Kills the processes of the session and marks it stopped; false without a record, or when it stayed busy.</summary>
    public virtual bool Stop(string sid)
    {
        var record = HostedSessions.Read(sid, Home);
        if (record is null)
        {
            return false;
        }

        if (JsonRead.AsString(record["status"]) == HostedSessions.Running && JsonRead.Int(record["pid"]) is { } pid && Seams.Alive(pid))
        {
            Seams.Kill(pid);
        }

        return HostedSessions.TryUpdate(sid, r => r["status"] = HostedSessions.Stopped, Home) is not null;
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
    /// branch itself), with the ignored files that the project wants there (<see cref="CopyIgnored"/>).
    /// </summary>
    public (string? Path, string? Error) EnsureWorktree(string id)
    {
        var path = Path.Combine(Root, ".claude", "worktrees", id);
        if (Directory.Exists(path))
        {
            return (path, null);
        }

        var r = Seams.Run(["git", "-C", Root, "worktree", "add", "--detach", path], Root, 120, null);
        if (r.ExitCode != 0 || !Directory.Exists(path))
        {
            return (null, Lang.L("не удалось создать рабочую копию: ", "could not create the worktree: ") + (r.Stderr + r.Stdout).Trim());
        }

        CopyIgnored(path);
        return (path, null);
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
        HostedSessions.HostLog($"worktree {path}: not copied: {why}", Home);
    }
}

/// <summary>The running aiflow, detached processes and process trees.</summary>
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

    /// <summary>
    /// <paramref name="cmd"/> in <paramref name="cwd"/> as a process that outlives this one: no window, stdin empty,
    /// output appended to <c>host.log</c> in <paramref name="logDir"/>. Its pid, null when it did not start.
    /// </summary>
    public static long? SpawnDetached(IReadOnlyList<string> cmd, string cwd, string logDir)
    {
        try
        {
            Directory.CreateDirectory(logDir);
            var log = Path.Combine(logDir, "host.log");
            var info = new ProcessStartInfo
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                WorkingDirectory = Directory.Exists(cwd) ? cwd : logDir,
            };
            if (OperatingSystem.IsWindows())
            {
                info.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
                info.Arguments = "/d /s /c \"" + string.Join(' ', cmd.Select(a => $"\"{a}\"")) + $" >> \"{log}\" 2>&1\"";
            }
            else
            {
                info.FileName = "/bin/sh";
                foreach (var arg in (string[])["-c", "log=$1; shift; exec \"$@\" >>\"$log\" 2>&1 </dev/null", "sh", log, .. cmd])
                {
                    info.ArgumentList.Add(arg);
                }
            }

            using var process = Process.Start(info);
            if (process is null)
            {
                return null;
            }

            process.StandardInput.Close();
            return process.Id;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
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
