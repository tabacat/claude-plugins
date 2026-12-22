using System.Text.Json.Nodes;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// What a session is started with, for every agent CLI. <see cref="Agent"/> is the aiflow agent (<c>aiflow:worker</c>,
/// <c>aiflow:planner</c>, <c>aiflow:session</c>, <c>aiflow:orchestrator</c>), null for the plain session of the aiflow
/// coordinator; <see cref="Prompt"/> null starts the session without a task turn; <see cref="Worktree"/> is the task id
/// whose working copy (<c>.claude/worktrees/&lt;id&gt;</c>) the session works in; <see cref="Cwd"/> is the folder of a
/// session without a worktree (the project root when null).
/// </summary>
public sealed record LaunchSpec
{
    public string? Agent { get; init; }

    public string Name { get; init; } = string.Empty;

    public string? Prompt { get; init; }

    public string? Model { get; init; }

    public string? Effort { get; init; }

    public string? Mode { get; init; }

    public string? Worktree { get; init; }

    /// <summary>The context ceiling in tokens; 0: the CLI's default.</summary>
    public long Window { get; init; }

    /// <summary>The compaction threshold of the role when the session has no own one; null: the CLI's, or as it was.</summary>
    public long? WindowDefault { get; init; }

    /// <summary>The project setting <see cref="WindowDefault"/> comes from (<c>worker_context</c>); null when from none.</summary>
    public string? WindowSetting { get; init; }

    /// <summary>Text added to the session's own instructions.</summary>
    public string? System { get; init; }

    /// <summary>Folders outside the working copy the session may use.</summary>
    public IReadOnlyList<string>? Dirs { get; init; }

    public string? Cwd { get; init; }
}

/// <summary>
/// The sessions of one agent CLI, as the queue, the panel and the commands use them. Claude Code runs its own background
/// sessions (<see cref="ClaudeCli"/>); the other CLIs run in sessions that aiflow hosts (<see cref="HostedSessions"/>).
/// </summary>
public interface IAgentCli
{
    /// <summary>The id of the CLI in the catalogue: <c>claude</c>, <c>codex</c>, …</summary>
    string Tool { get; }

    /// <summary>The sessions of the project by their short id, in the shape of <c>claude agents --json</c>.</summary>
    IReadOnlyDictionary<string, JsonObject> Sessions();

    /// <summary>Starts a session; its short id (null on failure) and the output of the CLI.</summary>
    (string? Sid, string Output) Launch(LaunchSpec spec);

    /// <summary>
    /// The next turn of the session <paramref name="sessionId"/> (the full id the session entry keeps); a null
    /// <paramref name="prompt"/> brings the conversation back without a turn. Returns the short id of the session that
    /// goes on (a new one for Claude Code, the same one for a hosted session).
    /// </summary>
    (string? Sid, string Output) Resume(string sessionId, string? prompt, LaunchSpec spec);

    /// <summary>The end of the session's log.</summary>
    string Logs(string sid);

    bool Stop(string sid);

    /// <summary>Where the session is open in a terminal.</summary>
    Attachment Attached(string sid);

    bool Rm(string sid);

    /// <summary>
    /// The command that opens the session in a terminal: while a turn runs (<paramref name="running"/>) the live view,
    /// else the interactive conversation.
    /// </summary>
    IReadOnlyList<string> AttachCommand(string sid, bool running);
}
