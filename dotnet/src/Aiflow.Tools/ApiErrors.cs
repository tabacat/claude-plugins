using System.Globalization;
using System.Security;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Tools;

/// <summary>A session stopped on the usage limit: the error text, when it was said and when the limit resets.</summary>
public sealed record LimitHit(string Text, string At, DateTimeOffset? Reset);

/// <summary>
/// API errors at the end of a Claude session (<c>reset_time</c>, <c>last_api_error</c>, <c>limit_error</c>,
/// <c>transient_api_error</c> of <c>aiflow_usage.py</c>). Claude Code writes an API error into the transcript as a record
/// with <c>isApiErrorMessage</c>.
/// </summary>
public static partial class ApiErrors
{
    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    private static readonly string[] TransientKinds =
        ["server_error", "overloaded_error", "overloaded", "unknown", "api_error", "timeout"];

    /// <summary>
    /// <c>reset_time</c>: when the limit resets, by the words of Claude Code: "resets 1:50pm (America/New_York)",
    /// "resets Dec 3, 9am". <paramref name="saidAt"/> is when it was said: a time without a date is the next one after
    /// it. The zone is the one in brackets; without it, or when it is unknown, the local offset at
    /// <paramref name="saidAt"/> (Claude Code writes the time in the zone of this machine). The result is UTC.
    /// </summary>
    public static DateTimeOffset? ResetTime(string? text, DateTimeOffset saidAt)
    {
        var m = Reset().Match(text ?? string.Empty);
        if (!m.Success)
        {
            return null;
        }

        var hour = (int.Parse(m.Groups["h"].Value, CultureInfo.InvariantCulture) % 12)
            + (m.Groups["ap"].Value.Equals("pm", StringComparison.OrdinalIgnoreCase) ? 12 : 0);
        var minute = m.Groups["m"].Success ? int.Parse(m.Groups["m"].Value, CultureInfo.InvariantCulture) : 0;
        var zone = m.Groups["tz"].Success ? Zone(m.Groups["tz"].Value.Trim()) : null;

        // Python compares and shifts datetimes of one tzinfo by their wall time; the offset of the result is the
        // zone's offset at that wall time (fold=0), or the fixed local offset when there is no zone
        var local = zone is null ? saidAt.ToLocalTime() : TimeZoneInfo.ConvertTime(saidAt, zone);
        var wall = local.DateTime;
        DateTime at;
        try
        {
            var mon = m.Groups["mon"].Success ? m.Groups["mon"].Value[..3].ToLowerInvariant() : null;
            var month = mon is null ? 0 : Array.IndexOf(Months, mon) + 1;
            if (month > 0)
            {
                at = new DateTime(wall.Year, month, int.Parse(m.Groups["day"].Value, CultureInfo.InvariantCulture), hour, minute, 0);
                if (at < wall.AddDays(-1))
                {
                    at = new DateTime(at.Year + 1, at.Month, at.Day, at.Hour, at.Minute, 0);
                }
            }
            else
            {
                at = new DateTime(wall.Year, wall.Month, wall.Day, hour, minute, 0);
                if (at <= wall)
                {
                    at = at.AddDays(1);
                }
            }
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }

        var offset = zone is null ? local.Offset : Offset(zone, at);
        return new DateTimeOffset(at, offset).ToUniversalTime();
    }

    /// <summary>
    /// <c>last_api_error</c>: the session's last turn ended in an API error → <c>{"error", "status", "text", "at"}</c>,
    /// else null. The last record of the conversation counts: a session woken after the error no longer has it.
    /// </summary>
    public static JsonObject? LastApiError(string? sessionId, TimeProvider? clock = null)
    {
        if (string.IsNullOrEmpty(sessionId) || Transcripts.MainFiles(sessionId) is not [var file, ..]
            || Transcripts.Tail(file, 200_000) is not { } tail)
        {
            return null;
        }

        foreach (var line in Enumerable.Reverse(TextTools.SplitLines(tail)))
        {
            if (!AiflowJson.TryParse(line, out var node) || node is not JsonObject obj
                || JsonRead.AsString(obj["type"]) is not ("user" or "assistant") || JsonRead.Truthy(obj["isSidechain"])
                || JsonRead.Truthy(obj["isMeta"]))
            {
                continue;
            }

            if (JsonRead.AsString(obj["type"]) == "user" || !JsonRead.Truthy(obj["isApiErrorMessage"]))
            {
                return null;  // a new message came after the error, or the turn did not end in an error
            }

            var parts = (obj["message"] as JsonObject)?["content"];
            var text = JsonRead.AsString(parts) ?? string.Join(" ", (parts as JsonArray ?? []).OfType<JsonObject>()
                .Select(b => JsonRead.Truthy(b["text"]) ? JsonRead.Str(b["text"]) : string.Empty));
            var at = Time.ParseIso(JsonRead.AsString(obj["timestamp"])) ?? Time.Now(clock);
            return new JsonObject
            {
                ["error"] = obj["error"]?.DeepClone(),
                ["status"] = obj["apiErrorStatus"]?.DeepClone(),
                ["text"] = text.Trim(),
                ["at"] = Time.Iso(at),
            };
        }

        return null;
    }

