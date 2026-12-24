using System.Text.Json.Nodes;

namespace Aiflow.Tools.Tests;

/// <summary>
/// The cache hit rate, the tokens, cycles and steps of a task by role, and the task, reviewer and coordinator usage.
/// </summary>
[Collection(ProcessStateCollection.Name)]
public sealed class UsageTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
    private readonly TempEnv _env = new();
    private readonly TempProject _project = new();

    public void Dispose()
    {
        _project.Dispose();
        _env.Dispose();
    }

    [Fact]
    public void CacheHitRate()
    {
        Assert.Equal(80.0, Usage.CacheHitRate(Obj("""{"input": 10, "cache_read": 80, "cache_write": 10}""")));
        Assert.Equal(100.0, Usage.CacheHitRate(Obj("""{"input": 0, "cache_read": 5, "cache_write": 0}""")));
        Assert.Equal(0.0, Usage.CacheHitRate(Obj("""{"input": 7, "cache_read": 0, "cache_write": 0}""")));
        Assert.Null(Usage.CacheHitRate(Obj("""{"input": 0, "cache_read": 0, "cache_write": 0}""")));
        Assert.Null(Usage.CacheHitRate([]));
    }

    [Fact]
    public void TaskTokensByRoleSumToTaskTokens()
    {
        var t = Obj("""
            {"usage": {
              "s1": {"role": "planner", "input": 100, "output": 10, "cache_read": 5, "cache_write": 5},
              "s2": {"role": "worker", "models": {"m": {"input": 1000, "output": 100, "cache_read": 5, "cache_write": 0},
                                                  "n": {"input": 10, "output": 1, "cache_read": 5, "cache_write": 0}}},
              "reviewer": {"role": "reviewer", "models": {"o": {"input": 300, "output": 30, "cache_read": 5, "cache_write": 0}}}}}
            """);
        var byRole = Usage.TaskTokensByRole(t);
        Assert.Equal("""{"planner": 115, "designer": 0, "worker": 1111, "reviewer": 330}""", AiflowJson.Line(byRole));
        Assert.Equal(Usage.TaskTokens(t), byRole.Sum(p => (long)p.Value!));
    }

    [Fact]
    public void UnknownRoleIsTheWorkerAndAnOldRecordBelongsToItsModel()
    {
        var t = Obj("""
            {"usage": {"s3": {"role": "session", "model": "claude-x", "input": 50, "output": 5, "cache_write": 4},
                       "s4": {"role": "planner", "models": {}, "input": 1, "output": 0, "cache_write": 0}}}
            """);
        Assert.Equal("""{"planner": 1, "designer": 0, "worker": 59, "reviewer": 0}""", AiflowJson.Line(Usage.TaskTokensByRole(t)));
        // without the key cache_write_1h the whole write is for an hour; a record without models goes to its model or "?"
        Assert.Equal(
            """{"claude-x": {"input": 50, "output": 5, "cache_read": 0, "cache_write": 4, "cache_write_1h": 4}, "?": {"input": 1, "output": 0, "cache_read": 0, "cache_write": 0, "cache_write_1h": 0}}""",
            AiflowJson.Line(Usage.TaskUsage(t)));
    }

    [Fact]
    public void DesignerIsCountedApartFromTheWorker()
    {
        var t = Obj("""
            {"usage": {"d": {"role": "designer", "input": 200, "output": 20, "cache_write": 2, "cycles": 6, "steps": {"1": {"cycles": 6}}},
                       "p": {"role": "planner", "input": 10, "output": 1, "cache_write": 0, "cycles": 2, "steps": {"1": {"cycles": 2}}},
                       "w": {"role": "worker", "input": 1000, "output": 100, "cache_write": 0, "cycles": 3, "steps": {"3": {"cycles": 3}}}}}
            """);
        var tokens = Usage.TaskTokensByRole(t);
        Assert.Equal([222L, 1100L], [(long)tokens["designer"]!, (long)tokens["worker"]!]);
        Assert.Equal(Usage.TaskTokens(t), tokens.Sum(p => (long)p.Value!));
        Assert.Equal("""{"planner": 2, "designer": 6, "worker": 3}""", AiflowJson.Line(Usage.TaskCycles(t)));
    }

    [Fact]
    public void AddSumsCostsAndCycles()
    {
        var into = new JsonObject();
        Usage.Add(into, Obj("""{"m": {"input": 1, "cache_write": 2, "cache_write_1h": 1, "cycles": 3, "reported_cost": 1}}"""));
        Usage.Add(into, Obj("""{"m": {"input": 2.9, "cache_write_1h": 0, "cycles": 0, "reported_cost": 0.25}}"""));
        Assert.Equal(
            """{"m": {"input": 3, "output": 0, "cache_read": 0, "cache_write": 2, "cache_write_1h": 1, "reported_cost": 1.25, "cycles": 3}}""",
            AiflowJson.Line(into));
    }

    [Fact]
    public void TaskCyclesByRole()
    {
        var t = Obj("""
            {"usage": {"w": {"role": "odd", "cycles": 2}, "p": {"role": "planner", "cycles": 3, "sub_cycles": 1},
                       "old": {"role": "worker"}}}
            """);
        Assert.Equal("""{"planner": 3, "worker": 2, "subagents": 1}""", AiflowJson.Line(Usage.TaskCycles(t)));
    }

    [Fact]
    public void TaskStepsHaveMinutesHumanMinutesAndCyclesByRole()
    {
        var t = Obj("""
            {"history": [{"at": "2026-12-14T10:00:00+00:00", "to": "planning"},
                         {"at": "2026-12-14T10:30:00+00:00", "from": "planning", "to": "needs_human"},
                         {"at": "2026-12-14T10:45:00+00:00", "to": "in_progress"},
                         {"at": "2026-12-14T11:00:00+00:00", "to": "merged"}],
             "usage": {"s1": {"role": "planner", "steps": {"1": {"cycles": 4, "sub": 2}, "2": {"cycles": 1}}},
                       "reviewer": {"role": "reviewer", "steps": {"3": {"cycles": 2}}},
                       "s2": {"role": "worker", "steps": {"3": {"cycles": 7, "sub": 0}}},
                       "old": {"role": "worker", "cycles": 5}}}
            """);
        var steps = Usage.TaskSteps(t, new FixedClock(Noon));
        Assert.Equal(
            [
                """{"step": 1, "minutes": 45.0, "human_minutes": 15.0, "cycles": {"planner": 4, "subagents": 2}}""",
                """{"step": 2, "minutes": 0.0, "human_minutes": 0.0, "cycles": {"planner": 1}}""",
                """{"step": 3, "minutes": 15.0, "human_minutes": 0.0, "cycles": {"worker": 7, "reviewer": 2}}""",
            ],
            steps.Select(s => AiflowJson.Line(s)));
    }

    [Fact]
    public void DoneNoteIsTheLastNoteOfTheMoveToDone()
    {
        var t = Obj("""
            {"history": [{"to": "done", "note": "first"}, {"to": "done", "note": "second"}, {"to": "done"}, {"to": "x", "note": "no"}]}
            """);
        Assert.Equal("second", Usage.DoneNote(t));
        Assert.Null(Usage.DoneNote([]));
    }

    [Fact]
    public void ReviewerUsageHasTheReportedCostAndCyclesBySteps()
    {
        Assert.Null(Usage.ReviewerUsage(_project.Store, "t1"));
        AiflowJson.Write(Path.Combine(_project.Store.Runs, "t1", "reviewer.json"), AiflowJson.Parse("""
            {"runs": [{"at": "a", "model": "go/flash", "input": 300, "output": 30, "cost": 0.5, "steps": 4},
                      {"at": "b", "input": 10, "output": 40, "steps": 1}, "junk"]}
            """));
        var u = Usage.ReviewerUsage(_project.Store, "t1", at => at == "a" ? "2" : null)!;
        Assert.Equal(
            """{"role": "reviewer", "model": "opencode", "models": {"go/flash": {"input": 300, "output": 30, "cache_read": 0, "cache_write": 0, "cache_write_1h": 0, "reported_cost": 0.5, "cycles": 4}, "opencode": {"input": 10, "output": 40, "cache_read": 0, "cache_write": 0, "cache_write_1h": 0, "cycles": 1}}, "cycles": 5, "steps": {"2": {"cycles": 4, "sub": 0}}}""",
            AiflowJson.Line(u));
        Assert.Equal(2, Usage.ReviewerRuns(_project.Store, "t1").Count);
    }

    [Fact]
    public void ReviewerRunsWithCostZeroArePricedFromTheirTokens()
    {
        AiflowJson.Write(Path.Combine(_project.Store.Runs, "t2", "reviewer.json"), AiflowJson.Parse("""
            {"runs": [{"model": "go/deepseek-v4.1-flash", "input": 1000000, "output": 1000000, "cache_read": 1000000, "cost": 0.0, "steps": 1},
                      {"model": "go/deepseek-v4.1-flash", "input": 5, "cost": 2.0, "steps": 1},
                      {"model": "sonnet", "round": 1},
                      {"model": "go/unknown", "input": 10, "cost": 0.0},
                      {"model": "go/unknown", "input": 10, "cost": 1.5}]}
            """));
        var u = Usage.ReviewerUsage(_project.Store, "t2")!;
        var (priced, total, unknown) = Prices.Priced((JsonObject)u["models"]!, Prices.Table());
        // flash: 0.15 + 0.60 + 0.003 from the table, plus the reported 2.0; unknown: the reported part only
        Assert.Equal(0.753 + 2.0, (double)priced["go/deepseek-v4.1-flash"]!["cost"]!, 7);
        Assert.Equal(1.5, (double)priced["go/unknown"]!["cost"]!, 7);
        Assert.Equal(0.0, (double)priced["sonnet"]!["cost"]!, 7);  // a one-shot run: no tokens, not unpriced
        Assert.Equal(0.753 + 2.0 + 1.5, total, 7);
        Assert.Empty(unknown);
    }

    [Fact]
    public void CoordinatorChatIsTrackedAndItsUsageCollected()
    {
        var clock = new FixedClock(Noon);
        Usage.TrackCoordinator(_project.Store, null);
        Assert.False(File.Exists(Path.Combine(_project.Store.Runs, "coordinator.json")));
        Usage.TrackCoordinator(_project.Store, "c1", "sid", clock);
        Usage.TrackCoordinator(_project.Store, "c1", "other", clock);
        Assert.Equal("""{"c1": {"sid": "sid", "started_at": "2026-12-14T12:00:00+00:00"}}""",
            AiflowJson.Line(Usage.CoordinatorSessions(_project.Store)));

        var log = _env.Transcript("c1.jsonl", TranscriptTests.Message("m1", "2026-12-14T11:59:00Z", "claude-sonnet-5-5", 1000, 500) + "\n");
        File.SetLastWriteTimeUtc(log, Noon.UtcDateTime.AddMinutes(-1));
        Usage.CollectCoordinatorUsage(_project.Store, clock);
        var chat = Usage.CoordinatorSessions(_project.Store)["c1"]!;
        Assert.Equal(500, (long)chat["usage"]!["output"]!);
        Assert.Equal("2026-12-14T12:00:00+00:00", (string)chat["at"]!);

        var state = Usage.CoordinatorState(_project.Store, Prices.Table());
        Assert.Equal(1500, (long)state["tokens"]!);
        Assert.Equal(0.007, (double)state["cost"]!);  // 1000 × 2 + 500 × 10 per million
        Assert.Equal("2026-12-14T12:00:00+00:00", (string)state["chats"]![0]!["at"]!);
    }

    [Fact]
    public void TaskByModelSplitsTheRolesAndOnlyTheLeadingModelHasOutput()
    {
        // the subagent "small" wrote more than the model that led the worker's session
        var t = Obj("""
            {"usage": {
              "s1": {"role": "planner", "model": "claude-opus-5-6[1m]", "models": {"claude-opus-5-6[1m]": {"input": 10, "output": 5, "cache_read": 100, "cache_write": 0},
                                                                                   "claude-opus-5-6": {"input": 1, "output": 1, "cache_read": 0, "cache_write": 0}}},
              "s2": {"role": "worker", "model": "big", "models": {"big": {"input": 100, "output": 10, "cache_read": 5, "cache_write": 0},
                                                                 "small": {"input": 100, "output": 90, "cache_read": 5, "cache_write": 0}}},
              "s3": {"role": "session", "input": 50, "output": 5, "cache_read": 0, "cache_write": 0},
              "reviewer": {"role": "reviewer", "models": {"go/a": {"input": 1, "output": 1}, "go/b": {"input": 1, "output": 9}}}}}
            """);
        var roles = Usage.TaskByModel(t);
        Assert.Equal(new ModelTotal(6, 17, 117, null), Assert.Single(roles["planner"]).Value);
        Assert.Equal("claude-opus-5-6", roles["planner"].Keys.Single());
        Assert.Equal(new ModelTotal(10, 110, 115, null), roles["worker"]["big"]);
        Assert.Equal(new ModelTotal(0, 190, 195, null), roles["worker"]["small"]);
        Assert.Equal(new ModelTotal(5, 55, 55, null), roles["worker"]["?"]);
        Assert.Equal([0L, 9L], [roles["reviewer"]["go/a"].Output, roles["reviewer"]["go/b"].Output]);
        var byRole = Usage.TaskTokensByRole(t);
        foreach (var (role, models) in roles)
        {
            Assert.Equal((long)byRole[role]!, models.Values.Sum(u => u.Tokens));
        }

        Assert.False(roles.ContainsKey("designer"));
    }

    private static JsonObject Obj(string json) => (JsonObject)AiflowJson.Parse(json)!;
}
