using System.Globalization;
using System.Text.Json.Nodes;

namespace Aiflow.View.Tests;

/// <summary>
/// <c>session_steps</c> and <c>session_now</c> of a task row: the sessions of the task by board step, the halves of
/// the review rounds and who works now.
/// </summary>
[Collection(ProcessStateCollection.Name)]
public sealed class SessionStepsTests : ViewCase
{
    [Fact]
    public void PlannerSessionsGoToPlanAndDiscussion()
    {
        AddNew("a", new JsonObject
        {
            ["state"] = "plan_review",
            ["history"] = Hist((100, "planning"), (80, "plan_review")),
            ["sessions"] = new JsonObject
            {
                ["planner"] = new JsonArray(Entry("p1", 100), Entry("p2", 60), Entry("p3", 30)),
            },
        });
        var items = Items();
        Assert.Equal(["p1 1 План", "p2 2 Обсуждение", "p3 2 Обсуждение · правки плана по комментариям"],
            items.Select(i => $"{i["key"]} {N(i["step"])} {i["label"]}"));
        Assert.Equal(2, items.Count(i => N(i["step"]) == TaskStates.Station["plan_review"]));
        Assert.Empty(Rounds());
    }

    [Fact]
    public void ReviewFixSessionsAreTheFixHalvesOfTheirRounds()
    {
        AddNew("a", new JsonObject
        {
            ["state"] = "in_review",
            ["pr"] = 5,
            ["history"] = Hist((100, "in_progress"), (70, "ready"), (65, "in_review")),
            ["sessions"] = new JsonObject
            {
                ["worker"] = new JsonArray(Entry("w1", 100), Entry("w2", 50, "review_fix"), Entry("w3", 20, "review_fix"), Entry("w4", 10, "ci")),
            },
        });
        WriteRuns(Run("ses_r", 1, 60), Run("ses_r", 2, 30));

        var items = Items();
        Assert.Equal(["w1 3 - Реализация", "ses_r#r1 5 review р1 · ревью", "w2 5 fix р1 · правки", "ses_r#r2 5 review р2 · ревью",
                "w3 5 fix р2 · правки", "w4 5 - Ревью · чинит CI"],
            items.Select(i => $"{i["key"]} {N(i["step"])} {(string?)i["half"] ?? "-"} {i["label"]}"));
        Assert.All(items.Where(i => (string?)i["kind"] == "reviewer"), i => Assert.Equal("ses_r", (string?)i["sid"]));

        var rounds = Rounds();
        Assert.Equal(["1 ses_r#r1 w2 False", "2 ses_r#r2 w3 False"],
            rounds.Select(r => $"{N(r["n"])} {r["review"]!["key"]} {r["fix"]?["key"]} {(bool)r["approved"]!}"));
        Assert.All(rounds, r => Assert.Equal("done", (string?)r["review"]!["state"]));
    }

    [Fact]
    public void ARoundWithoutFixesHasNoFixHalf()
    {
        AddNew("a", new JsonObject { ["state"] = "in_review", ["pr"] = 5 });
        WriteRuns(Run("ses_r", 1, 30));
        var round = Rounds().Single();
        Assert.Null(round["fix"]);
        Assert.False((bool)round["approved"]!);
    }

    [Fact]
    public void TheApprovedLastRoundHasNoFixHalf()
    {
        AddNew("a", new JsonObject
        {
            ["state"] = "in_review",
            ["pr"] = 5,
            ["sessions"] = new JsonObject { ["worker"] = new JsonArray(Entry("w1", 100), Entry("w2", 40, "review_fix")) },
        });
        WriteRuns(Run("ses_r", 1, 50), Run("ses_r", 2, 30));
        AiflowJson.Write(Path.Combine(Store.Runs, "a", "review.json"), new JsonObject { ["round"] = 2, ["status"] = "approved" });

        var rounds = Rounds();
        Assert.Equal("w2", (string?)rounds[0]["fix"]!["key"]);
        Assert.False((bool)rounds[0]["approved"]!);
        Assert.True((bool)rounds[1]["approved"]!);
        Assert.Null(rounds[1]["fix"]);
    }

