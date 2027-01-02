using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Queue.Review;
using Aiflow.Testing;

namespace Aiflow.Queue.Tests.Review;

public sealed class ReviewSnapshotTests : IDisposable
{
    private readonly TempProject _proj = new();

    public void Dispose() => _proj.Dispose();

    [Fact]
    public void CleanBody_and_ClassifyRole_strip_markers_and_identify_roles()
    {
        Assert.Equal("Accepted: looks good", ReviewSnapshot.CleanBody("<!-- ai-review -->\nAccepted: looks good"));
        Assert.Equal("Fixed in abc123", ReviewSnapshot.CleanBody("<!-- ai-review-reply -->\nFixed in abc123"));
        Assert.Equal("Please rename", ReviewSnapshot.CleanBody("<!-- human -->\nPlease rename"));
        Assert.Equal("Clean", ReviewSnapshot.CleanBody("<!-- ai-review-plan -->\nClean"));

        Assert.Equal("worker", ReviewSnapshot.ClassifyRole("<!-- ai-review-reply -->\nfixed: done", "dev", "bot", false));
        Assert.Equal("reviewer", ReviewSnapshot.ClassifyRole("<!-- ai-review -->\nAccepted: ok", "bot", "bot", false));
        Assert.Equal("reviewer", ReviewSnapshot.ClassifyRole("**blocking**: missing null check", "bot", "bot", true));
        Assert.Equal("human", ReviewSnapshot.ClassifyRole("<!-- human -->\n**blocking**: wait", "bot", "bot", true));
        Assert.Equal("human", ReviewSnapshot.ClassifyRole("Can we simplify this?", "alice", "bot", true));
        Assert.Equal("blocking", ReviewSnapshot.ExtractSeverity("**blocking**: bad"));
        Assert.Equal("nit", ReviewSnapshot.ExtractSeverity("**необязательное**: typo"));
        Assert.Equal("question", ReviewSnapshot.ExtractSeverity("**question**: why?"));
    }

    [Fact]
    public void BuildThreads_handles_outdated_file_level_and_replies()
    {
        List<JsonObject> comments =
        [
            new()
            {
                ["id"] = 101L,
                ["pull_request_review_id"] = 500L,
                ["path"] = "src/App.cs",
                ["line"] = null,
                ["original_line"] = 42L,
                ["original_start_line"] = 40L,
                ["side"] = "RIGHT",
                ["diff_hunk"] = "@@ -40,3 +40,5 @@\n+var x = 1;",
                ["body"] = "**blocking**: avoid magic number",
                ["created_at"] = "2026-01-01T10:00:00Z",
                ["user"] = "bot",
                ["avatar_url"] = "https://avatars.githubusercontent.com/u/1",
                ["html_url"] = "https://github.com/o/r/pull/7#discussion_r101",
            },
            new()
            {
                ["id"] = 102L,
                ["in_reply_to_id"] = 101L,
                ["path"] = "src/App.cs",
                ["body"] = "<!-- ai-review-reply -->\nfixed: extracted constant",
                ["created_at"] = "2026-01-01T10:05:00Z",
                ["user"] = "dev",
                ["avatar_url"] = "https://avatars.githubusercontent.com/u/2",
                ["html_url"] = "https://github.com/o/r/pull/7#discussion_r102",
            },
            new()
            {
                ["id"] = 201L,
                ["path"] = "README.md",
                ["subject_type"] = "file",
                ["line"] = null,
                ["original_line"] = null,
                ["diff_hunk"] = "@@ -1,1 +1,1 @@",
                ["body"] = "Nice docs!",
                ["created_at"] = "2026-01-01T10:10:00Z",
                ["user"] = "alice",
                ["html_url"] = "https://github.com/o/r/pull/7#discussion_r201",
            },
        ];
        List<JsonObject> reviews =
        [
            new()
            {
                ["id"] = 500L,
                ["state"] = "CHANGES_REQUESTED",
                ["body"] = "<!-- ai-review -->\nRound 1",
                ["submitted_at"] = "2026-01-01T10:00:00Z",
                ["user"] = "bot",
            },
        ];
        var states = new Dictionary<long, (string Thread, bool Resolved)>
        {
            [101L] = ("PRRT_1", true),
            [201L] = ("PRRT_2", false),
        };

        var threads = ReviewSnapshot.BuildThreads(comments, states, reviews, "bot");

        Assert.Equal(2, threads.Count);
        var t1 = (JsonObject)threads[0]!;
        Assert.Equal("PRRT_1", JsonRead.AsString(t1["id"]));
        Assert.Equal(42L, JsonRead.Int(t1["line"]));
        Assert.Equal(40L, JsonRead.Int(t1["start_line"]));
        Assert.True(JsonRead.Truthy(t1["is_resolved"]));
        Assert.True(JsonRead.Truthy(t1["is_outdated"]));
        Assert.Equal("blocking", JsonRead.AsString(t1["severity"]));
        Assert.Equal(1L, JsonRead.Int(t1["round"]));
        var c1 = (JsonArray)t1["comments"]!;
        Assert.Equal(2, c1.Count);
        Assert.Equal("reviewer", JsonRead.AsString(c1[0]!["role"]));
        Assert.Equal("worker", JsonRead.AsString(c1[1]!["role"]));
        Assert.Equal("fixed: extracted constant", JsonRead.AsString(c1[1]!["body"]));

        var t2 = (JsonObject)threads[1]!;
        Assert.Null(t2["line"]);
        Assert.Null(t2["diff_hunk"]);
        Assert.False(JsonRead.Truthy(t2["is_outdated"]));
        Assert.False(JsonRead.Truthy(t2["is_resolved"]));
        Assert.Equal("human", JsonRead.AsString(((JsonArray)t2["comments"]!)[0]!["role"]));
    }

