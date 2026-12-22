using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// The router of the session CLIs: the CLI a new session starts on (<see cref="For"/>), the CLI that owns a session
/// (<see cref="Of(string?)"/>: the <c>&lt;tool&gt;-</c> prefix of its short id, else Claude Code) and the one session map
/// of the project (<see cref="Sessions"/>). The sessions are files: no program runs to list them.
/// </summary>
public sealed class SessionClis
{
    private readonly Dictionary<string, IAgentCli> _clis = new(StringComparer.Ordinal);

    public SessionClis(IEnumerable<IAgentCli> clis)
    {
        foreach (var cli in clis)
        {
            _clis[cli.Tool] = cli;
        }
    }

    /// <summary>The CLIs of the project <paramref name="root"/> (<see cref="HostedOf"/>).</summary>
    public static SessionClis ForRoot(string root, HostedSeams? seams = null) => new(HostedOf(root, seams));

    /// <summary>
    /// The CLIs of the project <paramref name="root"/>: the known ones, one for each CLI the user added, and one for each
    /// such CLI that is gone from "Tools" but still has sessions (they stay readable and removable; a turn on them says why
    /// it cannot run).
    /// </summary>
    public static IReadOnlyList<HostedCli> HostedOf(string root, HostedSeams? seams = null)
    {
        List<HostedCli> clis =
        [
            new ClaudeHolderCli(root, seams), new CodexCli(root, seams), new QwenCli(root, seams), new AntigravityCli(root, seams),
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

    /// <summary>The CLI of <paramref name="tool"/> for the project <paramref name="root"/>; null for any other tool.</summary>
    public static HostedCli? HostedFor(string? tool, string root, HostedSeams? seams = null) =>
        HostedOf(root, seams).FirstOrDefault(c => c.Tool == tool);

    /// <summary>
    /// The CLI that runs the session <paramref name="sid"/>, for the project <paramref name="root"/>: the one of its
    /// prefix; null when there is no such CLI, or no prefix.
    /// </summary>
    public static HostedCli? OwnerOf(string? sid, string root, HostedSeams? seams = null) =>
        HostedSessions.ToolOf(sid) is { } tool ? HostedFor(tool, root, seams) : null;

    /// <summary>The tool of a session entry of a task: its <c>tool</c>, absent: Claude Code.</summary>
    public static string EntryTool(JsonObject? entry) =>
        JsonRead.AsString(entry?["tool"]) is { Length: > 0 } tool ? tool : CliCatalog.Claude;

    /// <summary>The CLI of <paramref name="tool"/> (null or empty: Claude Code); an unknown one is an error.</summary>
    public IAgentCli For(string? tool) =>
        _clis.TryGetValue(string.IsNullOrEmpty(tool) ? CliCatalog.Claude : tool, out var cli)
            ? cli
            : throw new AiflowError(Lang.L($"сессии на «{tool}» не поддерживаются", $"sessions on “{tool}” are not supported"));

    /// <summary>
    /// The CLI that owns the session <paramref name="sid"/>: the one of its prefix; Claude Code for an id without one (a
    /// background session of an older aiflow) and for a prefix that no CLI has.
    /// </summary>
    public IAgentCli Of(string? sid) =>
        HostedSessions.ToolOf(sid) is { } tool && _clis.TryGetValue(tool, out var cli) ? cli : For(CliCatalog.Claude);

    /// <summary>The sessions of the project, keyed by the short id.</summary>
    public IReadOnlyDictionary<string, JsonObject> Sessions()
    {
        var all = new Dictionary<string, JsonObject>();
        foreach (var cli in _clis.Values)
        {
            foreach (var (sid, s) in cli.Sessions())
            {
                all[sid] = s;
            }
        }

        return all;
    }
}
