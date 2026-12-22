using System.Text.Json.Nodes;

namespace Aiflow.Core.Tests;

/// <summary>CI checks for the panel (<c>test_ci_checks.py</c>: <c>FromGhPrView</c>, <c>FromGraphql</c>) and <c>base_ci_summary</c>.</summary>
public sealed class CiTests
{
    private static readonly string[] Statuses =
        ["SUCCESS", "FAILURE", "TIMED_OUT", "STARTUP_FAILURE", "ACTION_REQUIRED", "CANCELLED", "SKIPPED", "NEUTRAL", "STALE"];

    [Fact]
    public void GhPrViewJobsGetTheRunIdFromTheAddress()
    {
        var rollup = new JsonArray(
            new JsonObject
            {
                ["name"] = "unit",
                ["conclusion"] = "FAILURE",
                ["status"] = "COMPLETED",
                ["workflowName"] = "CI",
                ["startedAt"] = "2026-12-12T10:01:00Z",
                ["detailsUrl"] = "https://github.com/o/r/actions/runs/123/job/456",
            },
            new JsonObject
            {
                ["name"] = "lint",
                ["conclusion"] = "SUCCESS",
                ["status"] = "COMPLETED",
                ["workflowName"] = "CI",
                ["startedAt"] = "2026-12-12T09:59:00Z",
                ["detailsUrl"] = "https://github.com/o/r/actions/runs/123/job/457",
            });
        var checks = Ci.Checks(rollup, "sha");
        Assert.Equal("2026-12-12T09:59:00Z", (string)checks["started_at"]!);
        Assert.Equal("", (string)checks["url"]!);
        foreach (var job in checks["jobs"]!.AsArray())
        {
            Assert.Equal(123, (long)job!["run_id"]!);
            Assert.Equal("CI", (string)job["workflow"]!);
            Assert.Equal("", (string)job["event"]!);
        }

        Assert.Equal(["failure", "success"], checks["jobs"]!.AsArray().Select(j => (string)j!["status"]!));
    }

    [Fact]
    public void NoRollupIsNoJobs() =>
        Assert.Equal("{\"sha\": \"sha\", \"started_at\": null, \"url\": \"\", \"jobs\": []}", AiflowJson.Line(Ci.Checks(null, "sha")));

    [Fact]
    public void SummaryCountsWithoutSkipped()
    {
        var rollup = new JsonArray(
            new JsonObject { ["name"] = "a", ["conclusion"] = "SUCCESS" },
            new JsonObject { ["name"] = "b", ["conclusion"] = "SKIPPED" },
            new JsonObject { ["name"] = "c", ["conclusion"] = "CANCELLED" },
            new JsonObject { ["name"] = "d", ["status"] = "IN_PROGRESS", ["conclusion"] = null },
            new JsonObject { ["context"] = "e", ["state"] = "SUCCESS" });
        Assert.Equal("{\"sha\": \"s\", \"total\": 4, \"passed\": 2, \"failed\": 1, \"pending\": 1}", AiflowJson.Line(Ci.Summary(rollup, "s")));
        Assert.Equal(5, Ci.Checks(rollup, "s")["jobs"]!.AsArray().Count);
    }

    [Fact]
    public void EveryStatusIsTheLowercaseConclusion()
    {
        var rollup = new JsonArray([.. Statuses.Select((s, i) => (JsonNode)Run("j" + i, s))]);
        Assert.Equal(Statuses.Select(s => s.ToLowerInvariant()), Jobs(rollup).Select(j => (string)j["status"]!));
    }

    [Fact]
    public void RunningAndQueued()
    {
        var rollup = new JsonArray(Run("a", null, "IN_PROGRESS"), Run("b", null, "QUEUED", runId: 11));
        Assert.Equal(["in_progress", "queued"], Jobs(rollup).Select(j => (string)j["status"]!));
    }

    [Fact]
    public void WaitingPendingAndRequested()
    {
        string[] states = ["WAITING", "PENDING", "REQUESTED"];
        var rollup = new JsonArray([.. states.Select(s => (JsonNode)Run(s.ToLowerInvariant(), null, s))]);
        Assert.Equal(["waiting", "pending", "requested"], Jobs(rollup).Select(j => (string)j["status"]!));
    }

    [Fact]
    public void NoteEqualToTheNameIsEmpty()
    {
        var job = Assert.Single(Jobs(new JsonArray(Run("lint", "SUCCESS", title: "lint"))));
        Assert.Equal("", (string)job["note"]!);
    }

    [Fact]
    public void StatusContextIsAJob()
    {
        string[] states = ["SUCCESS", "FAILURE", "ERROR", "PENDING", "EXPECTED"];
        var rollup = new JsonArray([.. states.Select((s, i) => (JsonNode)new JsonObject
        {
            ["__typename"] = "StatusContext",
            ["context"] = i == 0 ? "deploy" : "ctx" + i,
            ["state"] = s,
            ["targetUrl"] = "https://ci.example.test/" + (i + 1),
            ["createdAt"] = "2026-12-12T10:05:00Z",
            ["description"] = i == 0 ? "Deploy to preview" : null,
        })]);
        var jobs = Jobs(rollup);
        Assert.Equal(["success", "failure", "failure", "pending", "pending"], jobs.Select(j => (string)j["status"]!));
        var first = jobs[0];
        Assert.Equal(("deploy", "", "", "Deploy to preview", "https://ci.example.test/1"),
            ((string)first["name"]!, (string)first["workflow"]!, (string)first["event"]!, (string)first["note"]!, (string)first["url"]!));
        Assert.Null(first["run_id"]);
        Assert.Equal("2026-12-12T10:05:00Z", (string)first["started_at"]!);
    }

