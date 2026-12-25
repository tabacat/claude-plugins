using Aiflow.Core.CliTools;

namespace Aiflow.Core;

/// <summary>
/// The subscriptions whose use aiflow knows: their usage windows, and which of them a turn of an agent spends. A new
/// one is a row here, no other code names them.
/// </summary>
public static class Subscriptions
{
    /// <summary>The Claude subscription: every turn of Claude Code.</summary>
    public const string Claude = "claude";

    /// <summary>opencode Go: the turns of OpenCode on a model of <see cref="GoModels"/>.</summary>
    public const string OpencodeGo = "opencode";

    /// <summary>The ChatGPT subscription: every turn of Codex CLI, whatever its model.</summary>
    public const string Codex = "codex";

    /// <summary>The start of the model ids that opencode Go pays for.</summary>
    public const string GoModels = "opencode-go/";

    /// <summary>A subscription: its id in the limits, the name for a user and its window ids in display order.</summary>
    public sealed record Subscription(string Id, string Name, IReadOnlyList<string> Windows);

    /// <summary>All of them, in display order.</summary>
    public static readonly IReadOnlyList<Subscription> All =
    [
        new(Claude, "Claude", ["five_hour", "week"]),
        new(OpencodeGo, "opencode", ["five_hour", "week", "month"]),
        new(Codex, "Codex", ["five_hour", "week"]),
    ];

    /// <summary>The subscription with this id, or null.</summary>
    public static Subscription? Find(string? id) => All.FirstOrDefault(s => s.Id == id);

    /// <summary>The name for a user; an unknown id is its own name.</summary>
    public static string Name(string id) => Find(id)?.Name ?? id;

    /// <summary>
    /// The subscription a turn of <paramref name="tool"/> on <paramref name="model"/> spends; null: none that aiflow
    /// knows. OpenCode without a model (or with a Claude Code name, which it replaces with its default) does not say what
    /// it runs on: it counts as opencode Go when the key is set (<paramref name="goKey"/>).
    /// </summary>
    public static string? Of(string? tool, string? model, bool goKey)
    {
        if (tool == CliCatalog.Claude)
        {
            return Claude;
        }

        if (tool == CliCatalog.Codex)
        {
            return Codex;
        }

        if (tool != CliCatalog.Opencode)
        {
            return null;
        }

        var named = model?.Trim() is { Length: > 0 } m && !Models.IsClaudeModel(m) ? m : null;
        return named is null ? (goKey ? OpencodeGo : null)
            : named.StartsWith(GoModels, StringComparison.OrdinalIgnoreCase) ? OpencodeGo : null;
    }
}
