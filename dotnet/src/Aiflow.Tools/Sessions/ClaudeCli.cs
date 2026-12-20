using System.Text.Json.Nodes;

namespace Aiflow.Tools.Sessions;

/// <summary>Claude Code behind <see cref="IAgentCli"/>: every call goes to <see cref="IClaude"/> unchanged.</summary>
public sealed class ClaudeCli(IClaude claude) : IAgentCli
{
    public IClaude Claude { get; } = claude;

    public string Tool => Core.CliTools.CliCatalog.Claude;

    public IReadOnlyDictionary<string, JsonObject> Sessions() => Claude.Agents();

    public (string? Sid, string Output) Launch(LaunchSpec spec) =>
        Claude.Launch(spec.Agent, spec.Name, spec.Prompt, model: spec.Model, effort: spec.Effort, mode: spec.Mode,
            worktree: spec.Worktree, window: spec.Window, system: spec.System, dirs: spec.Dirs);

    public (string? Sid, string Output) Resume(string sessionId, string? prompt, LaunchSpec spec) =>
        Claude.Resume(sessionId, prompt, mode: spec.Mode, cwd: spec.Cwd, model: spec.Model, effort: spec.Effort,
            window: spec.Window, name: string.IsNullOrEmpty(spec.Name) ? null : spec.Name, dirs: spec.Dirs);

    public string Logs(string sid) => Claude.Logs(sid);

    public bool Stop(string sid) => Claude.Stop(sid);

    public Attachment Attached(string sid) => Claude.Attached(sid);

    public bool Rm(string sid) => Claude.Rm(sid);

    public IReadOnlyList<string> AttachCommand(string sid, bool running) =>
        running ? ["claude", "attach", sid] : ["claude", "--resume", sid];
}
