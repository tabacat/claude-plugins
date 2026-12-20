using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Service.Limits;

/// <summary>
/// The Claude limits of the last statusline call (<c>aiflow hook statusline</c> writes <c>&lt;home&gt;/limits/claude.json</c>
/// = <c>{captured_at, rate_limits}</c>). <c>rate_limits</c> is what Claude Code gives the statusline:
/// <c>five_hour</c> / <c>seven_day</c> with <c>used_percentage</c> (0..100) and <c>resets_at</c> (Unix seconds); each
/// window may be absent. <c>rate_limits: null</c> is the marker of a session without a subscription.
/// </summary>
public static class ClaudeSnapshot
{
    /// <summary>The source of the statusline snapshot.</summary>
    public const string Source = "claude_code";

    /// <summary>The source of the usage endpoint (<see cref="ClaudeUsage"/>), when its value is shown.</summary>
    public const string ApiSource = "claude_api";

    // the last second that DateTimeOffset holds: 9999-12-31T23:59:59Z
    private const double MaxUnixSeconds = 253402300799;

    /// <summary><c>&lt;home&gt;/limits/claude.json</c>.</summary>
    public static string PathOf(string home) => Path.Combine(home, "limits", "claude.json");

    /// <summary>The provider of the file: no file → <c>no_data/no_snapshot</c>, marker → <c>no_data/no_subscription</c>.</summary>
    public static ProviderData Read(string home)
    {
        var path = PathOf(home);
        if (!File.Exists(path))
        {
            return Empty("no_data", LimitReasons.NoSnapshot, null);
        }

        if (PyJson.Read(path) is not JsonObject file)
        {
            return Empty("error", LimitReasons.BadResponse, null);
        }

        var at = Time.ParseIso(Py.AsString(file["captured_at"]));
        if (file["rate_limits"] is null)
        {
            return Empty("no_data", LimitReasons.NoSubscription, at);
        }

        if (file["rate_limits"] is not JsonObject limits)
        {
            return Empty("error", LimitReasons.BadResponse, at);
        }

        var windows = new List<LimitWindowData>();
        foreach (var (key, id) in new[] { ("five_hour", "five_hour"), ("seven_day", "week") })
        {
            if (limits[key] is JsonObject w && Number(w["used_percentage"]) is { } used)
            {
                if (!double.IsFinite(used))
                {
                    return Empty("error", LimitReasons.BadResponse, at);
                }

                DateTimeOffset? resets = null;
                if (Number(w["resets_at"]) is { } s)
                {
                    // a damaged snapshot: a time outside 1970..9999 (or NaN) is no answer, never an exception
                    if (!double.IsFinite(s) || s < 0 || s > MaxUnixSeconds)
                    {
                        return Empty("error", LimitReasons.BadResponse, at);
                    }

                    resets = DateTimeOffset.FromUnixTimeMilliseconds((long)(s * 1000));
                }

                windows.Add(new LimitWindowData(id, used, resets));
            }
        }

        return new ProviderData("claude", "Claude", null, Source, "ok", null, at, windows);
    }

    private static ProviderData Empty(string status, string reason, DateTimeOffset? at) =>
        new("claude", "Claude", null, Source, status, reason, at, []);

    /// <summary>A JSON number (or a numeric string) as a double; anything else is null.</summary>
    internal static double? Number(JsonNode? node)
    {
        if (node is not JsonValue v)
        {
            return null;
        }

        return v.GetValueKind() switch
        {
            JsonValueKind.Number => double.Parse(PyJson.NumberText(v), CultureInfo.InvariantCulture),
            JsonValueKind.String when double.TryParse(v.GetValue<string>(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
            _ => null,
        };
    }
}
