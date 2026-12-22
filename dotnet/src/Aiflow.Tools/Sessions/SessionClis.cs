using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// The router of the session CLIs: the CLI a new session starts on (<see cref="For"/>), the CLI that owns a session
/// (<see cref="Of"/>: the <c>&lt;tool&gt;-</c> prefix of a hosted short id, else Claude Code) and the one session map of
/// the project (<see cref="Sessions"/>) that every reader of <c>claude agents</c> gets. Claude Code has two clients: a
/// choice by tool gives its background sessions (<see cref="Sessions.ClaudeCli"/>), the id of a holder session
/// (<c>claude-…</c>, a reviewer) gives <see cref="ClaudeHolderCli"/>.
/// </summary>
public sealed class SessionClis
{
    private readonly Dictionary<string, IAgentCli> _clis = new(StringComparer.Ordinal);
    private readonly ClaudeHolderCli? _claudeHolder;

    public SessionClis(IClaude claude, IEnumerable<IAgentCli>? hosted = null)
    {
        Claude = claude;
        ClaudeCli = new ClaudeCli(claude);
        _clis[ClaudeCli.Tool] = ClaudeCli;
        foreach (var cli in hosted ?? [])
        {
            _clis[cli.Tool] = cli;
            _claudeHolder ??= cli is HostedCli { Root: var root, Seams: var seams } ? new ClaudeHolderCli(root, seams) : null;
        }
    }

    /// <summary>The CLIs of the project <paramref name="root"/>: Claude Code and every hosted CLI.</summary>
    public static SessionClis Of(IClaude claude, string root, HostedSeams? seams = null) =>
        new(claude, HostedOf(root, seams));

    /// <summary>
    /// The hosted CLIs of the project <paramref name="root"/> (their sessions are files: no program runs): the known ones,
    /// one for each CLI the user added, and one for each such CLI that is gone from "Tools" but still has sessions (they
    /// stay readable and removable; a turn on them says why it cannot run).
    /// </summary>
    public static IReadOnlyList<IAgentCli> HostedOf(string root, HostedSeams? seams = null)
    {
        List<IAgentCli> clis =
        [
            new CodexCli(root, seams), new QwenCli(root, seams), new AntigravityCli(root, seams),
            new OpencodeCli(root, seams), new CursorCli(root, seams),
        ];
        var customs = seams?.Customs?.Invoke() ?? Customs(seams?.Home);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var custom in customs)
        {
            if (ids.Add(custom.Id))
            {
                clis.Add(new CustomSessionCli(root, custom.Id, custom, seams));
            }
        }

        foreach (var tool in LeftTools(seams?.Home))
        {
            if (ids.Add(tool))
            {
                clis.Add(new CustomSessionCli(root, tool, null, seams));
            }
        }

        return clis;
    }

    private static IReadOnlyList<CustomCli> Customs(string? home)
    {
        try
        {
            return CliToolConfig.Customs(GlobalSettings.ReadTools(home));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return [];
        }
    }

    // the tools of the CLIs the user added that have hosted sessions, from the file names alone
    private static IEnumerable<string> LeftTools(string? home)
    {
        var dir = HostedSessions.Dir(home);
        if (!Directory.Exists(dir))
        {
            return [];
        }

        try
        {
            return Directory.EnumerateFiles(dir, "*.json")
                .Select(f => HostedSessions.ToolOf(Path.GetFileNameWithoutExtension(f)))
                .OfType<string>()
                .Where(t => t.StartsWith(CliCatalog.CustomPrefix, StringComparison.Ordinal))
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The hosted CLI of <paramref name="tool"/> for the project <paramref name="root"/>; null for any other tool.</summary>
    public static HostedCli? HostedFor(string? tool, string root, HostedSeams? seams = null) =>
        HostedOf(root, seams).OfType<HostedCli>().FirstOrDefault(c => c.Tool == tool);

    /// <summary>
    /// The CLI that runs the hosted session <paramref name="sid"/>, for the project <paramref name="root"/>: the one of its
    /// prefix, and <see cref="ClaudeHolderCli"/> for <c>claude-…</c>; null when there is no such CLI.
    /// </summary>
    public static HostedCli? OwnerOf(string? sid, string root, HostedSeams? seams = null) =>
        HostedSessions.ToolOf(sid) is not { } tool ? null
        : tool == CliCatalog.Claude ? new ClaudeHolderCli(root, seams)
        : HostedFor(tool, root, seams);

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
        HostedSessions.ToolOf(sid) is not { } tool ? ClaudeCli
        : tool == CliCatalog.Claude ? _claudeHolder ?? ClaudeCli
        : _clis.GetValueOrDefault(tool, ClaudeCli);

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