    [Fact]
    public void ALiveReviewerRunsItsRoundAndWorksNow()
    {
        AddNew("a", new JsonObject
        {
            ["state"] = "in_review",
            ["pr"] = 5,
            ["sessions"] = new JsonObject { ["worker"] = new JsonArray(Entry("w1", 100)) },
        });
        WriteRuns(Run("ses_r", 1, 50));
        LivePhase(new JsonObject { ["phase"] = "reviewer", ["session"] = "ses_r", ["round"] = 2 });

        var row = Row();
        var rounds = Rounds(row);
        Assert.Equal(["1 done", "2 run"], rounds.Select(r => $"{N(r["n"])} {r["review"]!["state"]}"));
        Assert.Equal("ses_r#r2", (string?)rounds[1]["review"]!["key"]);
        Assert.Equal("reviewer", (string?)row["session_now"]!["role"]);
        Assert.Equal("ревьюер opencode", (string?)row["session_now"]!["label"]);
    }

    [Fact]
    public void AReviewerPhaseWithoutASessionYetWorksNow()
    {
        AddNew("a", new JsonObject
        {
            ["state"] = "in_review",
            ["pr"] = 5,
            ["sessions"] = new JsonObject { ["worker"] = new JsonArray(Entry("w1", 100)) },
        });
        LivePhase(new JsonObject { ["phase"] = "reviewer", ["round"] = 1 });

        var row = Row(sessions: J("""{"w1": {"state": "idle"}}"""));
        Assert.Equal("reviewer", (string?)row["session_now"]!["role"]);
        Assert.Empty(Rounds(row));
    }

    [Fact]
    public void PlanReviewerRunsAreOnThePlanStep()
    {
        AddNew("a", new JsonObject
        {
            ["state"] = "plan_review",
            ["sessions"] = new JsonObject { ["planner"] = new JsonArray(Entry("p1", 100)) },
        });
        WriteRuns(Plan("ses_p", 60), Plan("ses_p", 40));

        var items = Items();
        Assert.Equal(["p1 1 План", "ses_p#plan 1 План · ревью плана"], items.Select(i => $"{i["key"]} {N(i["step"])} {i["label"]}"));
        Assert.Null(items[1]["half"]);
        Assert.Empty(Rounds());
    }

    [Fact]
    public void ASelfExecutedSessionIsOneItemOnTheWorkStep()
    {
        var shared = Entry("p1", 100);
        AddNew("a", new JsonObject
        {
            ["state"] = "ready",
            ["pr"] = 5,
            ["self_executed"] = true,
            ["sessions"] = new JsonObject { ["planner"] = new JsonArray(shared), ["worker"] = new JsonArray(shared.DeepClone()) },
        });
        var item = Items().Single();
        Assert.Equal("planner", (string?)item["role"]);
        Assert.Equal(TaskStates.Station["in_progress"], N(item["step"]));
        Assert.Equal("Реализация", (string?)item["label"]);
    }

    [Fact]
    public void SessionNowIsTheRoleOfTheCurrentSession()
    {
        AddNew("a", new JsonObject
        {
            ["state"] = "planning",
            ["sessions"] = new JsonObject { ["planner"] = new JsonArray(Entry("p1", 10)) },
        });
        var planner = Row(sessions: J("""{"p1": {"state": "working"}}"""));
        Assert.Equal("planner", (string?)planner["session_now"]!["role"]);
        Assert.Equal("working", (string?)Items(planner)[0]["state"]);

        Patch("a", new JsonObject
        {
            ["state"] = "in_progress",
            ["sessions"] = new JsonObject { ["planner"] = new JsonArray(Entry("p1", 10)), ["worker"] = new JsonArray(Entry("w1", 5)) },
        });
        var worker = Row(sessions: J("""{"w1": {"state": "blocked", "waitingFor": "question"}}"""));
        Assert.Equal("исполнитель", (string?)worker["session_now"]!["label"]);
        Assert.Equal("waiting", (string?)Items(worker)[1]["state"]);

        Patch("a", new JsonObject { ["state"] = "merged" });
        Assert.Null(Row()["session_now"]);
    }

