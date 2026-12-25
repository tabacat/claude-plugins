using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;
using Aiflow.Core.CliTools;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// Claude Code in a holder, over the Claude Agent SDK (<c>launch.harness</c> <c>claude</c>): the holder starts the
/// installed <c>claude</c> with the options of <c>launch.claude</c>. aiflow chooses the id of the conversation (a UUID,
/// <c>thread_id</c>) before the start: the transcript and the files of the hooks are named by it, while the short id
/// names the session. An id without a prefix is a background session of an older aiflow: it can only be stopped here,
/// and <see cref="Resume"/> takes its conversation into a new session.
/// </summary>
public sealed partial class ClaudeHolderCli(string root, HostedSeams? seams = null) : HolderCli(root, seams)
{
    /// <summary>The <c>launch.harness</c> of a Claude session.</summary>
    public const string HarnessName = "claude";

    /// <summary>
    /// The oldest Claude Code that the holder works with: the version its SDK is made for (<c>claudeCodeVersion</c> of
    /// the pinned package; a test of the holder compares them).
    /// </summary>
    public const string MinVersion = "2.1.354";

    /// <summary>
    /// The tools of the reviewer: reading and the read-only git and gh commands of its instructions. Grep and Glob must
    /// be named: a native Claude Code offers them only then.
    /// </summary>
    public static readonly IReadOnlyList<string> ReviewerTools =
    [
        "Read", "Grep", "Glob", "Bash(git diff:*)", "Bash(git log:*)", "Bash(git show:*)", "Bash(gh pr view:*)", "Bash(gh pr diff:*)",
    ];

    private static readonly string[] DeniedGit =
    [
        "add", "apply", "branch", "checkout", "cherry-pick", "clean", "commit", "fetch", "merge", "pull", "push", "rebase", "reset",
        "restore", "revert", "rm", "stash", "switch", "tag", "worktree",
    ];

    private static readonly string[] DeniedPr = ["checkout", "close", "comment", "create", "edit", "merge", "ready", "reopen", "review"];

    // refused whatever else allows them (Claude Code lets through by itself what it takes for a read-only command); the
    // allowed git commands only print
    private static readonly string[] DeniedTools =
    [
        "Edit", "Write", "NotebookEdit", "PowerShell", "Bash(aiflow:*)", "Bash(gh api:*)", "Bash(gh workflow:*)", "Bash(git *--output*)",
        .. DeniedGit.Select(c => $"Bash(git {c}:*)"), .. DeniedPr.Select(c => $"Bash(gh pr {c}:*)"),
    ];

    // what a Claude Code session gives its commands (a review that a worker starts): it names another session
    private static readonly string[] SessionVariables =
    [
        "AIFLOW_SESSION", "CLAUDECODE", "CLAUDE_CODE_CHILD_SESSION", "CLAUDE_CODE_ENTRYPOINT", "CLAUDE_CODE_MESSAGING_SOCKET",
        "CLAUDE_CODE_MESSAGING_TOKEN", "CLAUDE_CODE_SESSION_ID", "CLAUDE_EFFORT", "CLAUDE_PID",
    ];

    public override string Tool => CliCatalog.Claude;

    protected override IReadOnlyList<string>? Program() => NpmProgram("claude", "@anthropic-ai/claude-code", "cli.js");

    protected override bool ResumesCrashed => true;

    protected override string? NewThread() => Guid.NewGuid().ToString();

    protected override bool Runs(string model) => true;

    // the plugin brings the agent with its rules: only the text of the launch is added
    protected override string Instructions(LaunchSpec spec, string sid) => spec.System?.Trim() ?? string.Empty;

    // the coordinators: the chat is ready without a turn of the model
    protected override (string? Sid, string Output) OpenIdle(string sid) => Continue(sid, refuseRunning: false);

    public override string? SessionId(string sid) =>
        HostedSessions.ToolOf(sid) is null ? null : JsonRead.AsString(HostedSessions.Read(sid, Home)?["thread_id"]);