    /// <summary>
    /// <c>limit_error</c>: the session stopped on the usage limit: its last turn ended in the API error
    /// <c>rate_limit</c> (429). More reliable than the text of the session, where "limit" can be about the task.
    /// </summary>
    public static LimitHit? LimitError(string? sessionId, TimeProvider? clock = null)
    {
        if (LastApiError(sessionId, clock) is not { } hit || !IsLimit(hit))
        {
            return null;
        }

        var text = JsonRead.Str(hit["text"]);
        var at = JsonRead.Str(hit["at"]);
        return new LimitHit(text, at, ResetTime(text, Time.ParseIso(at)!.Value));
    }

    /// <summary>
    /// <c>transient_api_error</c>: the turn ended in a failure of the connection to the API (no answer, 5xx, overload),
    /// not in the limit or a refused request: the session can go on when the connection is back. → <c>{"text", "at"}</c>.
    /// </summary>
    public static JsonObject? TransientApiError(string? sessionId, TimeProvider? clock = null)
    {
        if (LastApiError(sessionId, clock) is not { } hit || IsLimit(hit))
        {
            return null;
        }

        var text = JsonRead.Str(hit["text"]);
        if (TransientKinds.Contains(JsonRead.AsString(hit["error"])) || Status(hit["status"]) >= 500 || Transient().IsMatch(text))
        {
            return new JsonObject { ["text"] = text, ["at"] = hit["at"]?.DeepClone() };
        }

        return null;
    }

    // hit["error"] == "rate_limit" or hit["status"] == 429
    private static bool IsLimit(JsonObject hit) =>
        JsonRead.AsString(hit["error"]) == "rate_limit"
        || (hit["status"] is JsonValue v && v.GetValueKind() == JsonValueKind.Number
            && double.Parse(AiflowJson.NumberText(v), CultureInfo.InvariantCulture) == 429);

    // int(status) if str(status or "").isdigit() else 0
    private static long Status(JsonNode? status)
    {
        var s = JsonRead.Truthy(status) ? JsonRead.Str(status) : string.Empty;
        if (s.Length == 0 || !s.All(char.IsAsciiDigit))
        {
            return 0;
        }

        return long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : long.MaxValue;
    }

    private static TimeZoneInfo? Zone(string id)
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException
            or SecurityException)
        {
            return null;
        }
    }

    // utcoffset of the wall time with fold=0: an ambiguous time is the first one (the larger offset), a time in a gap
    // takes the offset before the change
    private static TimeSpan Offset(TimeZoneInfo zone, DateTime wall)
    {
        if (zone.IsAmbiguousTime(wall))
        {
            return zone.GetAmbiguousTimeOffsets(wall).Max();
        }

        return zone.IsInvalidTime(wall) ? zone.GetUtcOffset(wall.AddDays(-1)) : zone.GetUtcOffset(wall);
    }

    [GeneratedRegex(@"resets?\s+(?:(?<mon>[A-Za-z]{3,9})\.?\s+(?<day>[0-9]{1,2}),?\s+(?:at\s+)?)?(?<h>[0-9]{1,2})(?::(?<m>[0-9]{2}))?\s*(?<ap>am|pm)\b(?:\s*\((?<tz>[^)]+)\))?", RegexOptions.IgnoreCase)]
    private static partial Regex Reset();

    [GeneratedRegex("No response from API|Connection error|ECONNRESET|ETIMEDOUT|socket hang up|fetch failed|Overloaded|Internal server error|timed out", RegexOptions.IgnoreCase)]
    private static partial Regex Transient();
}
