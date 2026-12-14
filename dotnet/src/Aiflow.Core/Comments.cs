using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Aiflow.Core;

/// <summary>
/// PR comments and usage limits (<c>MARKERS</c>, <c>HUMAN_MARKER</c>, <c>AMEND_MARKER</c>, <c>BOT_LOGINS</c>,
/// <c>is_human_comment</c>, <c>LIMIT_RE</c>, <c>LIMIT_LOG_TAIL</c>, <c>LIMIT_HITS_MAX</c> of <c>aiflow_core.py</c>).
/// </summary>
public static partial class Comments
{
    /// <summary><c>MARKERS</c>: comments of aiflow, of the AI review and of the human-in-the-loop flow start so.</summary>
    public static readonly IReadOnlyList<string> Markers = ["<!-- aiflow", "<!-- ai-review", "<!-- human"];

    /// <summary><c>HUMAN_MARKER</c>.</summary>
    public const string HumanMarker = "<!-- human -->";

    /// <summary><c>AMEND_MARKER</c>: a user amendment posted to the PR (the old format has no number).</summary>
    public const string AmendMarker = "<!-- aiflow:amend -->";

    /// <summary><c>BOT_LOGINS</c>: bots without the <c>[bot]</c> suffix.</summary>
    public static readonly IReadOnlySet<string> BotLogins = new HashSet<string>
    {
        "github-actions", "dependabot", "codecov", "vercel", "netlify", "sonarcloud", "coderabbitai", "copilot",
    };

    /// <summary><c>LIMIT_LOG_TAIL</c>: how many last characters of a session log are searched for a usage limit.</summary>
    public const int LimitLogTail = 2000;

    /// <summary><c>LIMIT_HITS_MAX</c>.</summary>
    public const int LimitHitsMax = 3;

    /// <summary>
    /// <c>is_human_comment</c>: a comment a person wrote: not empty, without the markers of aiflow and of the review,
    /// not of a bot.
    /// </summary>
    public static bool IsHumanComment(JsonObject c)
    {
        var body = (Py.Truthy(c["body"]) ? Py.Str(c["body"]) : string.Empty).Trim();
        var author = Py.Or(c["author"], null) as JsonObject;
        var login = (Py.Truthy(author?["login"]) ? Py.Str(author!["login"]) : string.Empty).ToLowerInvariant();
        return body.Length > 0
            && !Markers.Any(m => body.Contains(m, StringComparison.Ordinal))
            && !login.EndsWith("[bot]", StringComparison.Ordinal)
            && !BotLogins.Contains(login);
    }

    /// <summary><c>LIMIT_RE</c>: a usage or rate limit in a session's text. A bare 429 (a port, a table) is not one.</summary>
    [GeneratedRegex(@"(usage|rate)[ -]?limit|limit (reached|exceeded)|out of (usage|credits)|hit your (\w+ )?limit|"
        + @"resets? (at|in) |too many requests|(error|status|http)\W{0,3}429\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    public static partial Regex LimitRegex();
}
