using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Service.Limits;

/// <summary>
/// The Claude limits that the sessions saw: <c>&lt;home&gt;/limits/claude.json</c> = <c>{captured_at, rate_limits}</c>, which
/// <see cref="Take"/> keeps from the records of the holder sessions. <c>rate_limits</c> has the windows
/// <c>five_hour</c> / <c>seven_day</c> with <c>used_percentage</c> (0..100) and <c>resets_at</c> (Unix seconds); each
/// window may be absent. <c>rate_limits: null</c> is a marker of older versions: a session without a subscription.
/// </summary>
public static class ClaudeSnapshot
{
    /// <summary>The source of the snapshot.</summary>
    public const string Source = "claude_code";

    /// <summary>The source of the usage endpoint (<see cref="ClaudeUsage"/>), when its value is shown.</summary>
    public const string ApiSource = "claude_api";

    // the last second that DateTimeOffset holds: 9999-12-31T23:59:59Z
    private const double MaxUnixSeconds = 253402300799;

    /// <summary><c>&lt;home&gt;/limits/claude.json</c>.</summary>
    public static string PathOf(string home) => Path.Combine(home, "limits", "claude.json");

    /// <summary>Two <c>resets_at</c> within this many seconds are the same window.</summary>
    public const double SameWindowSeconds = 60;

    /// <summary>
    /// Sessions that answer at the same time report the use a little out of order: a newer value lower by at most this
    /// many percent points is such a dip, not a reset.
    /// </summary>
    public const double DipPoints = 5;

    /// <summary>
    /// The user redeemed a limit reset: the use of the window fell, though its <c>resets_at</c> stays the same (the week
    /// still ends at its usual time). <paramref name="now"/> is the newer value.
    /// </summary>
    public static bool WasReset(double before, double now) => before - now > DipPoints;

    /// <summary>
    /// Brings the windows of the Claude <paramref name="records"/> (the reviewers too: one account pays for all) into the
    /// file, the oldest first. A record holds them as <c>adapter_state.rate_limits</c> (<c>percent</c>, <c>resets_at</c>)
    /// with the time <c>rate_limits_at</c>; one without the time, or older than the file, is skipped. The file is written
    /// only when something changed.
    /// </summary>
    public static void Take(string home, IEnumerable<JsonObject> records)
    {
        var path = PathOf(home);
        var (limits, captured) = Stored(path);
        var before = limits;
        var seen = captured;
        foreach (var (at, windows) in records.Select(Windows).OfType<(DateTimeOffset At, JsonObject Windows)>().OrderBy(r => r.At))
        {
            if (seen is null || at >= seen)
            {
                (limits, seen) = (Merge(limits, windows), at);
            }
        }

        if (limits is null || (seen == captured && JsonNode.DeepEquals(before, limits)))
        {
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        AiflowJson.Write(path, new JsonObject { ["captured_at"] = Time.Iso(seen!.Value), ["rate_limits"] = limits.DeepClone() });
    }

    // the windows of a record in the form of the file and their time in whole seconds, as the file keeps it
    private static (DateTimeOffset At, JsonObject Windows)? Windows(JsonObject record)
    {
        if (JsonRead.AsString(record["tool"]) != CliCatalog.Claude || record["adapter_state"] is not JsonObject state
            || state["rate_limits"] is not JsonObject limits || Time.ParseIso(JsonRead.AsString(state["rate_limits_at"])) is not { } at)
        {
            return null;
        }

        var windows = new JsonObject();
        foreach (var (key, value) in limits)
        {
            if (value is JsonObject w && Number(w["percent"]) is { } percent && double.IsFinite(percent))
            {
                var window = new JsonObject { ["used_percentage"] = percent };
                if (Number(w["resets_at"]) is { } reset && reset > 0) // 0: the holder knows no time
                {
                    window["resets_at"] = reset;
                }

                windows[key] = window;
            }
        }

        return windows.Count > 0 ? (DateTimeOffset.FromUnixTimeSeconds(at.ToUnixTimeSeconds()), windows) : null;
    }

    /// <summary>
    /// The windows of <paramref name="fresh"/> over those of <paramref name="stored"/>, one by one: a later
    /// <c>resets_at</c> (a new window) replaces the stored one; an earlier one (a stale value of the previous window)
    /// is ignored; the same window keeps the larger <c>used_percentage</c>, except after a redeemed limit reset
    /// (<see cref="WasReset"/>). A window the fresh input lacks stays as stored; a window without a reset time is taken
    /// as given.
    /// </summary>
    public static JsonObject Merge(JsonObject? stored, JsonObject fresh)
    {
        var merged = (JsonObject)fresh.DeepClone();
        foreach (var (key, old) in stored ?? [])
        {
            if (old is not JsonObject before)
            {
                continue;
            }

            if (merged[key] is not JsonObject now)
            {
                merged[key] = before.DeepClone();
                continue;
            }

            if (Number(before["resets_at"]) is not { } oldReset || Number(now["resets_at"]) is not { } newReset)
            {
                continue;
            }

            if (newReset < oldReset - SameWindowSeconds)
            {
                merged[key] = before.DeepClone();
            }
            else if (newReset <= oldReset + SameWindowSeconds
                && Number(before["used_percentage"]) is { } oldUsed
                && (Number(now["used_percentage"]) is not { } newUsed || (oldUsed > newUsed && !WasReset(oldUsed, newUsed))))
            {
                now["used_percentage"] = before["used_percentage"]!.DeepClone();
            }
        }

        return merged;
    }

    // the windows of the file and their time; nothing: no file, a marker, a damaged or unreadable file
    private static (JsonObject? Limits, DateTimeOffset? At) Stored(string path)
    {
        try
        {
            return File.Exists(path) && AiflowJson.Read(path) is JsonObject file && file["rate_limits"] is JsonObject limits
                ? (limits, Time.ParseIso(JsonRead.AsString(file["captured_at"])))
                : (null, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return (null, null);
        }
    }

    /// <summary>The provider of the file: no file → <c>no_data/no_snapshot</c>, marker → <c>no_data/no_subscription</c>.</summary>
    public static ProviderData Read(string home)
    {
        var path = PathOf(home);
        if (!File.Exists(path))
        {
            return Empty("no_data", LimitReasons.NoSnapshot, null);
        }

        if (AiflowJson.Read(path) is not JsonObject file)
        {
            return Empty("error", LimitReasons.BadResponse, null);
        }

        var at = Time.ParseIso(JsonRead.AsString(file["captured_at"]));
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
            JsonValueKind.Number => double.Parse(AiflowJson.NumberText(v), CultureInfo.InvariantCulture),
            JsonValueKind.String when double.TryParse(v.GetValue<string>(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
            _ => null,
        };
    }
}
