using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Review;

/// <summary>
/// The texts of the review that come from the PR and the task: the markers of the review comments, the human
/// comments, the amendments and the user's own message (<c>review.py</c>).
/// </summary>
public static class ReviewTexts
{
    /// <summary><c>REVIEW_MARKER</c>: the review of the bot.</summary>
    public const string ReviewMarker = "<!-- ai-review -->";

    /// <summary><c>REPLY_MARKER</c>: a reply of the worker.</summary>
    public const string ReplyMarker = "<!-- ai-review-reply -->";

    /// <summary><c>HUMAN_MARKER</c>: a comment of the human.</summary>
    public const string HumanMarker = "<!-- human -->";

    /// <summary><c>strip_markers</c>: the text without the three markers, stripped.</summary>
    public static string StripMarkers(string text)
    {
        foreach (var m in new[] { ReviewMarker, ReplyMarker, HumanMarker })
        {
            text = text.Replace(m, string.Empty, StringComparison.Ordinal);
        }

        return text.Trim(Reviewer.PyWhitespace);
    }

    /// <summary>
    /// <c>moved_comment</c>: the comment is an amendment moved out to another task: by the number of its marker; old
    /// comments and amendments from a plain PR comment by their text.
    /// </summary>
    public static bool MovedComment(string body, IReadOnlyList<JsonObject> moved)
    {
        if (moved.Count == 0)
        {
            return false;
        }

        if (Amendments.MarkerNumber(body) is { } n)
        {
            return moved.Any(a => Py.Int(a["n"]) == n && a["n"] is JsonValue v && v.GetValueKind() == System.Text.Json.JsonValueKind.Number);
        }

        var text = StripMarkers(body);
        return moved.Any(a => text == (Py.Truthy(a["text"]) ? Py.Str(a["text"]) : string.Empty).Trim(Reviewer.PyWhitespace));
    }

    /// <summary>
    /// <c>human_comments</c>: the human's comments (with <see cref="HumanMarker"/>, or plain ones not from a bot) the
    /// worker has not answered yet: later than the last review round, the last worker reply and
    /// <paramref name="floor"/>. A comment of an amendment moved to another task is left out.
    /// </summary>
    public static List<JsonObject> HumanComments(IEnumerable<JsonObject> comments, IEnumerable<JsonObject> reviews,
        string? floor, JsonObject? task = null)
    {
        var list = comments.ToList();
        var moved = Amendments.Moved(task ?? []);
        var marks = reviews.Select(rv => Text(rv["submitted_at"])).ToList();
        marks.AddRange(list.Where(c => Text(c["body"]).Contains(ReplyMarker, StringComparison.Ordinal))
            .Select(c => Text(c["createdAt"])));
        if (!string.IsNullOrEmpty(floor))
        {
            marks.Add(floor);
        }

        var watermark = string.Empty;
        DateTimeOffset? best = null;
        foreach (var m in marks)
        {
            var at = Time.ParseIso(m) ?? DateTimeOffset.MinValue;
            if (best is null || at > best)
            {
                best = at;
                watermark = m;
            }
        }

        return list
            .Where(c => (Text(c["body"]).TrimStart(Reviewer.PyWhitespace).StartsWith(HumanMarker, StringComparison.Ordinal)
                    || Comments.IsHumanComment(c))
                && Time.After(Py.AsString(c["createdAt"]), watermark)
                && !MovedComment(Text(c["body"]), moved))
            .Select(c => new JsonObject
            {
                ["author"] = (Py.Or(c["author"], null) as JsonObject)?["login"]?.DeepClone(),
                ["text"] = StripMarkers(Text(c["body"])),
                ["at"] = c["createdAt"]?.DeepClone(),
            })
            .ToList();
    }

    /// <summary>
    /// <c>format_amendments</c>: the user's amendments for the reviewer's brief, and the amendments moved to other
    /// tasks, which it must not require.
    /// </summary>
    public static string FormatAmendments(JsonObject? task)
    {
        var items = Amendments.Active(task ?? []);
        var moved = Amendments.Moved(task ?? []);
        var output = string.Empty;
        if (items.Count > 0)
        {
            output = "# User amendments to the task\n\nThey are a part of the task, equal to the plan: changes for them are "
                + "not work outside the plan. Check that they are done.\n\n" + Aiflow.Queue.Prompts.Prompts.AmendList(items) + "\n";
        }

        if (moved.Count > 0)
        {
            var lines = string.Join("\n", moved.Select(a =>
            {
                var first = Py.SplitLines((Py.Truthy(a["text"]) ? Py.Str(a["text"]) : string.Empty).Trim(Reviewer.PyWhitespace))
                    .FirstOrDefault() ?? string.Empty;
                return $"Amendment {Py.Str(a["n"])} → task {Py.Str(a["moved_to"])}: {first}";
            }));
            output += "\n# Amendments moved to other tasks\n\nNot part of this PR. Do not require them: a finding that "
                + "asks for the work of a moved amendment is not valid.\n\n" + lines + "\n";
        }

        return output;
    }

    /// <summary>
    /// <c>user_message_section</c>: the user's own message, as written, when the coordinator worded the task text.
    /// </summary>
    public static string UserMessageSection(JsonObject? task)
    {
        var said = (Py.Truthy(task?["user_message"]) ? Py.Str(task!["user_message"]) : string.Empty).Trim(Reviewer.PyWhitespace);
        if (said.Length == 0)
        {
            return string.Empty;
        }

        return "\n## The user's own message, as written\n\nThe text above is the coordinator's wording of it. A request "
            + "that is here and not in the text is a part of the task too.\n\n" + said + "\n";
    }

    private static string Text(JsonNode? node) => Py.Truthy(node) ? Py.Str(node) : string.Empty;
}