    protected override JsonObject LaunchOf(JsonObject record)
    {
        var job = HostedSessions.JobDir(JsonRead.Str(record["sid"]), Home);
        Directory.CreateDirectory(Path.Combine(job, "tmp"));
        var env = OwnEnv([], job);
        env["PATH"] = ClaudeEnv.Env().GetValueOrDefault("PATH", string.Empty);
        env[HeadlessBrowser] = "true"; // Claude Code gives its environment to the MCP servers
        var settings = (JsonObject)AiflowJson.Parse(ClaudeEnv.SessionSettings)!;
        // in the settings of the session: the option of the project wins over the settings file of the user
        if (CacheTtl(JsonRead.AsString(record["cache_setting"])) is { Length: > 0 } ttl)
        {
            settings["env"]![ClaudeEnv.CacheTtlVariable] = ttl;
            settings["env"]![ClaudeEnv.CacheTtlMark] = ttl;
        }

        var claude = new JsonObject
        {
            ["settings"] = settings,
            ["additionalDirectories"] = Strings(Dirs(record).Prepend(job)),
        };
        if (JsonRead.AsString(record["agent"]) is { Length: > 0 } agent)
        {
            claude["agent"] = agent;
        }

        if (JsonRead.AsString(record["instructions"]) is { Length: > 0 } instructions)
        {
            claude["systemPrompt"] = SystemPrompt(instructions);
        }

        if (JsonRead.AsString(record["mode"]) is { Length: > 0 } mode)
        {
            claude["permissionMode"] = mode;
        }

        if ((JsonRead.Int(record["window"]) ?? JsonRead.Int(record["window_default"])) is > 0 and var window)
        {
            claude["autocompact"] = window;
        }

        return LaunchObject(JsonRead.Str(record["cwd"]), env, claude, JsonRead.AsString(record["model"]), JsonRead.AsString(record["effort"]));
    }

    /// <summary>
    /// <paramref name="sessionId"/> is a short id or the id of a conversation: then its newest session of this project
    /// goes on, and a conversation without one (a background session of an older aiflow) gets a new session on it in
    /// <see cref="LaunchSpec.Cwd"/>, with the agent and the system text of <paramref name="spec"/>.
    /// </summary>
    public override (string? Sid, string Output) Resume(string sessionId, string? prompt, LaunchSpec spec)
    {
        if (HostedSessions.ToolOf(sessionId) is not null)
        {
            return base.Resume(sessionId, prompt, spec);
        }

        if (OfThread(sessionId) is { } known)
        {
            return base.Resume(known, prompt, spec);
        }

        return LaunchError() is { } error ? (null, error) : base.Resume(Import(sessionId, spec), prompt, spec);
    }

    private string? OfThread(string thread) => HostedSessions.All(Home)
        .Where(r => JsonRead.AsString(r["tool"]) == Tool && JsonRead.AsString(r["root"]) == NormRoot && JsonRead.AsString(r["thread_id"]) == thread
            && !JsonRead.Truthy(r["launch_fixed"]))
        .MaxBy(r => JsonRead.AsString(r["started_at"]) ?? string.Empty, StringComparer.Ordinal) is { } record ? JsonRead.Str(record["sid"]) : null;

    private string Import(string thread, LaunchSpec spec)
    {
        var sid = HostedSessions.NewSid(Tool);
        var record = new JsonObject
        {
            ["sid"] = sid,
            ["tool"] = Tool,
            ["thread_id"] = thread,
            ["name"] = spec.Name,
            ["agent"] = spec.Agent,
            ["root"] = NormRoot,
            ["cwd"] = spec.Cwd is { Length: > 0 } cwd && Directory.Exists(cwd) ? cwd : Root,
            ["pid"] = null,
            ["status"] = HostedSessions.Idle,
            ["error"] = null,
            ["started_at"] = Time.Iso(),
            ["turn_at"] = null,
            ["instructions"] = Instructions(spec, sid),
            ["adapter_state"] = new JsonObject { ["started"] = true }, // the holder resumes the conversation
        };
        Stamp(record);
        HostedSessions.Write(record, Home);
        return sid;
    }

    public override bool Stop(string sid) => HostedSessions.ToolOf(sid) is null ? StopOld(sid) : base.Stop(sid);

    public override bool Rm(string sid) => HostedSessions.ToolOf(sid) is null ? StopOld(sid) : base.Rm(sid);

    // the only command of the background sessions that is left: such a session of an older aiflow can still run
    private bool StopOld(string sid)
    {
        if (!OldId().IsMatch(sid) || Program() is not { } program)
        {
            return false;
        }

        try
        {
            return Seams.Run([.. program, "stop", sid], Directory.Exists(Root) ? Root : Environment.CurrentDirectory, 60, null).ExitCode == 0;
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or RunTimeoutException)
        {
            return false;
        }
    }

