using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.View.Tests;

/// <summary>Ports of <c>test_dispatcher.Stats</c> (the statistics half) and the statistics part of <c>test_lang_view</c>.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class StatsTests : ViewCase
{
    [Fact]
    public void OldRecordsWithoutACodeAreReadByTheirText()
    {
        foreach (var (note, code) in new (string, string)[]
        {
            ("ревьюер не вернул валидный JSON. Конец вывода:", "tool"),
            ("opencode не ответил за 900 с и был остановлен", "tool"),
            ("на PR нет ни одной проверки CI, а без неё мержить нельзя", "noci"),
            ("CI красный 5 раз подряд: починить не удаётся", "ci"),
            ("лимит раундов исчерпан, PR помечен needs-human", "rounds"),
            ("Изменение защищённого пути без разрешения", "paths"),
            ("PR помечен needs-human", "label"),
            ("сессия worker'а завершилась до готовности PR", "session"),
            ("совсем другое", "other"),
        })
        {
            Assert.Equal(code, Stats.HumanCode(new JsonObject { ["note"] = note }));
        }

        Assert.Equal("merge", Stats.HumanCode(new JsonObject { ["note"] = "ревьюер", ["code"] = "merge" }));
    }

    [Fact]
    public void TimeInAStageComesFromTheHistory()
    {
        var t = new JsonObject
        {
            ["history"] = History(
                (180, "new", "planning", null, null), (120, "planning", "in_progress", null, null),
                (90, "in_progress", "needs_human", null, null), (60, "needs_human", "in_progress", null, null),
                (30, "in_progress", "merged", null, null)),
        };
        var hours = Stats.StageHours(t, Clock);
        Assert.Equal(1.0, hours["planning"], 2);
        Assert.Equal(1.0, hours["in_progress"], 2);  // two visits of half an hour
        Assert.Equal(0.5, hours["needs_human"], 2);
        Assert.DoesNotContain("merged", hours.Keys);
        var going = Stats.StageHours(new JsonObject { ["history"] = History((60, "new", "planning", null, null)) }, Clock);
        Assert.Equal(1.0, going["planning"], 1);  // a running stage lasts until now
    }

    [Fact]
    public void MergeTimeRunsFromTheApprovalToTheMerge()
    {
        Add("m1", new JsonObject
        {
            ["state"] = "merged",
            ["created_at"] = Ago(200),
            ["approved_at"] = Ago(90),
            ["history"] = History((100, "in_progress", "in_review", null, null), (30, "in_review", "merged", null, null)),
        });
        Add("fallback", new JsonObject { ["state"] = "merged", ["created_at"] = Ago(200), ["approved_at"] = Ago(120), ["state_at"] = Ago(30) });
        Add("done", new JsonObject { ["state"] = "done", ["created_at"] = Ago(200), ["history"] = History((50, "in_progress", "done", null, null)) });
        Add("gone", new JsonObject { ["state"] = "cancelled", ["created_at"] = Ago(200), ["approved_at"] = Ago(90) });
        Add("byhand", new JsonObject { ["state"] = "merged", ["created_at"] = Ago(200), ["history"] = History((30, "in_review", "merged", null, null)) });
        Assert.Equal(1.0, Stats.MergeHours((JsonObject)Store.Task("m1")!)!.Value, 2);
        Assert.Null(Stats.MergeHours(new JsonObject { ["state"] = "merged" }));
        var s = Stats.Build(Store, 30, null, Clock);
        var row = ((JsonArray)s["stages"]!).OfType<JsonObject>().Single(r => (string?)r["state"] == "merge");
        Assert.Equal([2L, 1.25, 2.5], [N(row["tasks"]), (double)row["median"]!, (double)row["total"]!]);
        Assert.Equal(Stats.StageLabelOf("merge"), (string?)row["label"]);
    }

    [Fact]
    public void Summary()
    {
        Add("m1", new JsonObject
        {
            ["state"] = "merged",
            ["created_at"] = Ago(300),
            ["history"] = History(
                (290, "new", "planning", null, null), (280, "planning", "in_review", null, null),
                (270, "in_review", "needs_human", "ревьюер не вернул валидный JSON", "tool"),
                (260, "needs_human", "in_review", null, null), (250, "in_review", "needs_human", "PR помечен needs-human", null),
                (240, "needs_human", "in_review", null, null), (180, "in_review", "merged", null, null)),
        });
        Review("m1", 3);
        Add("m2", new JsonObject { ["state"] = "merged", ["created_at"] = Ago(120), ["history"] = History((60, "in_review", "merged", null, null)) });
        Review("m2", 1);
        Add("going", new JsonObject { ["state"] = "in_progress", ["created_at"] = Ago(10) });
        Add("gone", new JsonObject { ["state"] = "cancelled", ["created_at"] = Ago(10) });
        Add("question", new JsonObject { ["kind"] = "ask", ["state"] = "done", ["created_at"] = Ago(10) });  // questions do not count
        Add("old", new JsonObject { ["state"] = "merged", ["created_at"] = Ago(40 * 24 * 60) });
        var s = Stats.Build(Store, 30, null, Clock);
        Assert.Equal([4L, 2L, 1L, 1L], [N(s["tasks"]), N(s["finished"]), N(s["cancelled"]), N(s["active"])]);
        var human = s["human"]!;
        Assert.Equal([1L, 2L], [N(human["tasks"]), N(human["times"])]);
        Assert.Equal(
            new Dictionary<string, long> { ["tool"] = 1, ["label"] = 1 },
            ((JsonArray)human["codes"]!).ToDictionary(c => (string)c!["code"]!, c => N(c!["n"])));
        Assert.Equal("""{"by_round":{"1":1,"3":1},"reviewed":2,"average":2.0}""", Compact(s["rounds"]));
        var hours = s["hours"]!;
        Assert.Equal("""{"median":1.5,"p90":2.0,"tasks":2}""", Compact(hours));
        Assert.Equal(5L, N(Stats.Build(Store, 0, null, Clock)["tasks"]));  // 0: all time
        Assert.Equal(4L, N(State()["stats"]!["tasks"]));
    }

    [Fact]
    public void TheTextIsWhatThePrintedSummaryHas()
    {
        Add("m1", new JsonObject
        {
            ["state"] = "merged",
            ["created_at"] = Ago(90),
            ["history"] = History(
                (80, "new", "in_review", null, null), (70, "in_review", "needs_human", "x", "ci"),
                (60, "needs_human", "in_review", null, null), (30, "in_review", "merged", null, null)),
        });
        var text = Stats.Text("repo", Stats.Build(Store, 30, null, Clock));
        Assert.EndsWith("\n", text);
        Assert.StartsWith("aiflow · repo · статистика за 30 дн\n", text);
        Assert.Contains("Уходили к человеку: 1 из 1 (100%), всего 1 раз", text);
        Assert.Contains("CI не удалось починить", text);
        Assert.Contains("От постановки до готовности: медиана 1.0 ч", text);
        Assert.Contains("40 мин  ревью (1)", text);
    }

    [Fact]
    public void AnEmptyPeriodHasAShortText()
    {
        Assert.Equal(
            "aiflow · repo · статистика за всё время\nЗадач за это время нет.\n",
            Stats.Text("repo", Stats.Build(Store, 0, null, Clock)));
    }

    [Fact]
    public void MedianAndPercentile()
    {
        Assert.Equal(2, Stats.Median([3, 1, 2]));
        Assert.Equal(2.5, Stats.Median([1, 2, 3, 4]));
        Assert.Null(Stats.Median([]));
        Assert.Equal(9, Stats.Percentile(Enumerable.Range(1, 10).Select(i => (double)i), 0.9));
        Assert.Equal(5, Stats.Percentile([5], 0.9));
    }

    [Fact]
    public void IntegersAndFloatsAreWrittenAsPythonWritesThem()
    {
        Add("m1", new JsonObject
        {
            ["state"] = "merged",
            ["created_at"] = Ago(90),
            ["history"] = History((80, "new", "in_review", null, null), (30, "in_review", "merged", null, null)),
        });
        var empty = Stats.Build(Store, 30, [], Clock);
        Assert.Equal("""{"total":0,"median":null,"tasks":0}""", Compact(empty["cost"]));  // round(sum([]), 2) is the integer 0
        var s = Stats.Build(Store, 30, null, Clock);
        Assert.Equal("""{"by_round":{},"reviewed":0,"average":null}""", Compact(s["rounds"]));
        Assert.Equal("""{"median":1.0,"p90":1.0,"tasks":1}""", Compact(s["hours"]));
        Assert.Equal("""[{"state":"in_review","label":"ревью","tasks":1,"median":0.83,"total":0.8}]""", Compact(s["stages"]));
        Assert.Equal(30L, N(s["days"]));
    }

    [Fact]
    public void OldRussianRecordsStillGetTheirCode()
    {
        Assert.Equal("rounds", Stats.HumanCode(new JsonObject { ["note"] = "лимит раундов исчерпан" }));
        Assert.Equal("tool", Stats.HumanCode(new JsonObject { ["note"] = "ревьюер не ответил" }));
        Assert.Equal("ci", Stats.HumanCode(new JsonObject { ["code"] = "ci", ["note"] = "CI could not be fixed" }));
    }

    private void Review(string tid, int round) =>
        PyJson.Write(Path.Combine(Store.Runs, tid, "review.json"), new JsonObject { ["round"] = round, ["status"] = "approved" });

}

/// <summary>The English half of <c>test_lang_view.test_status_and_stats_print_english</c>.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class EnglishStatsTests() : ViewCase("en")
{
    [Fact]
    public void StatsPrintEnglish()
    {
        Add("a", new JsonObject { ["state"] = "plan_review", ["pr"] = 7 });
        var text = Stats.Text("repo", Stats.Build(Store, 30, null, Clock));
        Assert.Contains("Tasks: 1 — 0 done, 0 cancelled, 1 active", text);
        Assert.DoesNotMatch("[а-яё]", text);
        Assert.Equal("30 min", Formats.Hours(0.5));
        Assert.Equal("3.0 h", Formats.Hours(3));
    }
}
