using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;

namespace Aiflow.View.Tests;

/// <summary>The report of the page «Расход»: periods, rows by task and model, the reviewer, the coordinator, the totals.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class UsageReportTests : ViewCase
{
    // the clock of the case: Monday 2026-12-14 12:00 at +03:00
    [Fact]
    public void ThePeriodsStartOnMondayThirtyDaysBackOrNever()
    {
        Assert.Equal("2026-12-13T21:00:00+00:00", Time.Iso(UsageReport.Since("week", Clock)!.Value));
        Assert.Equal("2026-11-14T21:00:00+00:00", Time.Iso(UsageReport.Since("month", Clock)!.Value));
        Assert.Null(UsageReport.Since("all", Clock));
        Assert.Equal("week", UsageReport.Period("year"));
        Assert.Equal("week", UsageReport.Period(string.Empty));
        Assert.Equal("all", UsageReport.Period("all"));
    }

    [Fact]
    public void AMessageCountsInThePeriodOfItsOwnTime()
    {
        Worker("a", "s-a");
        Env.Transcript("s-a.jsonl", Lines(
            Message("m1", At(0, 1)),     // today: this week
            Message("m2", At(1, 23)),    // Sunday: last week, in the 30 days
            Message("m3", At(29, 1)),    // the first of the 30 days
            Message("m4", At(30, 23)))); // before the 30 days
        Assert.Equal(1, N(Single(Build("week"))["cycles"]));
        Assert.Equal(3, N(Single(Build("month"))["cycles"]));
        Assert.Equal(4, N(Single(Build("all"))["cycles"]));
    }

    [Fact]
    public void ATaskWithoutUsageInThePeriodHasNoRow()
    {
        Worker("a", "s-a");
        Env.Transcript("s-a.jsonl", Lines(Message("m1", At(3))));
        Add("b");
        Assert.Empty(Tasks(Build("week")));
        Assert.Single(Tasks(Build("month")));
    }

    [Fact]
    public void OneRowPerTaskAndModel()
    {
        Add("a", J("""{"sessions": {"planner": [{"session_id": "s-plan"}], "worker": [{"session_id": "s-work"}]}}"""));
        Env.Transcript("s-plan.jsonl", Lines(Message("m1", At(0, 2), model: "claude-opus-5-5")));
        Env.Transcript("s-work.jsonl", Lines(Message("m2", At(0, 3), inp: 10, output: 20, cacheRead: 30, cacheWrite: 40),
            Message("m3", At(0, 4), inp: 1, output: 2, cacheRead: 3, cacheWrite: 4)));
        var rows = Tasks(Build("week"));
        Assert.Equal(2, rows.Count);
        var sonnet = rows.First(r => (string)r["model"]! == "claude-sonnet-5-5");
        Assert.Equal(["a", "a", "task"], [(string)sonnet["id"]!, (string)sonnet["label"]!, (string)sonnet["kind"]!]);
        Assert.Equal([2L, 11L, 22L, 33L, 44L],
            [N(sonnet["cycles"]), N(sonnet["input"]), N(sonnet["output"]), N(sonnet["cache_read"]), N(sonnet["cache_write"])]);
        Assert.True(sonnet["cost"]!.GetValue<double>() > 0);
        Assert.Contains(rows, r => (string)r["model"]! == "claude-opus-5-5" && N(r["cycles"]) == 1 && (string)r["label"]! == "a");
    }

    [Fact]
    public void TheDesignerHasItsOwnRow()
    {
        Add("a", J("""{"sessions": {"planner": [{"session_id": "s-plan"}], "designer": [{"session_id": "s-design"}]}}"""));
        Env.Transcript("s-plan.jsonl", Lines(Message("m1", At(0, 2), inp: 10)));
        Env.Transcript("s-design.jsonl", Lines(Message("m2", At(0, 3), inp: 20)));
        var rows = Tasks(Build("week"));
        Assert.Equal(["task a 10", "designer a · дизайн 20"], rows.Select(r => $"{r["kind"]} {r["label"]} {N(r["input"])}"));
    }

    [Fact]
    public void AResumedSessionCountsAMessageOnce()
    {
        Add("a", J("""{"sessions": {"worker": [{"session_id": "s1"}, {"session_id": "s2"}]}}"""));
        Env.Transcript("s1.jsonl", Lines(Message("m1", At(0, 2))));
        Env.Transcript("s2.jsonl", Lines(Message("m1", At(0, 2)), Message("m2", At(0, 3))));
        var row = Single(Build("week"));
        Assert.Equal(2, N(row["cycles"]));
        Assert.Equal(2000, N(row["input"]));
    }

    [Fact]
    public void TheReviewerHasItsStepsAndItsOwnPrice()
    {
        Add("a");
        Directory.CreateDirectory(Path.Combine(Store.Runs, "a"));
        AiflowJson.Write(Path.Combine(Store.Runs, "a", "reviewer.json"), J($$$"""
            {"runs": [
              {"at": "{{{At(0, 2)}}}", "model": "deepseek-v4", "steps": 7, "input": 100, "output": 10, "cache_read": 50, "cache_write": 5, "cost": 0.25},
              {"at": "{{{At(0, 5)}}}", "model": "deepseek-v4", "steps": 3, "input": 1, "output": 1, "cache_read": 0, "cache_write": 0, "cost": 0.5},
              {"at": "{{{At(3)}}}", "model": "deepseek-v4", "steps": 99, "input": 9, "output": 9, "cache_read": 0, "cache_write": 0, "cost": 9}
            ]}
            """));
        var row = Single(Build("week"));
        Assert.Equal(
            """{"id":"a","label":"a·ревью","kind":"reviewer","model":"deepseek-v4·opencode","cycles":10,"input":101,"output":11,"cache_read":50,"cache_write":5,"cost":0.75}""",
            Compact(row));
    }

    [Fact]
    public void AReviewerRunWithCostZeroIsPricedFromItsTokens()
    {
        Add("a");
        Directory.CreateDirectory(Path.Combine(Store.Runs, "a"));
        AiflowJson.Write(Path.Combine(Store.Runs, "a", "reviewer.json"), J($$$"""
            {"runs": [{"at": "{{{At(0, 2)}}}", "model": "opencode-go/deepseek-v4.1-flash", "steps": 1, "input": 1000000, "output": 1000000, "cache_read": 0, "cache_write": 0, "cost": 0.0}]}
            """));
        Assert.Equal(0.75, Single(Build("week"))["cost"]!.GetValue<double>(), 6);
    }

    [Fact]
    public void TheCoordinatorHasARowPerModel()
    {
        Usage.TrackCoordinator(Store, "s-coord", "c1", Clock);
        Env.Transcript("s-coord.jsonl", Lines(Message("m1", At(0, 2), inp: 5, output: 6)));
        var row = Single(Build("week"));
        Assert.Equal("coordinator", (string)row["kind"]!);
        Assert.Equal("координатор", (string)row["label"]!);
        Assert.Null(row["id"]);
        Assert.Equal(6, N(row["output"]));
    }

    [Fact]
    public void AnUnknownModelIsUnpricedAndCostsNothing()
    {
        Worker("a", "s-a");
        Env.Transcript("s-a.jsonl", Lines(Message("m1", At(0, 2), model: "mystery-model")));
        var built = Build("week");
        Assert.Equal("""["mystery-model"]""", Compact(built["unpriced"]));
        Assert.Equal(0.0, Single(built)["cost"]!.GetValue<double>());
    }

    [Fact]
    public void TheTotalsSplitClaudeAndTheReviewer()
    {
        var totals = UsageReport.Totals(
        [
            J("""{"kind": "task", "input": 10, "output": 20, "cache_read": 60, "cache_write": 30, "cost": 1.5}"""),
            J("""{"kind": "coordinator", "input": 1, "output": 1, "cache_read": 0, "cache_write": 0, "cost": 0.25}"""),
            J("""{"kind": "reviewer", "input": 100, "output": 10, "cache_read": 300, "cache_write": 0, "cost": 0.5}"""),
        ]);
        Assert.Equal(
            """{"claude_tokens":62,"opencode_tokens":110,"opencode_tasks":1,"input":111,"output":31,"cache_read":360,"cache_write":30,"cache_percent":72,"cost":2.25}""",
            Compact(totals));
        Assert.Null(UsageReport.Totals([J("""{"kind": "task", "input": 0, "output": 5, "cache_read": 0, "cache_write": 0, "cost": 0}""")])["cache_percent"]);
        Assert.Null(UsageReport.Totals([])["cache_percent"]);
    }

    [Fact]
    public void TheReportPutsTheDearestProjectFirstAndLeavesOutTheEmpty()
    {
        JsonObject Built(params double[] costs) => new()
        {
            ["tasks"] = new JsonArray([.. costs.Select((c, i) => (JsonNode?)J($$"""{"id": "t{{i}}", "label": "t{{i}}", "kind": "task", "model": "m", "cycles": 1, "input": 1, "output": 1, "cache_read": 0, "cache_write": 0, "cost": {{c.ToString(System.Globalization.CultureInfo.InvariantCulture)}}}"""))]),
            ["unpriced"] = new JsonArray("x"),
        };
        var report = UsageReport.Report("bogus", null, [("cheap", "cheap"), ("dear", "dear"), ("none", "none")],
            [("cheap", "cheap", Built(0.5)), ("dear", "dear", Built(1, 3)), ("none", "none", Built())]);
        Assert.Equal("week", (string)report["period"]!);
        Assert.Null(report["since"]);
        Assert.Equal(3, ((JsonArray)report["projects"]!).Count);
        Assert.Equal("""["x"]""", Compact(report["unpriced"]));
        var rows = ((JsonArray)report["rows"]!).OfType<JsonObject>().ToList();
        Assert.Equal(["dear", "cheap"], rows.Select(r => (string)r["project"]!));
        Assert.Equal(["t1", "t0"], ((JsonArray)rows[0]["tasks"]!).Select(t => (string)t!["label"]!));
        Assert.Equal(4.5, report["totals"]!["cost"]!.GetValue<double>());
    }

    private JsonObject Build(string period) => UsageReport.Build(Store, period, null, Clock);

    private static List<JsonObject> Tasks(JsonObject built) => ((JsonArray)built["tasks"]!).OfType<JsonObject>().ToList();

    private static JsonObject Single(JsonObject built) => Assert.Single(Tasks(built));

    private void Worker(string tid, string sessionId) =>
        Add(tid, J($$$"""{"sessions": {"worker": [{"session_id": "{{{sessionId}}}"}]}}"""));

    private static string Lines(params string[] messages) => string.Join("\n", messages) + "\n";

    private static string Message(string id, string at, long inp = 1000, long output = 500, long cacheRead = 0, long cacheWrite = 0,
        string model = "claude-sonnet-5-5") =>
        new JsonObject
        {
            ["type"] = "assistant",
            ["timestamp"] = at,
            ["message"] = new JsonObject
            {
                ["id"] = id,
                ["model"] = model,
                ["role"] = "assistant",
                ["content"] = new JsonArray(),
                ["usage"] = new JsonObject
                {
                    ["input_tokens"] = inp,
                    ["output_tokens"] = output,
                    ["cache_read_input_tokens"] = cacheRead,
                    ["cache_creation_input_tokens"] = cacheWrite,
                },
            },
        }.ToJsonString();
}
