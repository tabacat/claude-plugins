using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Testing;
using Aiflow.View;

namespace Aiflow.View.Tests;

public sealed class ReviewViewTests : IDisposable
{
    private readonly TempProject _proj = new();

    public void Dispose() => _proj.Dispose();

    [Fact]
    public void Build_uses_snapshot_attaches_late_human_threads_and_normalizes_merged()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 1, 2, 12, 0, 0, TimeSpan.Zero));
        var store = new Store(_proj.Root, clock);
        store.SaveTask(new JsonObject
        {
            ["id"] = "t1",
            ["title"] = "Demo",
            ["state"] = "merged",
            ["pr"] = 15,
            ["pr_state"] = "merged",
        });

        AiflowJson.Write(store.ReviewSnapshotPath("t1"), new JsonObject
        {
            ["pr"] = 15,
            ["fetched_at"] = "2026-01-02T11:55:00Z",
            ["rounds"] = new JsonArray(
                new JsonObject
                {
                    ["round"] = 1,
                    ["max_rounds"] = 3,
                    ["status"] = "approved",
                    ["at"] = "2026-01-02T11:50:00Z",
                    ["summary"] = "LGTM",
                    ["reviewer_sid"] = "rev-sid-1",
                    ["general_comments"] = new JsonArray(),
                }),
            ["threads"] = new JsonArray(
                new JsonObject
                {
                    ["id"] = "PRRT_human",
                    ["comment_id"] = 777,
                    ["path"] = "a.cs",
                    ["line"] = 5,
                    ["is_resolved"] = false,
                    ["round"] = null,
                    ["comments"] = new JsonArray(new JsonObject
                    {
                        ["id"] = 777,
                        ["author"] = "alice",
                        ["role"] = "human",
                        ["body"] = "Post-review note",
                        ["created_at"] = "2026-01-02T11:54:00Z",
                    }),
                }),
        });

        var view = ReviewView.Build(store, "t1", "https://github.com/acme/repo", clock);

        Assert.Equal(15L, JsonRead.Int(view["pr"]));
        Assert.Equal("https://github.com/acme/repo/pull/15", JsonRead.AsString(view["pr_url"]));
        var round = Assert.Single((JsonArray)view["rounds"]!)!.AsObject();
        Assert.Equal("merged", JsonRead.AsString(round["status"]));
        Assert.Equal("rev-sid-1", JsonRead.AsString(round["reviewer_sid"]));
        var thread = Assert.Single((JsonArray)round["threads"]!)!.AsObject();
        Assert.Equal("PRRT_human", JsonRead.AsString(thread["id"]));
    }

    [Fact]
    public void Build_falls_back_to_review_json_when_snapshot_is_missing()
    {
        var store = _proj.Store;
        store.SaveTask(new JsonObject
        {
            ["id"] = "old",
            ["title"] = "Old task",
            ["state"] = "in_review",
            ["pr"] = 9,
        });
        AiflowJson.Write(Path.Combine(store.Runs, "old", "review.json"), new JsonObject
        {
            ["at"] = "2026-01-01T09:00:00Z",
            ["pr"] = 9,
            ["round"] = 1,
            ["max_rounds"] = 3,
            ["status"] = "changes_requested",
            ["summary"] = "Fix tests",
            ["comments"] = new JsonArray(new JsonObject
            {
                ["severity"] = "blocking",
                ["file"] = "foo.cs",
                ["line"] = 10,
                ["text"] = "Missing test",
            }),
        });

        var view = ReviewView.Build(store, "old", "https://github.com/acme/repo");

        Assert.Null(view["fetched_at"]);
        var round = Assert.Single((JsonArray)view["rounds"]!)!.AsObject();
        Assert.Equal("changes_requested", JsonRead.AsString(round["status"]));
        Assert.Equal("Fix tests", JsonRead.AsString(round["summary"]));
        var gc = Assert.Single((JsonArray)round["general_comments"]!)!.AsObject();
        Assert.Equal("Missing test", JsonRead.AsString(gc["text"]));
    }

    [Fact]
    public void Build_reads_plan_review_and_live_phases()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 1, 2, 12, 0, 0, TimeSpan.Zero));
        var store = new Store(_proj.Root, clock);
        store.SaveTask(new JsonObject
        {
            ["id"] = "live",
            ["title"] = "Live",
            ["state"] = "in_review",
            ["pr"] = 22,
        });
        AiflowJson.Write(store.PlanReviewPath("live"), new JsonObject
        {
            ["at"] = "2026-01-02T11:00:00Z",
            ["pr"] = 22,
            ["status"] = "findings",
            ["summary"] = "2 findings",
            ["hosted_sid"] = "plan-rev-sid",
            ["findings"] = new JsonArray(new JsonObject
            {
                ["severity"] = "blocking",
                ["section"] = "Files",
                ["text"] = "Missing test file",
            }),
        });
        AiflowJson.Write(Path.Combine(store.Runs, "live", "phase.json"), new JsonObject
        {
            ["pid"] = Environment.ProcessId,
            ["phase"] = "reviewer",
            ["round"] = 2,
            ["since"] = "2026-01-02T11:58:00Z",
            ["doing"] = "Reading diff",
            ["hosted_sid"] = "live-rev-sid",
        });

        var view = ReviewView.Build(store, "live", "https://github.com/acme/repo", clock);

        var active = view["active_round"] as JsonObject;
        Assert.NotNull(active);
        Assert.Equal("running", JsonRead.AsString(active["status"]));
        Assert.Equal(2L, JsonRead.Int(active["round"]));
        Assert.Equal("Reading diff", JsonRead.AsString(active["activity"]));
        Assert.Equal("live-rev-sid", JsonRead.AsString(active["reviewer_sid"]));

        var pr = view["plan_review"] as JsonObject;
        Assert.NotNull(pr);
        Assert.Equal("findings", JsonRead.AsString(pr["status"]));
        Assert.Equal("plan-rev-sid", JsonRead.AsString(pr["reviewer_sid"]));
        Assert.Single((JsonArray)pr["findings"]!);

        // Switch phase to plan_reviewer and verify live plan review status
        AiflowJson.Write(Path.Combine(store.Runs, "live", "phase.json"), new JsonObject
        {
            ["pid"] = Environment.ProcessId,
            ["phase"] = "plan_reviewer",
            ["since"] = "2026-01-02T11:59:00Z",
            ["doing"] = "Checking plan",
        });
        var view2 = ReviewView.Build(store, "live", "https://github.com/acme/repo", clock);
        Assert.Null(view2["active_round"]);
        Assert.Equal("running", JsonRead.AsString(view2["plan_review"]!["status"]));
    }
}