    /// <summary>
    /// The reviewer: its instructions added to the prompt of Claude Code, the read-only tools, and the mode
    /// <c>dontAsk</c>, which refuses every other call at once. The attached folders are open for reading. No settings
    /// file of the user or the project, no MCP server and no memory is loaded: the holder carries over only the
    /// connection settings of the user (<c>withConnection</c> in <c>holder/src/claude.ts</c>).
    /// </summary>
    public override JsonObject? ReviewerLaunch(ReviewerSpec spec)
    {
        if (ProgramError() is { } error)
        {
            throw new AiflowError(error);
        }

        var job = HostedSessions.JobDir(spec.Sid, Home);
        Directory.CreateDirectory(job);
        var claude = new JsonObject
        {
            ["systemPrompt"] = SystemPrompt(spec.Instructions),
            ["permissionMode"] = "dontAsk",
            ["allowedTools"] = Strings(ReviewerTools),
            ["settings"] = new JsonObject { ["permissions"] = new JsonObject { ["deny"] = Strings(DeniedTools) } },
            ["additionalDirectories"] = Strings(spec.Folders),
            ["settingSources"] = new JsonArray(),
            ["strictMcpConfig"] = true,
        };
        var env = OwnEnv(spec.EnvObject(), job);
        env["CLAUDE_CODE_DISABLE_AUTO_MEMORY"] = "1";
        if (CacheTtl("reviewer_cache_ttl") is { Length: > 0 } ttl)
        {
            env[ClaudeEnv.CacheTtlVariable] = ttl;
        }

        return LaunchObject(spec.Cwd, env, claude, spec.Model, spec.Effort);
    }

    // the value of the option now; none when the config cannot be read
    private string CacheTtl(string? option)
    {
        try
        {
            return option is { Length: > 0 } ? Settings.CacheTtl(new Store(Root, home: Seams.Home).Config(), option) : string.Empty;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or AiflowError)
        {
            return string.Empty;
        }
    }

    private static JsonObject SystemPrompt(string append) =>
        new() { ["type"] = "preset", ["preset"] = "claude_code", ["append"] = append };

    private static JsonObject OwnEnv(JsonObject env, string job)
    {
        foreach (var name in SessionVariables)
        {
            env[name] = string.Empty;
        }

        env["CLAUDE_JOB_DIR"] = job;
        // a session or a review that a session starts inherits the cache lifetime of that session: "" takes it away
        if (Environment.GetEnvironmentVariable(ClaudeEnv.CacheTtlMark) is { Length: > 0 })
        {
            env[ClaudeEnv.CacheTtlVariable] = string.Empty;
            env[ClaudeEnv.CacheTtlMark] = string.Empty;
        }

        return env;
    }

    private JsonObject LaunchObject(string cwd, JsonObject env, JsonObject claude, string? model, string? effort)
    {
        if (model is { Length: > 0 })
        {
            claude["model"] = model;
        }

        if (effort is { Length: > 0 })
        {
            claude["effort"] = effort;
        }

        return new JsonObject
        {
            ["harness"] = HarnessName,
            ["serve_argv"] = Strings(Program()!),
            ["cwd"] = cwd,
            ["env"] = env,
            ["model"] = claude["model"]?.DeepClone(),
            ["effort"] = claude["effort"]?.DeepClone(),
            ["claude"] = claude,
        };
    }

    // a session of a project also needs the trust of the user for its main checkout, never for a worktree of it: without
    // it Claude Code does not refuse, it silently leaves out the permission rules of the project
    protected override string? LaunchError() => ProgramError() ?? (ClaudeTrust.Accepted(Root) ? null : ClaudeTrust.Refused(Root));

    // the reviewer has its own rules: it only reads
    protected override string? TurnError(JsonObject record) => FixedLaunch(record) ? ProgramError() : LaunchError();

    // not installed, or older than the SDK of the holder can work with
    private string? ProgramError()
    {
        var install = CliCatalog.Find(CliCatalog.Claude)!.Install;
        if (Program() is not { } program)
        {
            return Lang.L($"claude не найден, установите Claude Code: {install}", $"claude is not found, install Claude Code: {install}");
        }

        var text = VersionText(program);
        return VersionOf(text) is { } version && version >= Version.Parse(MinVersion)
            ? null
            : Lang.L($"нужен Claude Code {MinVersion} или новее, найден: {text ?? "claude --version не ответил"}. Установите: {install}",
                $"Claude Code {MinVersion} or newer is needed, found: {text ?? "claude --version did not answer"}. Install it: {install}");
    }

    /// <summary>The version in a <c>claude --version</c> text (<c>2.1.354 (Claude Code)</c>); null when it has none.</summary>
    public static Version? VersionOf(string? text) =>
        text is not null && VersionNumber().Match(text) is { Success: true } m && Version.TryParse(m.Value, out var version) ? version : null;

    private string? VersionText(IReadOnlyList<string> program)
    {
        try
        {
            var r = Seams.Run([.. program, "--version"], Directory.Exists(Root) ? Root : Environment.CurrentDirectory, 30, null);
            return r.ExitCode == 0 && r.Stdout.Trim() is { Length: > 0 } text ? text.Split('\n')[0].Trim() : null;
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or RunTimeoutException)
        {
            return null;
        }
    }

    private static JsonArray Strings(IEnumerable<string> values) => new([.. values.Select(v => (JsonNode?)v)]);

    [GeneratedRegex(@"\d+\.\d+\.\d+")]
    private static partial Regex VersionNumber();

    [GeneratedRegex("^[0-9A-Za-z]{6,}$")]
    private static partial Regex OldId();
}
