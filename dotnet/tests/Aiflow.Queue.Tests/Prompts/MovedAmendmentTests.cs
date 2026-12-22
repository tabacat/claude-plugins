using System.Text.Json.Nodes;
using static Aiflow.Queue.Prompts.Prompts;

namespace Aiflow.Queue.Tests.Prompts;

/// <summary><c>MovedIsIgnored.test_launch_and_unplanned</c> of <c>test_amend_moved.py</c>: a moved amendment is not delivered.</summary>
public sealed class MovedAmendmentTests : PromptTests
{
    [Fact]
    public void LaunchAndUnplanned()
    {
        var t = new JsonObject
        {
            ["id"] = "panel-x",
            ["amendments"] = new JsonArray(Amendment(1, "moved one", new JsonObject { ["moved_to"] = "panel-y" })),
        };
        Assert.Equal(string.Empty, LaunchAmendments(t));
        Assert.Empty(Amendments.Unplanned(t));
        t["amendments"]!.AsArray().Add(Amendment(2, "active one"));
        Assert.Contains("active one", LaunchAmendments(t), StringComparison.Ordinal);
        Assert.DoesNotContain("moved one", LaunchAmendments(t), StringComparison.Ordinal);
        MarkDelivered(t, "launch");
        Assert.Null(t["amendments"]![0]!["delivered_at"]);
        Assert.True(JsonRead.Truthy(t["amendments"]![1]!["delivered_at"]));
    }

    [Fact]
    public void MarkDeliveredStampsTheTimeAndTheWay()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 13, 8, 0, 0, TimeSpan.Zero));
        var t = new JsonObject
        {
            ["id"] = "panel-x",
            ["amendments"] = new JsonArray(
                Amendment(1, "old", new JsonObject { ["delivered_at"] = "2026-12-01T00:00:00+00:00", ["via"] = "hook" }),
                Amendment(2, "new")),
        };
        MarkDelivered(t, "launch", clock);
        Assert.Equal("2026-12-01T00:00:00+00:00", JsonRead.Str(t["amendments"]![0]!["delivered_at"]));
        Assert.Equal("hook", JsonRead.Str(t["amendments"]![0]!["via"]));
        Assert.Equal(Time.Iso(clock), JsonRead.Str(t["amendments"]![1]!["delivered_at"]));
        Assert.Equal("launch", JsonRead.Str(t["amendments"]![1]!["via"]));
    }

    /// <summary><c>amendment</c> of <c>test_amend_moved.py</c>.</summary>
    private static JsonObject Amendment(int n, string text, JsonObject? extra = null)
    {
        var a = new JsonObject
        {
            ["n"] = n,
            ["at"] = "2026-12-13T08:00:00+00:00",
            ["text"] = text,
            ["source"] = "cli",
            ["author"] = null,
            ["delivered_at"] = null,
        };
        foreach (var (key, value) in extra ?? [])
        {
            a[key] = value?.DeepClone();
        }

        return a;
    }
}
