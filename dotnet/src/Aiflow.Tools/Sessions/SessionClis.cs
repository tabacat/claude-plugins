using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// The router of the session CLIs: the CLI a new session starts on (<see cref="For"/>), the CLI that owns a session
/// (<see cref="Of"/>: the <c>&lt;tool&gt;-</c> prefix of a hosted short id, else Claude Code) and the one session map of
/// the project (<see cref="Sessions"/>) that every reader of <c>claude agents</c> gets.
/// </summary>
public sealed class SessionClis
{
    private readonly Dictionary<string, IAgentCli> _clis = new(StringComparer.Ordinal);

    public SessionClis(IClaude claude, IEnumerable<IAgentCli>? hosted = null)
    {
        Claude = claude;
        ClaudeCli = new ClaudeCli(claude);
        _clis[ClaudeCli.Tool] = ClaudeCli;
        foreach (var cli in hosted ?? [])
        {
            _clis[cli.Tool] = cli;
        }
    }

    /// <summary>The CLIs of the project <paramref name="root"/>: Claude Code and every hosted CLI.</summary>
    public static SessionClis Of(IClaude claude, string root, HostedSeams? seams = null) =>
        new(claude, HostedOf(root, seams));

    /// <summary>The hosted CLIs of the project <paramref name="root"/> (their sessions are files: no program runs).</summary>
    public static IReadOnlyList<IAgentCli> HostedOf(string root, HostedSeams? seams = null) =>
        [new CodexCli(root, seams), new QwenCli(root, seams), new AntigravityCli(root, seams)];

    /// <summary>The hosted CLI of <paramref name="tool"/> for the project <paramref name="root"/>; null for any other tool.</summary>
    public static HostedCli? HostedFor(string? tool, string root, HostedSeams? seams = null) =>
        HostedOf(root, seams).OfType<HostedCli>().FirstOrDefault(c => c.Tool == tool);

    /// <summary>Claude Code itself, for what only it has.</summary>
    public IClaude Claude { get; }

    public IAgentCli ClaudeCli { get; }

    /// <summary>The hosted CLIs (every one but Claude Code).</summary>
    public IEnumerable<IAgentCli> Hosted => _clis.Values.Where(c => c.Tool != CliCatalog.Claude);

    /// <summary>The tool of a session entry of a task: its <c>tool</c>, absent: Claude Code.</summary>
    public static string EntryTool(JsonObject? entry) =>
        Py.AsString(entry?["tool"]) is { Length: > 0 } tool ? tool : CliCatalog.Claude;

    /// <summary>The CLI of <paramref name="tool"/> (null or empty: Claude Code); an unknown one is an error.</summary>
    public IAgentCli For(string? tool)
    {
        if (string.IsNullOrEmpty(tool))
        {
            return ClaudeCli;
        }

        return _clis.TryGetValue(tool, out var cli)
            ? cli
            : throw new AiflowError(Lang.L($"сессии на «{tool}» не поддерживаются", $"sessions on “{tool}” are not supported"));
    }

    /// <summary>The CLI that owns the session <paramref name="sid"/>.</summary>
    public IAgentCli Of(string? sid) =>
        HostedSessions.ToolOf(sid) is { } tool && _clis.TryGetValue(tool, out var cli) ? cli : ClaudeCli;

    /// <summary>
    /// The sessions of the project: the answer of <c>claude agents</c> merged with every hosted session, keyed by the
    /// short id. An error of <c>claude agents</c> goes to the caller, as before.
    /// </summary>
    public IReadOnlyDictionary<string, JsonObject> Sessions()
    {
        var all = new Dictionary<string, JsonObject>(Claude.Agents());
        foreach (var cli in Hosted)
        {
            foreach (var (sid, s) in cli.Sessions())
            {
                all[sid] = s;
            }
        }

        return all;
    }
}