    [Fact]
    public void DesignerSessionsAreOnThePlanStepUnderTheirOwnName()
    {
        AddNew("a", new JsonObject
        {
            ["state"] = "planning",
            ["sessions"] = new JsonObject
            {
                ["planner"] = new JsonArray(Entry("p1", 100), Entry("p2", 10)),
                ["designer"] = new JsonArray(Entry("d1", 60)),
            },
        });
        var items = Items();
        Assert.Equal(["p1 1 planner", "d1 1 designer", "p2 1 planner"], items.Select(i => $"{i["key"]} {N(i["step"])} {i["role"]}"));
        Assert.Equal("Дизайн", (string?)items[1]["label"]);
    }

    [Fact]
    public void WhileTheInterfaceIsDesignedTheDesignerIsTheCurrentSession()
    {
        AddNew("a", new JsonObject
        {
            ["state"] = "designing",
            ["sessions"] = new JsonObject { ["planner"] = new JsonArray(Entry("p1", 100)), ["designer"] = new JsonArray(Entry("d1", 10)) },
        });
        var working = Row(sessions: J("""{"p1": {"state": "done"}, "d1": {"state": "working"}}"""));
        Assert.Equal(("designer", "дизайнер"), ((string?)working["session_now"]!["role"], (string?)working["session_now"]!["label"]));
        Assert.Equal("d1", (string?)working["session"]!["id"]);
        Assert.Null(working["needs"]);

        // its turn is over: the user looks at the interface
        var waiting = Row(sessions: J("""{"d1": {"state": "done"}}"""));
        Assert.Equal("дизайнер ждёт вас — посмотрите интерфейс и ответьте в его сессии", (string?)waiting["needs"]);

        // the design is accepted: the new planner is the current one again
        Patch("a", new JsonObject { ["state"] = "planning" });
        Assert.Equal("p1", (string?)Row(sessions: J("""{"p1": {"state": "working"}}"""))["session"]!["id"]);
    }

    [Fact]
    public void AFinishedTaskHasNoSessionNowEvenWhenItsSessionIsListed()
    {
        AddNew("a", new JsonObject
        {
            ["state"] = "merged",
            ["pr"] = 5,
            ["sessions"] = new JsonObject { ["planner"] = new JsonArray(Entry("p1", 100)), ["worker"] = new JsonArray(Entry("w1", 60)) },
        });
        // the background session list keeps a session after its turn ends
        var row = Row(sessions: J("""{"p1": {"state": "idle"}, "w1": {"state": "idle"}}"""));
        Assert.All(Items(row), i => Assert.Equal("ended", (string?)i["state"]));
        Assert.Null(row["session_now"]);

        Patch("a", new JsonObject { ["state"] = "done" });
        Assert.Null(Row(sessions: J("""{"w1": {"state": "working"}}"""))["session_now"]);
    }

    [Fact]
    public void AnIdleCurrentSessionIsNotSessionNow()
    {
        AddNew("a", new JsonObject
        {
            ["state"] = "in_progress",
            ["sessions"] = new JsonObject { ["worker"] = new JsonArray(Entry("w1", 10)) },
        });
        Assert.Null(Row(sessions: J("""{"w1": {"state": "idle"}}"""))["session_now"]);
        Assert.Equal("worker", (string?)Row(sessions: J("""{"w1": {"state": "working"}}"""))["session_now"]!["role"]);
    }

    [Fact]
    public void AListedSessionThatFinishedItsTurnIsIdleAndAnUnlistedOneEnded()
    {
        // this happened: a woken review fix stood idle in the console, and the step list showed it as ended history
        AddNew("a", new JsonObject
        {
            ["state"] = "in_progress",
            ["sessions"] = new JsonObject { ["worker"] = new JsonArray(Entry("w1", 30), Entry("w2", 10)) },
        });
        var row = Row(sessions: J("""{"w2": {"state": "done"}}"""));
        Assert.Equal(["w1 ended", "w2 idle"], Items(row).Select(i => $"{i["key"]} {i["state"]}"));
        Assert.Null(row["session_now"]); // an idle session does not work now
    }

    [Fact]
    public void AnIdleFixHalfIsIdle()
    {
        AddNew("a", new JsonObject
        {
            ["state"] = "in_review",
            ["pr"] = 5,
            ["sessions"] = new JsonObject { ["worker"] = new JsonArray(Entry("w1", 100), Entry("w2", 40, "review_fix")) },
        });
        WriteRuns(Run("ses_r", 1, 50));
        var row = Row(sessions: J("""{"w2": {"state": "done"}}"""));
        Assert.Equal("idle", (string?)Rounds(row)[0]["fix"]!["state"]);
    }