    [Fact]
    public void ContextNodeWithoutAContextOrState()
    {
        var job = Ci.Job(new JsonObject { ["context"] = null, ["state"] = "weird" });
        Assert.Equal("None", (string)job["name"]!);
        Assert.Equal("weird", (string)job["status"]!);
        Assert.Equal("pending", (string)Ci.Job(new JsonObject { ["context"] = "x" })["status"]!);
    }

    [Fact]
    public void WorkflowFileEventAndRunId()
    {
        var checks = Ci.Checks(new JsonArray(Run("unit", "FAILURE", title: "1 test failed")), "abc1234",
            "https://github.com/o/r/pull/5/checks");
        Assert.Equal("abc1234", (string)checks["sha"]!);
        Assert.Equal("https://github.com/o/r/pull/5/checks", (string)checks["url"]!);
        Assert.Equal("2026-12-12T10:00:00Z", (string)checks["started_at"]!);
        var job = checks["jobs"]![0]!;
        Assert.Equal(("unit", "failure", "ci.yml", "pull_request", 42L, "1 test failed"),
            ((string)job["name"]!, (string)job["status"]!, (string)job["workflow"]!, (string)job["event"]!, (long)job["run_id"]!,
                (string)job["note"]!));
        Assert.Equal("2026-12-12T10:03:00Z", (string)job["completed_at"]!);
    }

    [Fact]
    public void BaseSummaryStates()
    {
        Assert.Null(Ci.BaseSummary("master", null, "now"));
        Assert.Null(Ci.BaseSummary("master", [], "now"));

        var ok = Ci.BaseSummary("master", new JsonArray(
            BaseRun("CI", "completed", "success", "2026-12-12T10:00:00Z", "u1", "s1"),
            BaseRun("Docs", "completed", "cancelled", "2026-12-12T11:00:00Z", "u2", "s2")), "now")!;
        Assert.Equal(("ok", "s2", "u2", "now"), ((string)ok["state"]!, (string)ok["sha"]!, (string)ok["url"]!, (string)ok["checked_at"]!));
        Assert.Equal(["ok", "ok"], ok["workflows"]!.AsArray().Select(w => (string)w!["state"]!));

        var run = Ci.BaseSummary("master", new JsonArray(
            BaseRun("CI", "in_progress", null, "2026-12-12T10:00:00Z", "u1", "s1"),
            BaseRun("Docs", "completed", "success", "2026-12-12T11:00:00Z", "u2", "s2")), "now")!;
        Assert.Equal(("run", "u1", "s2"), ((string)run["state"]!, (string)run["url"]!, (string)run["sha"]!));

        var fail = Ci.BaseSummary("master", new JsonArray(
            BaseRun("CI", "in_progress", null, "2026-12-12T10:00:00Z", "u1", "s1"),
            BaseRun("Lint", "completed", "timed_out", "2026-12-12T09:00:00Z", "u3", "s3")), "now")!;
        Assert.Equal(("fail", "u3", "s1"), ((string)fail["state"]!, (string)fail["url"]!, (string)fail["sha"]!));

        // equal times: the first run is the newest, as Python's max() keeps it
        var tie = Ci.BaseSummary("master", new JsonArray(
            BaseRun("A", "completed", "success", "2026-12-12T10:00:00Z", "ua", "sa"),
            BaseRun("B", "completed", "success", "2026-12-12T10:00:00Z", "ub", "sb")), "now")!;
        Assert.Equal("sa", (string)tie["sha"]!);
    }

    [Fact]
    public void CiTextIsEmptyWithoutChecks()
    {
        Assert.Equal("", Ci.CiText(null));
        Assert.Equal("", Ci.CiText(Ci.Summary(new JsonArray(new JsonObject { ["conclusion"] = "SKIPPED" }))));
    }

    private static List<JsonObject> Jobs(JsonArray rollup) =>
        Ci.Checks(rollup)["jobs"]!.AsArray().Select(j => (JsonObject)j!).ToList();

    // a CheckRun node after pr_from_graphql
    private static JsonObject Run(string name, string? conclusion, string status = "COMPLETED", long runId = 42,
        string? title = null) => new()
        {
            ["__typename"] = "CheckRun",
            ["name"] = name,
            ["conclusion"] = conclusion,
            ["status"] = status,
            ["startedAt"] = "2026-12-12T10:00:00Z",
            ["completedAt"] = "2026-12-12T10:03:00Z",
            ["detailsUrl"] = $"https://github.com/o/r/actions/runs/{runId}/job/9",
            ["title"] = title,
            ["runId"] = runId,
            ["event"] = "pull_request",
            ["workflowFile"] = ".github/workflows/ci.yml",
            ["workflowName"] = "CI",
        };

    private static JsonObject BaseRun(string name, string status, string? conclusion, string at, string url, string sha) => new()
    {
        ["workflowName"] = name,
        ["status"] = status,
        ["conclusion"] = conclusion,
        ["createdAt"] = at,
        ["url"] = url,
        ["headSha"] = sha,
    };
}