    [Fact]
    public void Record_merges_multiple_rounds_without_JsonNode_parent_errors()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero));
        var store = new Store(_proj.Root, clock);

        ReviewSnapshot.Record(store, "t1", 7, "changes_requested", new JsonObject
        {
            ["round"] = 1,
            ["max_rounds"] = 3,
            ["at"] = "2026-01-01T12:00:00+00:00",
            ["summary"] = "Round 1 findings",
            ["comments"] = new JsonArray(new JsonObject { ["severity"] = "nit", ["text"] = "General nit" }),
        }, reviewerSid: "rev-1", clock: clock);

        clock.Now += TimeSpan.FromMinutes(10);
        var snap = ReviewSnapshot.Record(store, "t1", 7, "approved", new JsonObject
        {
            ["round"] = 2,
            ["max_rounds"] = 3,
            ["merge"] = "merged",
            ["at"] = "2026-01-01T12:10:00+00:00",
            ["summary"] = "All good",
        }, reviewerSid: "rev-2", clock: clock);

        var rounds = (JsonArray)snap["rounds"]!;
        Assert.Equal(2, rounds.Count);
        Assert.Equal("changes_requested", JsonRead.AsString(rounds[0]!["status"]));
        Assert.Equal("Round 1 findings", JsonRead.AsString(rounds[0]!["summary"]));
        Assert.Equal("rev-1", JsonRead.AsString(rounds[0]!["reviewer_sid"]));
        Assert.Equal("merged", JsonRead.AsString(rounds[1]!["status"]));
        Assert.Equal("All good", JsonRead.AsString(rounds[1]!["summary"]));

        var persisted = store.ReviewSnapshot("t1");
        Assert.NotNull(persisted);
        Assert.Equal(2, ((JsonArray)persisted["rounds"]!).Count);
    }

    [Fact]
    public void Threads_ReviewComments_projects_diff_hunk_and_Refresh_persists_snapshot()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 1, 2, 8, 0, 0, TimeSpan.Zero));
        var store = new Store(_proj.Root, clock);

        var runner = new FakeReviewRunner(_proj.Root);
        runner.Reviews.Add(new JsonObject
        {
            ["id"] = 10L,
            ["state"] = "CHANGES_REQUESTED",
            ["body"] = "<!-- ai-review -->\nNeeds fix",
            ["submitted_at"] = "2026-01-02T07:50:00Z",
            ["user"] = new JsonObject { ["login"] = "bot" },
        });
        runner.ReviewComments.Add(new JsonObject
        {
            ["id"] = 501L,
            ["pull_request_review_id"] = 10L,
            ["path"] = "src/Foo.cs",
            ["line"] = 12L,
            ["original_line"] = 12L,
            ["start_line"] = 10L,
            ["original_start_line"] = 10L,
            ["side"] = "RIGHT",
            ["subject_type"] = "line",
            ["diff_hunk"] = "@@ -10,3 +10,5 @@\n+return null;",
            ["body"] = "**blocking**: check null",
            ["created_at"] = "2026-01-02T07:50:00Z",
            ["user"] = new JsonObject { ["login"] = "bot", ["avatar_url"] = "https://avatars.githubusercontent.com/u/99" },
            ["author_association"] = "OWNER",
            ["html_url"] = "https://github.com/o/r/pull/42#discussion_r501",
        });
        runner.ThreadStates[501L] = false;

        var fetched = Threads.ReviewComments(runner, 1);
        Assert.Single(fetched);
        Assert.Equal("@@ -10,3 +10,5 @@\n+return null;", JsonRead.AsString(fetched[0]["diff_hunk"]));
        Assert.Equal("https://avatars.githubusercontent.com/u/99", JsonRead.AsString(fetched[0]["avatar_url"]));
        Assert.Equal(10L, JsonRead.Int(fetched[0]["start_line"]));

        var snap = ReviewSnapshot.Refresh(runner, store, "t1", 1, "bot", clock);
        Assert.Equal(1L, JsonRead.Int(snap["pr"]));
        Assert.Single((JsonArray)snap["rounds"]!);
        var thread = Assert.Single((JsonArray)snap["threads"]!)!.AsObject();
        Assert.Equal(501L, JsonRead.Int(thread["comment_id"]));
        Assert.Equal("@@ -10,3 +10,5 @@\n+return null;", JsonRead.AsString(thread["diff_hunk"]));
    }
}