    [Fact]
    public void AWokenSessionNamesTheSessionItContinues()
    {
        var woken = Entry("w2", 10);
        woken["continues"] = "w1";
        AddNew("a", new JsonObject
        {
            ["state"] = "in_progress",
            ["sessions"] = new JsonObject { ["worker"] = new JsonArray(Entry("w1", 30), woken) },
        });
        var row = Row(sessions: J("""{"w2": {"state": "working"}}"""));
        Assert.Equal(["w1 -", "w2 w1"], Items(row).Select(i => $"{i["key"]} {(string?)i["continues"] ?? "-"}"));
        Assert.Equal(["w1 -", "w2 w1"],
            ((JsonArray)row["sessions"]!).Select(s => $"{s!["id"]} {(string?)s["continues"] ?? "-"}"));
        Assert.False(((JsonObject)((JsonArray)row["sessions"]!)[0]!).ContainsKey("continues")); // absent, not null
        Assert.False(Items(row)[0].ContainsKey("continues"));
    }

    [Fact]
    public void ATaskWithoutSessionsHasNoSteps()
    {
        AddNew("a", new JsonObject { ["state"] = "new" });
        var row = Row();
        Assert.Empty(Items(row));
        Assert.Empty(Rounds(row));
        Assert.Null(row["session_now"]);
    }

    [Fact]
    public void LabelsAreInEnglish()
    {
        UseLanguage("en");
        AddNew("a", new JsonObject
        {
            ["state"] = "in_review",
            ["pr"] = 5,
            ["history"] = Hist((100, "in_progress"), (65, "in_review")),
            ["sessions"] = new JsonObject { ["worker"] = new JsonArray(Entry("w1", 100), Entry("w2", 40, "review_fix")) },
        });
        WriteRuns(Run("ses_r", 1, 50));
        Assert.Equal(["Implementation", "r1 · review", "r1 · fixes"], Items().Select(i => (string?)i["label"]));
    }

    [Fact]
    public void ReviewerRowsOfAHolderSessionAreChatsUnderItsSid()
    {
        const string PlanSid = "opencode-000000a1";
        const string CodeSid = "opencode-000000a2";
        const string LiveSid = "opencode-000000a3";
        foreach (var sid in (string[])[PlanSid, CodeSid, LiveSid])
        {
            UnifiedRecord(sid);
        }

        AddNew("a", new JsonObject { ["state"] = "in_review", ["pr"] = 5 });
        var plan = Plan("ses_p", 60);
        plan["hosted_sid"] = PlanSid;
        var held = Run("ses_r", 2, 40);
        held["hosted_sid"] = CodeSid;
        WriteRuns(plan, Run("ses_old", 1, 50), held);
        LivePhase(new JsonObject { ["phase"] = "reviewer", ["session"] = "ses_live", ["hosted_sid"] = LiveSid, ["round"] = 3 });

        var items = Items().ToDictionary(i => (string)i["key"]!);

        Assert.Equal((PlanSid, true), ((string?)items["ses_p#plan"]["sid"], (bool?)items["ses_p#plan"]["chat"]));
        Assert.Equal((CodeSid, true), ((string?)items["ses_r#r2"]["sid"], (bool?)items["ses_r#r2"]["chat"]));
        Assert.Equal((LiveSid, true), ((string?)items["ses_live#r3"]["sid"], (bool?)items["ses_live#r3"]["chat"]));
        Assert.Equal("ses_old", (string?)items["ses_old#r1"]["sid"]); // a run of the old `opencode run`
        Assert.False(items["ses_old#r1"].ContainsKey("chat"));
    }

