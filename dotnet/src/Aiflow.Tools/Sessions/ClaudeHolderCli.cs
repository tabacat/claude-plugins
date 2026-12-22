using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;
using Aiflow.Core.CliTools;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// Claude Code in a holder, over the Claude Agent SDK (<c>launch.harness</c> <c>claude</c>): the holder starts the
/// installed <c>claude</c> with the options of <c>launch.claude</c>. For now only the reviewer and the plan check run
/// here, as sessions <c>claude-&lt;8 hex&gt;</c>: <see cref="SessionClis.OwnerOf"/> finds this client by the id of such a
/// session, while a choice by the tool <c>claude</c> still gives <see cref="ClaudeCli"/> (the background sessions).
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

    // the settings of a project often allow these to its working sessions
    private static readonly string[] DeniedGit =
    [
        "add", "apply", "branch", "checkout", "cherry-pick", "clean", "commit", "fetch", "merge", "pull", "push", "rebase", "reset",
        "restore", "revert", "rm", "stash", "switch", "tag", "worktree",
    ];

    private static readonly string[] DeniedPr = ["checkout", "close", "comment", "create", "edit", "merge", "ready", "reopen", "review"];

    // refused also when the settings of the user or the project allow them; PowerShell has no rule in the list above, but
    // Claude Code lets through what it takes for a read-only command
    private static readonly string[] DeniedTools =
    [
        "Edit", "Write", "NotebookEdit", "PowerShell", "Bash(aiflow:*)", "Bash(gh api:*)", "Bash(gh workflow:*)",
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

    // the session is made by the launch of its reviewer: a session of a task does not run here yet
    protected override JsonObject LaunchOf(JsonObject record) => throw new AiflowError(Lang.L(
        "сессии задач Claude Code пока не работают в держателе", "task sessions of Claude Code do not run in a holder yet"));

    protected override string Instructions(LaunchSpec spec, string sid) => string.Empty;

    /// <summary>
    /// The reviewer: its instructions added to the prompt of Claude Code, the read-only tools, and the mode
    /// <c>dontAsk</c>, which refuses every other call at once. The attached folders are open for reading.
    /// </summary>
    public override JsonObject? ReviewerLaunch(ReviewerSpec spec)
    {
        if (LaunchError() is { } error)
        {
            throw new AiflowError(error);
        }

        var job = HostedSessions.JobDir(spec.Sid, Home);
        Directory.CreateDirectory(job);
        var env = spec.EnvObject();
        foreach (var name in SessionVariables)
        {
            env[name] = string.Empty;
        }

        env["CLAUDE_JOB_DIR"] = job;
        var claude = new JsonObject
        {
            ["systemPrompt"] = new JsonObject { ["type"] = "preset", ["preset"] = "claude_code", ["append"] = spec.Instructions },
            ["permissionMode"] = "dontAsk",
            ["allowedTools"] = Strings(ReviewerTools),
            ["settings"] = new JsonObject { ["permissions"] = new JsonObject { ["deny"] = Strings(DeniedTools) } },
            ["additionalDirectories"] = Strings(spec.Folders),
        };
        var model = spec.Model.Length > 0 ? spec.Model : null;
        var effort = spec.Effort.Length > 0 ? spec.Effort : null;
        if (model is not null)
        {
            claude["model"] = model;
        }

        if (effort is not null)
        {
            claude["effort"] = effort;
        }

        return new JsonObject
        {
            ["harness"] = HarnessName,
            ["serve_argv"] = Strings(Program()!),
            ["cwd"] = spec.Cwd,
            ["env"] = env,
            ["model"] = model,
            ["effort"] = effort,
            ["claude"] = claude,
        };
    }

    // not installed, or older than the SDK of the holder can work with
    protected override string? LaunchError()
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
}
