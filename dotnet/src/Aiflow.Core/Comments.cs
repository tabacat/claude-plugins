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

    /// <summary>
    /// The repository associations whose PR texts reach the agents. Any GitHub account can comment on a PR of a public
    /// repository: <c>CONTRIBUTOR</c> (a past merged PR), <c>FIRST_TIMER</c> or <c>NONE</c> is an outside account.
    /// </summary>
    public static readonly IReadOnlySet<string> TrustedAssociations = new HashSet<string>(StringComparer.Ordinal)
    {
        "OWNER", "MEMBER", "COLLABORATOR",
    };

    /// <summary>
    /// The login of the author of a comment, a review comment or a review: <c>author.login</c> of <c>gh pr view</c>,
    /// <c>user</c> of the REST projections (a login or <c>{login}</c>). Empty when there is none.
    /// </summary>
    public static string Login(JsonObject c)
    {
        var node = JsonRead.Or(c["author"], null) is JsonObject author ? author["login"]
            : JsonRead.Or(c["user"], null) is JsonObject user ? user["login"]
            : c["user"];
        return JsonRead.AsString(node) ?? string.Empty;
    }

    /// <summary>
    /// The author of a comment, a review comment or a review may give instructions to the agents: an association of
    /// <see cref="TrustedAssociations"/> (<c>authorAssociation</c> of <c>gh pr view</c>, <c>author_association</c> of
    /// REST), or the account that posts the aiflow review (<paramref name="reviewLogin"/>). A missing association is
    /// untrusted (fail closed). A marker in the text gives no trust: any account can type it.
    /// </summary>
    public static bool IsTrustedAuthor(JsonObject c, string? reviewLogin = null)
    {
        var association = JsonRead.AsString(c["authorAssociation"]) ?? JsonRead.AsString(c["author_association"]) ?? string.Empty;
        if (TrustedAssociations.Contains(association.ToUpperInvariant()))
        {
            return true;
        }

        var login = Login(c);
        return !string.IsNullOrEmpty(reviewLogin) && login.Length > 0 && string.Equals(login, reviewLogin, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A service bot (the <c>[bot]</c> suffix or a login of <see cref="BotLogins"/>): it has no association.</summary>
    public static bool IsServiceBot(JsonObject c)
    {
        var login = Login(c).ToLowerInvariant();
        return login.EndsWith("[bot]", StringComparison.Ordinal) || BotLogins.Contains(login);
    }

    /// <summary>
    /// A comment of an outside account as the round data and the event keep it: <c>{id, login, url, kind}</c>, never
    /// the text. Null: the author is trusted, a service bot (skipped silently) or unknown (a deleted account).
    /// <paramref name="kind"/>: <c>comment</c>, <c>review_comment</c> or <c>review</c>.
    /// </summary>
    public static JsonObject? Foreign(JsonObject c, string kind, string? reviewLogin = null)
    {
        var login = Login(c);
        if (login.Length == 0 || IsTrustedAuthor(c, reviewLogin) || IsServiceBot(c))
        {
            return null;
        }

        var url = JsonRead.AsString(c["url"]) ?? JsonRead.AsString(c["html_url"]) ?? string.Empty;
        var id = JsonRead.Truthy(c["id"]) ? JsonRead.Str(c["id"]) : url;
        return new JsonObject { ["id"] = id, ["login"] = login, ["url"] = url, ["kind"] = kind };
    }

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
        var body = (JsonRead.Truthy(c["body"]) ? JsonRead.Str(c["body"]) : string.Empty).Trim();
        var author = JsonRead.Or(c["author"], null) as JsonObject;
        var login = (JsonRead.Truthy(author?["login"]) ? JsonRead.Str(author!["login"]) : string.Empty).ToLowerInvariant();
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
