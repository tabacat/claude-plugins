using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Aiflow.Core;

/// <summary>
/// The user's amendments of a task (<c>active_amendments</c>, <c>moved_amendments</c>, <c>amend_marker</c>,
/// <c>amend_marker_n</c>, <c>unplanned_amendments</c>, <c>amendment_numbers</c> of <c>aiflow_core.py</c>).
/// </summary>
public static partial class Amendments
{
    /// <summary><c>active_amendments</c>: the amendments that stay a part of the task (no <c>moved_to</c>).</summary>
    public static List<JsonObject> Active(JsonObject t) => All(t).Where(a => !Py.Truthy(a["moved_to"])).ToList();

    /// <summary><c>moved_amendments</c>: the amendments moved out to another task.</summary>
    public static List<JsonObject> Moved(JsonObject t) => All(t).Where(a => Py.Truthy(a["moved_to"])).ToList();

    /// <summary><c>amend_marker</c>: the number of an amendment in its PR comment.</summary>
    public static string Marker(long n) => $"<!-- aiflow:amend n={n.ToString(CultureInfo.InvariantCulture)} -->";

    /// <summary>
    /// <c>amend_marker_n</c>: the amendment number of a PR comment; a comment of the old format (only
    /// <see cref="Comments.AmendMarker"/>) has it in its heading. Null when the comment is not an amendment.
    /// </summary>
    public static long? MarkerNumber(string? body)
    {
        body ??= string.Empty;
        var m = MarkerRegex().Match(body);
        if (m.Success)
        {
            return Number(m.Groups[1].Value);
        }

        if (body.Contains(Comments.AmendMarker, StringComparison.Ordinal))
        {
            m = OldHeadingRegex().Match(body);
            return m.Success ? Number(m.Groups[1].Value) : null;
        }

        return null;
    }

    /// <summary>
    /// <c>unplanned_amendments</c>: the user's amendments that are not in the plan yet: the planner has not got them,
    /// or got them after its last <c>plan_ready</c> report (<c>plan_at</c>). Moved amendments do not count.
    /// </summary>
    public static List<JsonObject> Unplanned(JsonObject t)
    {
        var planAt = Iso(t["plan_at"]);
        return Active(t).Where(a => !Py.Truthy(a["delivered_at"]) || Time.After(Iso(a["delivered_at"]), planAt)).ToList();
    }

    /// <summary><c>amendment_numbers</c>: "№1, №3".</summary>
    public static string Numbers(IEnumerable<JsonObject> items)
    {
        var sign = Lang.L("№", "#");
        return string.Join(", ", items.Select(a => sign + Py.Str(a["n"])));
    }

    /// <summary>
    /// <c>amend_list</c> of <c>aiflow_prompts.py</c>: the amendments as the prompts and the reviewer brief list them,
    /// "Amendment 2 (user, 2026-12-13 08:00):" and the text.
    /// </summary>
    public static string List(IEnumerable<JsonObject> items) => string.Join("\n\n", items.Select(a =>
    {
        var at = Py.Str(a["at"]);
        at = (at.Length > 16 ? at[..16] : at).Replace('T', ' ');
        var author = Py.Truthy(a["author"]) ? Py.Str(a["author"]) : "user";
        return $"Amendment {Py.Str(a["n"])} ({author}, {at}):\n{Py.Str(a["text"]).Trim()}";
    }));

    private static IEnumerable<JsonObject> All(JsonObject t) =>
        (Py.Or(t["amendments"], null) as JsonArray ?? []).OfType<JsonObject>();

    private static string? Iso(JsonNode? node) => Py.Truthy(node) ? Py.Str(node) : null;

    private static long? Number(string digits) =>
        long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    [GeneratedRegex("<!-- aiflow:amend n=([0-9]+) -->", RegexOptions.CultureInvariant)]
    private static partial Regex MarkerRegex();

    [GeneratedRegex(@"\*\*(?:Addition to the task, #|Дополнение к задаче №)([0-9]+)\*\*", RegexOptions.CultureInvariant)]
    private static partial Regex OldHeadingRegex();
}