    [Fact]
    public void EachSessionHasItsCliModelAndEffortAndAHolderSessionThePresentOnes()
    {
        const string Changed = "opencode-000000b1";
        const string LiveReviewer = "codex-000000b2";
        UnifiedRecord(Changed, "acme/large", "high");
        UnifiedRecord(LiveReviewer, "critic", "xhigh");
        JsonObject With(JsonObject entry, string model, string tool)
        {
            entry["model"] = model;
            entry["tool"] = tool;
            entry["effort"] = "low";
            return entry;
        }

        AddNew("a", new JsonObject
        {
            ["state"] = "in_review",
            ["pr"] = 5,
            ["sessions"] = new JsonObject
            {
                ["planner"] = new JsonArray(Entry("p1", 100)),
                ["worker"] = new JsonArray(With(Entry("w1", 80), "sonnet", "claude"), With(Entry(Changed, 60), "acme/small", "opencode")),
            },
        });
        var byDefault = Run("ses_d", 2, 40);
        byDefault["hosted_sid"] = "qwen-000000b3"; // its record is gone
        byDefault["model"] = "qwen";
        WriteRuns(Run("ses_r", 1, 50), byDefault);
        LivePhase(new JsonObject { ["phase"] = "reviewer", ["session"] = "ses_live", ["hosted_sid"] = LiveReviewer, ["round"] = 3 });

        Assert.Equal(["p1 claude - -", "w1 claude sonnet low", $"{Changed} opencode large high", "ses_r#r1 opencode flash -", "ses_d#r2 qwen - -",
                "ses_live#r3 codex critic xhigh"],
            Items().Select(i => $"{i["key"]} {i["tool"]} {(string?)i["model"] ?? "-"} {(string?)i["effort"] ?? "-"}"));
    }

    [Fact]
    public void AReviewerThatKeepsNoSessionHasNoItem()
    {
        // a one-shot run of Codex or of a custom CLI: there is no session to open, so no brick names it
        AddNew("a", new JsonObject { ["state"] = "in_review", ["pr"] = 5 });
        WriteRuns(new JsonObject { ["tool"] = "codex", ["round"] = 1, ["at"] = Ago(50), ["model"] = "codex" });
        LivePhase(new JsonObject { ["phase"] = "reviewer", ["tool"] = "codex", ["round"] = 2 });

        Assert.Empty(Items());
        Assert.Empty(Rounds());
    }

    // -- helpers

    private static void UnifiedRecord(string sid, string? model = null, string? effort = null) => Aiflow.Tools.Sessions.HostedSessions.Write(new JsonObject
    {
        ["sid"] = sid,
        ["tool"] = Aiflow.Tools.Sessions.HostedSessions.ToolOf(sid),
        ["format"] = Aiflow.Tools.Sessions.HolderEvents.Format,
        ["status"] = "stopped",
        ["model"] = model,
        ["effort"] = effort,
    });

    private List<JsonObject> Items(JsonObject? row = null) =>
        [.. ((JsonArray)(row ?? Row())["session_steps"]!["items"]!).Cast<JsonObject>()];

    private List<JsonObject> Rounds(JsonObject? row = null) =>
        [.. ((JsonArray)(row ?? Row())["session_steps"]!["rounds"]!).Cast<JsonObject>()];

    private JsonObject Entry(string id, double minutesAgo, string? why = null)
    {
        var e = new JsonObject { ["id"] = id, ["session_id"] = "uuid-" + id, ["started_at"] = Ago(minutesAgo) };
        if (why is not null)
        {
            e["why"] = why;
        }

        return e;
    }

    private JsonArray Hist(params (double Minutes, string To)[] steps) =>
        new([.. steps.Select(s => (JsonNode?)new JsonObject { ["at"] = Ago(s.Minutes), ["to"] = s.To })]);

    private JsonObject Run(string session, int round, double minutesAgo) =>
        new() { ["session"] = session, ["round"] = round, ["at"] = Ago(minutesAgo), ["model"] = "go/flash" };

    private JsonObject Plan(string session, double minutesAgo) =>
        new() { ["session"] = session, ["round"] = 1, ["kind"] = "plan", ["at"] = Ago(minutesAgo), ["model"] = "go/flash" };

    private void WriteRuns(params JsonObject[] runs) =>
        AiflowJson.Write(Path.Combine(Store.Runs, "a", "reviewer.json"), new JsonObject { ["runs"] = new JsonArray([.. runs]) });

    // phase.json of a review that runs now: this test process owns it
    private void LivePhase(JsonObject ph)
    {
        ph["pid"] = Environment.ProcessId;
        ph["at"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        AiflowJson.Write(Path.Combine(Store.Runs, "a", "phase.json"), ph);
    }
}
