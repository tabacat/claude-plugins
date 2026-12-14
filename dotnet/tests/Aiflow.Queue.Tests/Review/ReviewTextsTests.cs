using System.Text.Json.Nodes;
using Aiflow.Queue.Review;

namespace Aiflow.Queue.Tests.Review;

/// <summary>
/// The human comments and the amendments in the reviewer's brief: <c>test_dispatcher.py</c>
/// <c>EntryModuleNames.test_comment_without_a_date_does_not_break_the_review</c> and <c>test_amend_moved.py</c>
/// <c>MovedIsIgnored.test_brief_sections</c>, <c>MovedIsIgnored.test_human_comments</c>.
/// </summary>
public sealed class ReviewTextsTests
{
    private const string At = "2026-12-13T08:00:00+00:00";

    [Fact]
    public void CommentWithoutADateDoesNotBreakTheReview()
    {
        // a review with an empty date: the latest mark is still found
        var late = Obj("""{"createdAt": "2026-11-21T10:00:00Z", "body": "поправь", "author": {"login": "me"}}""");
        var reviews = new[] { Obj("""{"submitted_at": ""}"""), Obj("""{"submitted_at": "2026-11-20T10:00:00Z"}""") };
        Assert.Equal(["поправь"], ReviewTexts.HumanComments([late], reviews, null).Select(c => Py.Str(c["text"])));
    }

    [Fact]
    public void MovedAmendmentIsNotInTheBriefAsActive()
    {
        var text = ReviewTexts.FormatAmendments(Sample());
        var parts = text.Split("# Amendments moved to other tasks");
        Assert.Equal(2, parts.Length);
        Assert.Contains("keep it", parts[0], StringComparison.Ordinal);
        Assert.DoesNotContain("indicator", parts[0], StringComparison.Ordinal);
        Assert.Contains("Amendment 1 → task panel-y: indicator", parts[1], StringComparison.Ordinal);
        Assert.DoesNotContain("more", parts[1], StringComparison.Ordinal);
        Assert.DoesNotContain("keep it", parts[1], StringComparison.Ordinal);
    }

    [Fact]
    public void CommentsOfAMovedAmendmentAreNotHumanComments()
    {
        string Human(string rest) => ReviewTexts.HumanMarker + "\n" + rest;
        var bodies = new[]
        {
            Human($"{Comments.AmendMarker}\n{Amendments.Marker(1)}\n**Addition**\n\nindicator"),
            Human($"{Comments.AmendMarker}\n{Amendments.Marker(2)}\n**Addition**\n\nkeep it"),
            Human("indicator\nmore"),
            Human("please rename it"),
            Human($"{Comments.AmendMarker}\n**Addition to the task, #1**\n\nindicator\nmore\n"),
            Human($"{Comments.AmendMarker}\n**Дополнение к задаче №1**\n\nindicator\nmore\n"),
        };
        var comments = bodies.Select(b => new JsonObject
        {
            ["body"] = b,
            ["createdAt"] = "2026-12-13T10:00:00+00:00",
            ["author"] = new JsonObject { ["login"] = "u" },
        }).ToList();
        var left = ReviewTexts.HumanComments(comments, [], null, Sample());
        Assert.Equal(2, left.Count);
        Assert.EndsWith("keep it", Py.Str(left[0]["text"]), StringComparison.Ordinal);
        Assert.EndsWith("rename it", Py.Str(left[1]["text"]), StringComparison.Ordinal);
        Assert.Equal(6, ReviewTexts.HumanComments(comments, [], null).Count);
    }

    private static JsonObject Obj(string text) => (JsonObject)PyJson.Parse(text)!;

    private static JsonObject Sample() => new()
    {
        ["id"] = "panel-x",
        ["amendments"] = new JsonArray(
            Amendment(1, "indicator\nmore", new JsonObject { ["moved_to"] = "panel-y", ["moved_at"] = At }),
            Amendment(2, "keep it", [])),
    };

    private static JsonObject Amendment(int n, string text, JsonObject extra)
    {
        var a = new JsonObject
        {
            ["n"] = n,
            ["text"] = text,
            ["at"] = At,
            ["source"] = "cli",
            ["author"] = null,
            ["delivered_at"] = null,
        };
        foreach (var (key, value) in extra)
        {
            a[key] = value?.DeepClone();
        }

        return a;
    }
}
