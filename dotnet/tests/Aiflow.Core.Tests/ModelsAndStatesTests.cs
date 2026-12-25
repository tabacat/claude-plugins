using System.Text.Json.Nodes;

namespace Aiflow.Core.Tests;

/// <summary>Model choice, settings defaults and task state helpers.</summary>
public sealed class ModelsAndStatesTests
{
    [Fact]
    public void CheckModelFieldAcceptsAliasesIdsAndEfforts()
    {
        Assert.Null(Models.CheckModelField("worker_model", (string?)null));
        Assert.Null(Models.CheckModelField("worker_model", " Default "));
        Assert.Null(Models.CheckModelField("planner_effort", "по умолчанию"));
        Assert.Equal("high", Models.CheckModelField("worker_effort", " HIGH "));
        Assert.Equal("claude-opus-4-5[1m]", Models.CheckModelField("worker_model", "claude-opus-4-5[1m]"));

        Assert.Throws<AiflowError>(() => Models.CheckModelField("worker_effort", "huge"));
        var e = Assert.Throws<AiflowError>(() => Models.CheckModelField("planner_model", "bad name!"));
        Assert.Contains("planner_model: 'bad name!'", e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("200k", "200000")]
    [InlineData("1M", "1000000")]
    [InlineData("400000", "400000")]
    [InlineData(" 100K ", "100000")]
    [InlineData("default", null)]
    [InlineData("", null)]
    public void CheckModelFieldReadsAContextSize(string text, string? tokens) =>
        Assert.Equal(tokens, Models.CheckModelField("worker_context", text));

    [Theory]
    [InlineData("50k")]
    [InlineData("2M")]
    [InlineData("200")]
    [InlineData("abc")]
    [InlineData("1.5M")]
    [InlineData("99999999999999999999")]
    public void CheckModelFieldRefusesABadContextSize(string text)
    {
        var e = Assert.Throws<AiflowError>(() => Models.CheckModelField("planner_context", text));
        Assert.Contains("planner_context", e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("false")]
    [InlineData("[]")]
    [InlineData("{}")]
    public void CheckModelFieldRefusesAFalsyJsonValueAsAContextSize(string json) =>
        Assert.Throws<AiflowError>(() => Models.CheckModelField("worker_context", JsonNode.Parse(json)));

    [Fact]
    public void ContextChoiceTakesTheTaskBeforeTheProject()
    {
        var cfg = Settings.DefaultConfig();
        var t = new JsonObject { ["planner_context"] = "150000", ["worker_context"] = "1000000", ["complexity"] = "complex" };
        Assert.Equal(150000, Models.ContextChoice(cfg, t, "planner"));
        Assert.Equal(1000000, Models.ContextChoice(cfg, t, "worker"));
        cfg["planner_context"] = 0;
        Assert.Equal(150000, Models.ContextChoice(cfg, t, "planner"));
        Assert.Equal(220000, Models.ContextChoice(cfg, new JsonObject { ["planner_context"] = null }, "worker"));
    }

    [Fact]
    public void WorkerChoiceGoesByTaskThenOpusEffortThenComplexity()
    {
        var cfg = Settings.DefaultConfig();
        Assert.Equal(("sonnet", "medium"), Strings(Models.WorkerChoice(cfg, [])));
        Assert.Equal(("haiku", "high"), Strings(Models.WorkerChoice(cfg, new JsonObject { ["complexity"] = "trivial" })));
        Assert.Equal(("opus", "medium"), Strings(Models.WorkerChoice(cfg, new JsonObject { ["complexity"] = "complex" })));
        Assert.Equal(("sonnet", "max"), Strings(Models.WorkerChoice(cfg, new JsonObject { ["worker_effort"] = "max" })));

        cfg["worker_opus_effort"] = "";
        Assert.Equal(("opus", "high"), Strings(Models.WorkerChoice(cfg, new JsonObject { ["complexity"] = "complex" })));
        cfg["worker_model"] = "sonnet";
        cfg["worker_effort"] = "low";
        Assert.Equal(("sonnet", "low"), Strings(Models.WorkerChoice(cfg, new JsonObject { ["complexity"] = "complex" })));
    }

    [Fact]
    public void PlannerChoiceTakesTheTaskFirstAndComplexFromADictionary()
    {
        var cfg = Settings.DefaultConfig();
        Assert.Equal(("opus", "medium"), Strings(Models.PlannerChoice(cfg, [])));
        cfg["planner_model"] = new JsonObject { ["simple"] = "sonnet", ["complex"] = "fable" };
        Assert.Equal(("fable", "medium"), Strings(Models.PlannerChoice(cfg, [])));
        Assert.Equal(("haiku", "low"),
            Strings(Models.PlannerChoice(cfg, new JsonObject { ["planner_model"] = "haiku", ["planner_effort"] = "low" })));
        Assert.Equal(("sonnet", "medium"),
            Strings(Models.PlannerChoice(cfg, [], (JsonValue.Create("sonnet"), JsonValue.Create("medium")))));
    }

    [Fact]
    public void TheDesignerHasItsOwnModelToolAndContext()
    {
        var cfg = Settings.DefaultConfig();
        cfg["designer_model"] = "sonnet";
        cfg["designer_effort"] = "high";
        cfg["designer_tool"] = "codex";
        cfg["designer_context"] = 300000;
        cfg["worker_model"] = "haiku";

        // the complexity does not matter: nobody assessed the task yet
        Assert.Equal(("sonnet", "high"), Strings(Models.DesignerChoice(cfg, new JsonObject { ["complexity"] = "complex" })));
        Assert.Equal("codex", Models.ToolChoice(cfg, [], "designer"));
        Assert.Equal("claude", Models.ToolChoice(cfg, [], "planner"));
        Assert.Equal(300000, Models.ContextChoice(cfg, [], "designer"));

        var own = new JsonObject { ["designer_model"] = "fable", ["designer_effort"] = "max", ["designer_context"] = "150000" };
        Assert.Equal(("fable", "max"), Strings(Models.DesignerChoice(cfg, own)));
        Assert.Equal(150000, Models.ContextChoice(cfg, own, "designer"));
        Assert.Contains("designer_effort", Assert.Throws<AiflowError>(() => Models.CheckModelField("designer_effort", "huge")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PlannerTakesTheSimpleRowOnlyForATaskAssessedSimple()
    {
        var cfg = Settings.DefaultConfig();
        cfg["planner_model"] = new JsonObject { ["complex"] = "opus", ["simple"] = "sonnet" };
        cfg["planner_effort"] = new JsonObject { ["complex"] = "high", ["simple"] = "low" };

        // the first turn: the task is not assessed yet
        Assert.Equal(("opus", "high"), Strings(Models.PlannerChoice(cfg, [])));
        Assert.Equal(("sonnet", "low"), Strings(Models.PlannerChoice(cfg, new JsonObject { ["complexity"] = "simple" })));
        Assert.Equal(("sonnet", "low"), Strings(Models.PlannerChoice(cfg, new JsonObject { ["complexity"] = "trivial" })));
        Assert.Equal(("opus", "high"), Strings(Models.PlannerChoice(cfg, new JsonObject { ["complexity"] = "complex" })));
        Assert.Equal("simple", Models.PlannerLevel(new JsonObject { ["complexity"] = "trivial" }));
    }

    [Fact]
    public void WorkerOpusEffortAppliesOnlyToClaudeCode()
    {
        var cfg = Settings.DefaultConfig();
        cfg["worker_tool"] = new JsonObject { ["complex"] = "custom-aider" };
        cfg["worker_opus_effort"] = "max";
        cfg["worker_effort"] = "medium";
        Assert.Equal(("opus", "medium"), Strings(Models.WorkerChoice(cfg, new JsonObject { ["complexity"] = "complex" })));
        cfg["worker_tool"] = "claude";
        Assert.Equal(("opus", "max"), Strings(Models.WorkerChoice(cfg, new JsonObject { ["complexity"] = "complex" })));
    }

    [Fact]
    public void ContextChoiceIsClampedAndZeroMeansUnset()
    {
        var cfg = Settings.DefaultConfig();
        Assert.Equal(400000, Models.ContextChoice(cfg, [], "planner"));
        Assert.Equal(220000, Models.ContextChoice(cfg, [], "worker"));
        cfg["planner_context"] = 5;
        Assert.Equal(100000, Models.ContextChoice(cfg, [], "planner"));
        cfg["planner_context"] = 5000000;
        Assert.Equal(1000000, Models.ContextChoice(cfg, [], "planner"));
        cfg["planner_context"] = 0;
        Assert.Equal(0, Models.ContextChoice(cfg, [], "planner"));
        cfg["planner_context"] = "much";
        Assert.Equal(0, Models.ContextChoice(cfg, [], "planner"));
        cfg["worker_context"] = new JsonObject { ["simple"] = 150000, ["complex"] = 300000 };
        Assert.Equal(300000, Models.ContextChoice(cfg, new JsonObject { ["complexity"] = "complex" }, "worker"));
    }

    [Fact]
    public void DefaultConfigIsAFreshCopyWithAFixedKeyOrder()
    {
        var a = Settings.DefaultConfig();
        a["concurrency"] = 9;
        var b = Settings.DefaultConfig();
        Assert.Equal(2, (int)b["concurrency"]!);
        var keys = b.Select(p => p.Key).ToList();
        Assert.Equal("concurrency", keys[0]);
        Assert.Equal("protected_paths", keys[^1]);
        Assert.Equal(84, keys.Count); // ui_port and tick_seconds are service settings
        Assert.Equal(30, (int)b["session_idle_minutes"]!);
    }

    [Fact]
    public void NotifyLevelFallsBackToAnswers()
    {
        Assert.Equal("answers", Settings.NotifyLevel([]));
        Assert.Equal("all", Settings.NotifyLevel(new JsonObject { ["notify"] = "ALL" }));
        Assert.Equal("answers", Settings.NotifyLevel(new JsonObject { ["notify"] = "loud" }));
        Assert.True(Settings.ShouldNotify([], "answered"));
        Assert.False(Settings.ShouldNotify([], "merged"));
        Assert.True(Settings.ShouldNotify(new JsonObject { ["notify"] = "important" }, "merged"));
        Assert.False(Settings.ShouldNotify(new JsonObject { ["notify"] = "important" }, "started"));
        Assert.True(Settings.NotifyStatus(new JsonObject { ["notify"] = "all" }));
    }

    [Fact]
    public void PauseHelpers()
    {
        var pauses = new JsonObject { ["rate_limit"] = new JsonObject(), ["integration_red"] = new JsonObject(), ["manual"] = new JsonObject() };
        Assert.Equal(["manual", "rate_limit"], TaskStates.QueuePauses(pauses));
        Assert.Equal(["integration_red"], TaskStates.KeptPauses(pauses));
        Assert.Equal(["integration_red", "manual", "rate_limit"], TaskStates.BlockingPauses(pauses));
        Assert.Equal(["manual", "rate_limit"], TaskStates.BlockingPauses(pauses, new JsonObject { ["base_fix"] = true }));
        Assert.Equal("ask", TaskStates.BaseFixMode(new JsonObject { ["base_fix"] = "sometimes" }));
        Assert.Equal("off", TaskStates.BaseFixMode(null));
        Assert.Equal("auto", TaskStates.BaseFixMode(new JsonObject { ["base_fix"] = "AUTO" }));
    }

    [Fact]
    public void StationsAndStepSpansFollowTheHistory()
    {
        var t = new JsonObject
        {
            ["history"] = new JsonArray(
                new JsonObject { ["at"] = "2026-12-13T10:00:00+00:00", ["event"] = "created", ["by"] = "intake" },
                new JsonObject { ["at"] = "2026-12-13T10:10:00+00:00", ["from"] = "new", ["to"] = "planning" },
                new JsonObject { ["at"] = "2026-12-13T10:30:00+00:00", ["from"] = "planning", ["to"] = "needs_human" },
                new JsonObject { ["at"] = "2026-12-13T11:00:00+00:00", ["from"] = "needs_human", ["to"] = "in_progress" }),
        };
        Assert.Equal(new[] { 0, 1, 3 }, TaskStates.VisitedStations(t));
        Assert.Equal(new[] { 0, 4 }, TaskStates.VisitedStations(new JsonObject { ["stations"] = new JsonArray(4) }));

        var clock = new FixedClock(new DateTimeOffset(2026, 12, 13, 12, 0, 0, TimeSpan.Zero));
        var spans = TaskStates.StepSpans(t, clock);
        Assert.Equal(new[] { (0, false), (1, false), (1, true), (3, false) }, spans.Select(s => (s.Station, s.Human)));
        Assert.Equal(clock.Now, spans[^1].End);

        var step = TaskStates.StepFinder(t, clock);
        Assert.Equal("1", step("2026-12-13T10:20:00Z"));
        Assert.Equal("3", step("2026-12-13T11:30:00Z"));
        Assert.Null(step("2026-12-13T09:00:00Z"));
        Assert.Null(step(null));
    }

    [Fact]
    public void KindHelpers()
    {
        Assert.True(TaskStates.IsInteractive(new JsonObject { ["kind"] = "session" }));
        Assert.True(TaskStates.HoldsNoSlot(new JsonObject { ["interactive"] = true, ["state"] = "in_progress" }));
        Assert.False(TaskStates.HoldsNoSlot(new JsonObject { ["interactive"] = true, ["state"] = "planning" }));
        Assert.True(TaskStates.IsDirect(new JsonObject { ["complexity"] = "trivial" }));
        Assert.False(TaskStates.IsDirect([]));
        Assert.Matches(TaskStates.TaskIdRegex(), "dotnet-core");
        Assert.DoesNotMatch(TaskStates.TaskIdRegex(), "-x");
    }

    private static (string?, string?) Strings((JsonNode? Model, JsonNode? Effort) choice) =>
        (JsonRead.AsString(choice.Model), JsonRead.AsString(choice.Effort));
}
