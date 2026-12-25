using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.View.Tests;

/// <summary><see cref="Daily"/>: the tasks, cost, tokens and cache share of each day.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class DailyTests : ViewCase
{
    [Fact]
    public void TasksCostAndTokensByDay()
    {
        Add("a");
        Add("b");
        Add("q", new JsonObject { ["kind"] = "ask" });  // a question is not a task: not in the count
        Patch("a", new JsonObject
        {
            ["created_at"] = At(2),
            ["state"] = "merged",
            ["history"] = A($$$"""[{"at": "{{{At(2)}}}", "to": "planning"}, {"at": "{{{At(1)}}}", "to": "merged"}]"""),
            ["sessions"] = J("""
                {"planner": [{"id": "p", "session_id": "s-plan"}],
                 "worker": [{"id": "w", "session_id": "s-work"}, {"id": "w2", "session_id": "s-work2"}]}
                """),
        });
        Patch("b", new JsonObject
        {
            ["created_at"] = At(1),
            ["state"] = "cancelled",
            ["history"] = A($$$"""[{"at": "{{{At(0)}}}", "to": "cancelled"}]"""),
        });
        Env.Transcript("s-plan.jsonl", Message("m1", At(2)) + "\n");
        Env.Transcript("s-work.jsonl", Message("m2", At(1), inp: 2000, output: 1000) + "\n");

        // a resumed session copies the history of the last one: m2 is not counted twice
        Env.Transcript("s-work2.jsonl", Message("m2", At(1), inp: 2000, output: 1000) + "\n" + Message("m3", At(0), inp: 10, output: 10) + "\n");
        Directory.CreateDirectory(Path.Combine(Store.Runs, "a"));
        AiflowJson.Write(Path.Combine(Store.Runs, "a", "reviewer.json"), J($$$"""
            {"runs": [{"at": "{{{At(1)}}}", "model": "opencode/x", "input": 300, "output": 30, "cache_write": 0, "cost": 0.5}]}
            """));
        var d = Daily.Build(Store, 7, null, Clock);
        Assert.Equal(7, ((JsonArray)d["rows"]!).Count);
        var (two, one, today) = (Row(d, 2), Row(d, 1), Row(d, 0));
        Assert.Equal([1L, 1L, 0L], [N(two["created"]), N(one["created"]), N(today["created"])]);
        Assert.Equal([1L, 1L], [N(one["finished"]), N(today["cancelled"])]);
        Assert.Equal(1500, N(two["tokens"]!["planner"]));
        Assert.Equal(3000, N(one["tokens"]!["worker"]));
        Assert.Equal(20, N(today["tokens"]!["worker"]));
        Assert.Equal(330, N(one["tokens"]!["reviewer"]));
        Assert.Equal(0.5, one["cost"]!["reviewer"]!.GetValue<double>());  // the opencode reviewer counts its price itself
        Assert.True(one["cost"]!["worker"]!.GetValue<double>() > 0);
        Assert.Equal(2, ((JsonArray)d["rows"]!).Sum(r => N(r!["created"])));
    }

    [Fact]
    public void DesignerSpendsInItsOwnRow()
    {
        Add("a", J($$$"""
            {"created_at": "{{{At(1)}}}",
             "sessions": {"designer": [{"id": "d", "session_id": "s-design"}], "worker": [{"id": "w", "session_id": "s-work"}]}}
            """));
        Env.Transcript("s-design.jsonl", Message("m1", At(1), inp: 700, output: 70) + "\n");
        Env.Transcript("s-work.jsonl", Message("m2", At(1), inp: 2000, output: 1000) + "\n");
        var row = Row(Daily.Build(Store, 3, null, Clock), 1);
        Assert.Equal([770L, 3000L], [N(row["tokens"]!["designer"]), N(row["tokens"]!["worker"])]);
        Assert.True(row["cost"]!["designer"]!.GetValue<double>() > 0);
    }

    [Fact]
    public void FinishedTokensByRole()
    {
        FinishedTask("a", 1, """
            {"s1": {"role": "planner", "input": 100, "output": 10, "cache_read": 5, "cache_write": 5},
             "s2": {"role": "worker", "models": {"m": {"input": 1000, "output": 100, "cache_read": 5, "cache_write": 0},
                                                 "n": {"input": 10, "output": 1, "cache_read": 5, "cache_write": 0}}},
             "reviewer": {"role": "reviewer", "models": {"o": {"input": 300, "output": 30, "cache_read": 5, "cache_write": 0}}}}
            """);
        FinishedTask("b", 1, """{"s3": {"role": "session", "input": 50, "output": 5, "cache_read": 5, "cache_write": 0}}""");
        FinishedTask("c", 2, """{"s4": {"role": "worker", "input": 7000, "output": 0, "cache_read": 5, "cache_write": 0}}""");  // another day
        FinishedTask("d", 1, """{"s5": {"role": "worker", "input": 9000, "output": 0, "cache_read": 5, "cache_write": 0}}""", "cancelled");
        FinishedTask("q", 1, """{"s6": {"role": "worker", "input": 9000, "output": 0, "cache_read": 5, "cache_write": 0}}""", "merged", "ask");
        var d = Daily.Build(Store, 7, null, Clock);
        var one = Row(d, 1);
        Assert.Equal(2, N(one["finished"]));
        Assert.Equal("""{"planner":115,"designer":0,"worker":1166,"reviewer":330}""", Compact(one["finished_tokens"]));
        Assert.Equal(7000, N(Row(d, 2)["finished_tokens"]!["worker"]));
    }

    [Fact]
    public void ModelsOfADayAddUpToItsRoles()
    {
        Add("a", J($$$"""{"created_at": "{{{At(1)}}}", "sessions": {"worker": [{"id": "w", "session_id": "s-work"}]}}"""));
        Env.Transcript("s-work.jsonl",
            Message("m1", At(1), 1000, 500) + "\n" + Message("m2", At(1), 10, 10, model: "claude-sonnet-5-5[1m]") + "\n" + Message("m3", At(1), 7, 3, model: "claude-unknown-9") + "\n");
        Directory.CreateDirectory(Path.Combine(Store.Runs, "a"));
        AiflowJson.Write(Path.Combine(Store.Runs, "a", "reviewer.json"), J($$$"""
            {"runs": [{"at": "{{{At(1)}}}", "model": "opencode/x", "input": 300, "output": 30, "cache_write": 0, "cost": 0.5}]}
            """));
        var row = Row(Daily.Build(Store, 3, null, Clock), 1);
        var models = (JsonObject)row["models"]!;
        Assert.Equal(["worker", "reviewer"], models.Select(p => p.Key).ToArray());
        Assert.Equal(["claude-sonnet-5-5", "claude-unknown-9"], ((JsonObject)models["worker"]!).Select(p => p.Key).ToArray());
        Assert.Equal(1520, N(models["worker"]!["claude-sonnet-5-5"]!["tokens"]));
        foreach (var (role, byModel) in models)
        {
            var use = ((JsonObject)byModel!).Select(p => p.Value!).ToList();
            Assert.Equal(N(row["tokens"]![role]), use.Sum(u => N(u["tokens"])));
            Assert.Equal(row["cost"]![role]!.GetValue<double>(), use.Sum(u => u["cost"]!.GetValue<double>()), 3);
        }

        Assert.Equal("{}", Compact(Row(Daily.Build(Store, 3, null, Clock), 0)["models"]));
    }

    [Fact]
    public void FinishedTasksHaveWhatEachModelUsed()
    {
        FinishedTask("a", 1, """
            {"s1": {"role": "worker", "model": "claude-sonnet-5-5", "models": {
                    "claude-sonnet-5-5": {"input": 100, "output": 10, "cache_read": 1000, "cache_write": 0},
                    "claude-unknown-9": {"input": 5, "output": 50, "cache_read": 0, "cache_write": 0}}}}
            """);
        FinishedTask("d", 1, """{"s5": {"role": "worker", "input": 9000, "output": 0}}""", "cancelled");
        FinishedTask("q", 1, """{"s6": {"role": "worker", "input": 9000, "output": 0}}""", "merged", "ask");
        FinishedTask("old", 30, """{"s7": {"role": "worker", "input": 9000, "output": 0}}""");  // out of the period
        var d = Daily.Build(Store, 7, null, Clock);
        var task = Assert.Single((JsonArray)d["finished_tasks"]!)!;
        Assert.Equal(At(1), (string)task["at"]!);
        Assert.Equal(["at", "models"], ((JsonObject)task).Select(p => p.Key).ToArray());
        var worker = task["models"]!["worker"]!;
        var sonnet = worker["claude-sonnet-5-5"]!;
        Assert.Equal([10L, 110L, 1110L], [N(sonnet["output"]), N(sonnet["tokens"]), N(sonnet["all_tokens"])]);
        Assert.True(sonnet["cost"]!.GetValue<double>() > 0);
        Assert.Equal([0L, 55L], [N(worker["claude-unknown-9"]!["output"]), N(worker["claude-unknown-9"]!["tokens"])]);
        Assert.Null(worker["claude-unknown-9"]!["cost"]);
    }

    [Fact]
    public void LinesByTheDayOfTheMerge()
    {
        Lines("a", 7, "merged", 7, 10, 4, 1);
        var split = Store.Tasks().Single(t => JsonRead.Str(t["id"]) == "a")["pr_lines"]!.DeepClone();  // the others have no split: only the totals
        split["kinds"] = J("""{"code": {"added": 6, "deleted": 4}, "tests": {"added": 3, "deleted": 0}, "docs": {"added": 0, "deleted": 0}, "other": {"added": 1, "deleted": 0}}""");
        Patch("a", new JsonObject { ["pr_lines"] = split });
        Lines("b", 8, "merged", 8, 5, 1, 1);
        Lines("c", 9, "merged", 3, 100, 100, 1);  // another PR: not counted
        Add("d", J("""{"pr": 10, "state": "done"}"""));
        Patch("d", J($$$"""{"pr_lines": {"pr": 10, "none": "closed", "at": "{{{At(1)}}}"}}"""));
        Lines("e", 11, "merged", 11, 7, 7, 40);  // out of the period
        Lines("q", 12, "merged", 12, 9, 9, 1, "ask");  // a question whose PR is merged: its lines count
        var d = Daily.Build(Store, 7, null, Clock);
        Assert.Equal("""{"added":24,"deleted":14,"prs":3,"kinds":{"code":6,"tests":3,"docs":0,"other":1}}""", Compact(Row(d, 1)["lines"]));
        Assert.Equal("""{"added":0,"deleted":0,"prs":0,"kinds":{"code":0,"tests":0,"docs":0,"other":0}}""", Compact(Row(d, 0)["lines"]));
        Assert.Equal(3, ((JsonArray)d["rows"]!).Sum(r => N(r!["lines"]!["prs"])));
    }

    [Fact]
    public void CacheCountsByDay()
    {
        Add("a", J($$$"""{"created_at": "{{{At(1)}}}", "sessions": {"worker": [{"id": "w", "session_id": "s-work"}]}}"""));
        Env.Transcript("s-work.jsonl", Message("m1", At(1), 10, 0, cacheRead: 80, cacheWrite: 10) + "\n" + Message("m2", At(1), 5, 0, cacheRead: 15, cacheWrite: 0) + "\n");
        var d = Daily.Build(Store, 3, null, Clock);
        Assert.Equal("""{"input":15,"cache_read":95,"cache_write":10}""", Compact(Row(d, 1)["cache"]));
        Assert.Equal("""{"input":0,"cache_read":0,"cache_write":0}""", Compact(Row(d, 0)["cache"]));
    }

    [Fact]
    public void ClaudeAndTheReviewerAreCountedApart()
    {
        Add("a", J($$$"""{"created_at": "{{{At(1)}}}", "sessions": {"worker": [{"id": "w", "session_id": "s-work"}]}}"""));
        Env.Transcript("s-work.jsonl", Message("m1", At(1), 10, 0, cacheRead: 80, cacheWrite: 10) + "\n");
        Directory.CreateDirectory(Path.Combine(Store.Runs, "a"));
        AiflowJson.Write(Path.Combine(Store.Runs, "a", "reviewer.json"), J($$$"""
            {"runs": [{"at": "{{{At(1)}}}", "model": "opencode-go/some-model", "input": 40, "output": 5, "cache_read": 60, "cache_write": 0, "cost": 0.0}]}
            """));
        var row = Row(Daily.Build(Store, 3, null, Clock), 1);
        Assert.Equal("""{"input":10,"cache_read":80,"cache_write":10}""", Compact(row["cache_claude"]));
        Assert.Equal("""{"input":40,"cache_read":60,"cache_write":0}""", Compact(row["cache_reviewer"]));
        Assert.Equal("""{"input":50,"cache_read":140,"cache_write":10}""", Compact(row["cache"]));  // together: as before
    }

    [Fact]
    public void ReviewerRunWithCostZeroIsPricedByTheTable()
    {
        Add("a");
        Directory.CreateDirectory(Path.Combine(Store.Runs, "a"));
        AiflowJson.Write(Path.Combine(Store.Runs, "a", "reviewer.json"), J($$$"""
            {"runs": [{"at": "{{{At(1)}}}", "model": "opencode-go/deepseek-v4.1-flash", "input": 1000000, "output": 1000000, "cache_read": 1000000, "cache_write": 0, "cost": 0.0},
                      {"at": "{{{At(1)}}}", "model": "opencode-go/other", "input": 100, "cost": 0.25},
                      {"at": "{{{At(1)}}}", "model": "opencode-go/mystery", "input": 100, "cost": 0.0},
                      {"at": "{{{At(1)}}}", "model": "sonnet", "round": 1}]}
            """));
        var d = Daily.Build(Store, 3, null, Clock);
        Assert.Equal(0.753 + 0.25, Row(d, 1)["cost"]!["reviewer"]!.GetValue<double>(), 6);
        Assert.Equal("""["opencode-go/mystery"]""", Compact(d["unpriced"]));
    }

    [Fact]
    public void TheDayIsTheLocalDayOfTheClock()
    {
        // 22:30 UTC is already the next day at +03:00
        Assert.Equal("2026-06-15", Daily.LocalDay("2026-06-14T22:30:00Z", Clock));
        Assert.Equal("2026-06-14", Daily.LocalDay("2026-06-14T20:59:59Z", Clock));
        Assert.Null(Daily.LocalDay(null, Clock));
        Assert.Null(Daily.LocalDay("not a time", Clock));
    }

    [Fact]
    public void TheRowsAndTheirKeysAreInOrder()
    {
        var d = Daily.Build(Store, 2, null, Clock);
        Assert.Equal("""{"days":2,"rows":[""", Compact(d).Split("{\"date\"")[0]);
        var row = Row(d, 0);
        Assert.Equal(
            ["date", "created", "finished", "cancelled", "cost", "tokens", "finished_tokens", "models", "cache", "cache_claude", "cache_reviewer", "lines"],
            row.Select(p => p.Key).ToArray());
        Assert.Equal("2026-12-14", (string)row["date"]!);
        Assert.Equal("""{"planner":0.0,"designer":0.0,"worker":0.0,"reviewer":0.0,"coordinator":0.0}""", Compact(row["cost"]));
        Assert.Single((JsonArray)Daily.Build(Store, 0, null, Clock)["rows"]!);  // max(1, days)
    }

    private void FinishedTask(string tid, int daysAgo, string usage, string state = "merged", string kind = "task")
    {
        Add(tid, J($$$"""{"kind": "{{{kind}}}", "state": "{{{state}}}", "history": [{"at": "{{{At(daysAgo)}}}", "to": "{{{state}}}"}]}"""));
        Patch(tid, new JsonObject { ["usage"] = J(usage) });
    }

    private void Lines(string tid, int pr, string state, int linesPr, int added, int deleted, int daysAgo, string kind = "task")
    {
        Add(tid, J($$$"""{"kind": "{{{kind}}}", "pr": {{{pr}}}, "state": "{{{state}}}"}"""));
        Patch(tid, J($$$"""{"pr_lines": {"pr": {{{linesPr}}}, "additions": {{{added}}}, "deletions": {{{deleted}}}, "merged_at": "{{{At(daysAgo)}}}"}}"""));
    }

    private JsonObject Row(JsonObject d, int daysAgo)
    {
        var want = TimeZoneInfo.ConvertTime(Clock.Now, Clock.LocalTimeZone).Date.AddDays(-daysAgo).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        return ((JsonArray)d["rows"]!).OfType<JsonObject>().First(r => (string)r["date"]! == want);
    }

    private static string Message(string id, string at, long inp = 1000, long output = 500, long cacheRead = 0, long cacheWrite = 0, string model = "claude-sonnet-5-5") =>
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
