using System.Text.Json.Nodes;
using Aiflow.Queue.Dispatch;
using Aiflow.Tools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>A task the user works on together with a session.</summary>
public sealed class InteractiveSessionTests : ProjectCase
{
    [Fact]
    public void SessionStartsTheSessionAgentWithoutThePlanner()
    {
        Add("live", new JsonObject { ["kind"] = "session", ["worker_model"] = "sonnet" });
        Tick();
        var t = Task("live");
        Assert.Equal("in_progress", JsonRead.Str(t["state"]));
        Assert.True(JsonRead.Truthy(t["direct"]) && JsonRead.Truthy(t["interactive"]));
        var run = LastLaunched;
        Assert.Equal("takt:session", JsonRead.Str(run["agent"]));
        Assert.Equal("worker: live", JsonRead.Str(run["name"]));
        Assert.Equal("sonnet", JsonRead.Str(run["model"]));
        Assert.Contains("takt serve live", JsonRead.Str(run["prompt"]));
        Assert.Empty((JsonArray)t["sessions"]!["planner"]!);
    }

    [Fact]
    public void SessionTakesNoConcurrencySlot()
    {
        SetConfig(new JsonObject { ["concurrency"] = 1 });
        Add("live", new JsonObject { ["kind"] = "session" });
        Add("work");
        Tick();
        var names = Claude.Launched.Select(x => JsonRead.Str(x["name"])).ToList();
        Assert.Contains("worker: live", names);
        Assert.Contains("planner: work", names); // the slot is free: the session does not hold it
    }

    [Fact]
    public void EndOfTurnWaitsForTheUserWithoutANudge()
    {
        Add("live", new JsonObject { ["kind"] = "session" });
        Tick();
        Claude.FinishTurn(Sid("live", "worker"));
        Age("live", 30, "worker");
        var events = Tick();
        Assert.Equal("in_progress", State("live"));
        Assert.Empty(Claude.Resumed); // no reminder to report
        Assert.Contains("needs_input", Kinds(events));
        Assert.DoesNotContain("needs_input", Kinds(Tick())); // once a session
        var row = LiveRow("live");
        Assert.Contains("ждёт вас", JsonRead.Str(row["needs"]));
        Assert.Equal("интерактивная сессия", JsonRead.Str(row["label"]));
        Assert.Empty((JsonArray)row["serve"]!);
    }

    [Fact]
    public void ReadyForReviewGoesToTheUsualReview()
    {
        Add("live", new JsonObject { ["kind"] = "session" });
        Tick();
        Gh.AddPr(7, "live");
        Report("live", "worker", "ready_for_review", 7);
        Claude.FinishTurn(Sid("live", "worker"));
        Tick();
        Assert.Equal("in_review", State("live"));
        Assert.Equal(7, JsonRead.Int(Task("live")["pr"]));
    }

    [Fact]
    public void DoneWithAPrLeavesThePrOpen()
    {
        Add("live", new JsonObject { ["kind"] = "session" });
        Tick();
        Gh.AddPr(8, "live");
        Report("live", "worker", "done", 8, summary: "PR оставлен вам");
        Claude.FinishTurn(Sid("live", "worker"));
        Tick();
        var t = Task("live");
        Assert.Equal("done", JsonRead.Str(t["state"]));
        Assert.Equal(8, JsonRead.Int(t["pr"]));
        Assert.DoesNotContain(Gh.Calls, c => c.Count >= 2 && c[0] == "pr" && c[1] == "close");
    }

    [Fact]
    public void AnEarlierIdleSessionOfTheRoleIsStopped()
    {
        Add("live", new JsonObject { ["kind"] = "session" });
        Tick();
        var old = Sid("live", "worker");
        Claude.FinishTurn(old, state: "blocked");
        Claude.Sessions[old]["pid"] = 4242;
        Claude.Sessions[FakeClaude.Sid(9)] = new JsonObject
        {
            ["id"] = FakeClaude.Sid(9),
            ["name"] = "worker: live",
            ["state"] = "working",
            ["sessionId"] = FakeClaude.Uuid(9),
            ["updatedAt"] = Ago(0),
            ["pid"] = 4343,
        };
        var t = Task("live");
        ((JsonArray)t["sessions"]!["worker"]!).Add(new JsonObject
        {
            ["id"] = FakeClaude.Sid(9),
            ["name"] = "worker: live",
            ["started_at"] = Ago(0),
            ["session_id"] = null,
        });
        Store.SaveTask(t);
        Tick();
        Assert.Equal([old], Claude.Stopped);
        Assert.Equal("working", JsonRead.Str(Claude.Sessions[FakeClaude.Sid(9)]["state"]));
        Tick();
        Assert.Equal([old], Claude.Stopped); // the stopped one is not touched again
    }

    [Fact]
    public void InteractiveOrdinaryTaskTellsTheWorkerToWait()
    {
        Add("ui", new JsonObject { ["complexity"] = "trivial", ["interactive"] = true });
        Tick();
        Assert.Equal("takt:worker", JsonRead.Str(LastLaunched["agent"]));
        Assert.Contains("This task is interactive", JsonRead.Str(LastLaunched["prompt"]));
    }

    [Fact]
    public void PlannerOfAnInteractiveTaskHoldsASlot()
    {
        SetConfig(new JsonObject { ["concurrency"] = 1 });
        Add("a", new JsonObject { ["interactive"] = true });
        Add("b", new JsonObject { ["interactive"] = true });
        Tick();
        Assert.Equal(["planner: a"], Claude.Launched.Select(x => JsonRead.Str(x["name"])));
        Assert.Contains("interactive", JsonRead.Str(Claude.Launched[0]["prompt"]));
    }

    [Fact]
    public void NewAttemptContinuesTheBranch()
    {
        Add("live", new JsonObject { ["kind"] = "session" });
        Tick();
        var prompt = JsonRead.Str(LastLaunched["prompt"]);
        Assert.Contains("git branch --list ai/live", prompt);
        Assert.Contains("do not start the scenario again", prompt);
    }

    [Fact]
    public void DiscussionMovesToASessionWithTheNamedModel()
    {
        Add("ui", new JsonObject { ["kind"] = "discuss", ["planner_model"] = "opus" });
        Tick();
        var planner = Sid("ui", "planner");
        Report("ui", "planner", "session", summary: "нужна живая правка UI", details: "фронт: npm run dev");
        Claude.FinishTurn(planner);
        var events = Tick();
        var t = Task("ui");
        Assert.Equal("session", JsonRead.Str(t["kind"]));
        Assert.Equal("in_progress", JsonRead.Str(t["state"]));
        Assert.Equal("opus", JsonRead.Str(t["worker_model"]));
        Assert.Contains(planner, Claude.Stopped);
        var run = LastLaunched;
        Assert.Equal("takt:session", JsonRead.Str(run["agent"]));
        Assert.Equal("opus", JsonRead.Str(run["model"]));
        Assert.Contains("npm run dev", JsonRead.Str(run["prompt"]));
        Assert.Contains("session", Kinds(events));
    }

    [Fact]
    public void TheModelNamedToThePlannerGoesToTheSession()
    {
        Add("ui", new JsonObject { ["kind"] = "discuss" }); // intake of an older version: the model only in the text
        Tick();
        Assert.Contains("--model", JsonRead.Str(LastLaunched["prompt"]));
        Reports.WriteReport(Project.Root, "ui", "planner", "session", summary: "живая правка", model: "opus", effort: "high");
        Claude.FinishTurn(Sid("ui", "planner"));
        Tick();
        var t = Task("ui");
        Assert.Equal("opus", JsonRead.Str(t["worker_model"]));
        Assert.Equal("high", JsonRead.Str(t["worker_effort"]));
        Assert.Equal("takt:session", JsonRead.Str(LastLaunched["agent"]));
        Assert.Equal("opus", JsonRead.Str(LastLaunched["model"]));
        var error = Assert.Throws<AiflowError>(() =>
            Reports.WriteReport(Project.Root, "ui", "planner", "session", effort: "huge"));
        Assert.Contains("effort", error.Message);
    }

    [Fact]
    public void TheContextNamedToThePlannerIsTheWindowOfTheSession()
    {
        Add("ui", new JsonObject { ["kind"] = "discuss" });
        Tick();
        Assert.Contains("--context", JsonRead.Str(LastLaunched["prompt"]));
        Reports.WriteReport(Project.Root, "ui", "planner", "session", summary: "живая правка", context: "1M");
        Claude.FinishTurn(Sid("ui", "planner"));
        Tick();
        Assert.Equal("takt:session", JsonRead.Str(LastLaunched["agent"]));
        Assert.Equal(1000000, JsonRead.Int(LastLaunched["window"]));
        var error = Assert.Throws<AiflowError>(() =>
            Reports.WriteReport(Project.Root, "ui", "planner", "session", context: "5M"));
        Assert.Contains("context", error.Message);
    }

    [Fact]
    public void PlannerMovesATaskToASession()
    {
        Add("ui");
        Tick();
        Report("ui", "planner", "session");
        Claude.FinishTurn(Sid("ui", "planner"));
        Tick();
        Assert.Equal("session", JsonRead.Str(Task("ui")["kind"]));
        Assert.Equal("takt:session", JsonRead.Str(LastLaunched["agent"]));
        Assert.Contains("--status session", JsonRead.Str(Claude.Launched[0]["prompt"]));
    }

    [Fact]
    public void AmendmentAsksForTheNextStepNotAReport()
    {
        Add("live", new JsonObject { ["kind"] = "session" });
        Tick();
        Claude.FinishTurn(Sid("live", "worker"));
        Age("live", 5, "worker");
        Amend("live", "сделай кнопку синей", "cli");
        Tick();
        Assert.Contains("next step of the session", LastResumed);
        Assert.DoesNotContain("ready_for_review", LastResumed);
        Assert.Equal("in_progress", State("live"));
    }

    [Fact]
    public void AWakeGoesOnInTheSameSession()
    {
        Add("plain");
        Tick();
        var sid = Sid("plain", "planner");
        Claude.FinishTurn(sid);
        Age("plain", 5, "planner");
        Amend("plain", "и ещё README", "cli");
        Tick();
        var entry = (JsonObject)Assert.Single((JsonArray)Task("plain")["sessions"]!["planner"]!)!;
        Assert.Equal((sid, FakeClaude.Uuid(1)), (JsonRead.Str(entry["id"]), JsonRead.Str(entry["session_id"])));
        Assert.Equal(400000, JsonRead.Int(entry["window"]));
        Assert.Contains("и ещё README", LastResumed);
        Assert.Empty(Claude.Stopped);
    }

    [Fact]
    public void SessionPromptMentionsUiPreviewFallbackAndFirstTurnServe()
    {
        SetConfig(new JsonObject { ["ui_preview"] = new JsonObject { ["command"] = "npm run storybook -- --port {port}", ["dir"] = "panel" } });
        Add("ui", new JsonObject { ["kind"] = "session" });

        Tick();

        var prompt = JsonRead.Str(LastLaunched["prompt"]);
        Assert.Contains("ui_preview: npm run storybook -- --port {port} (in panel)", prompt);
        Assert.Contains("takt serve ui in this first turn", prompt);
        Assert.Contains("built-in preview pane beside the chat", prompt);
    }

    [Fact]
    public void InteractiveTaskPromptsMentionServeBeforeReviewAndPanelPreview()
    {
        SetConfig(new JsonObject { ["ui_preview"] = new JsonObject { ["command"] = "npm run dev -- --port {port}", ["dir"] = "web" } });
        Add("ui", new JsonObject { ["state"] = "approved", ["pr"] = 12, ["interactive"] = true });

        Tick();

        var workerPrompt = JsonRead.Str(LastLaunched["prompt"]);
        Assert.Contains("for UI/GUI work start the preview with takt serve ui", workerPrompt);
        Assert.Contains("ui_preview: npm run dev -- --port {port} (in web)", workerPrompt);
        Assert.Contains("panel preview pane", workerPrompt);

        var directPrompt = global::Aiflow.Queue.Prompts.Prompts.DirectPrompt(Project.Store, Task("ui"), Project.Store.Config());
        Assert.Contains("for UI/GUI work start the preview with takt serve ui", directPrompt);
        Assert.Contains("ui_preview: npm run dev -- --port {port} (in web)", directPrompt);
    }

    [Fact]
    public void InteractiveSessionPromptsDefaultToPrIntoReviewPipeline()
    {
        var sessionRules = AppFiles.AgentRules("session");
        Assert.Contains("Default for code changes — PR into review", sessionRules);
        Assert.Contains("ask whether to open a PR or skip review.", sessionRules);
        Assert.DoesNotContain("If nobody said it, ask the user and end your turn.", sessionRules);

        Add("live", new JsonObject { ["kind"] = "session" });
        Tick();
        var sessionPrompt = JsonRead.Str(LastLaunched["prompt"]);
        Assert.Contains("immediately run checks, push, open a non-draft PR and report ready_for_review without asking how to finish", sessionPrompt);

        var resumeInteractive = global::Aiflow.Queue.Prompts.Prompts.ResumeFinish["interactive"];
        Assert.Contains("ready_for_review without asking how to finish", resumeInteractive);
        Assert.DoesNotContain("decides how to finish", resumeInteractive);

        Add("live-pr", new JsonObject { ["kind"] = "session", ["pr"] = 19 });
        Tick();
        var livePrPrompt = JsonRead.Str(LastLaunched["prompt"]);
        Assert.Contains("immediately report ready_for_review with --pr 19 without asking how to finish", livePrPrompt);
        Assert.DoesNotContain("decides how to finish", livePrPrompt);

        Add("planned", new JsonObject { ["state"] = "approved", ["pr"] = 14, ["interactive"] = true });
        var interactiveNote = global::Aiflow.Queue.Prompts.Prompts.InteractiveNote(Task("planned"), Project.Store.Config());
        Assert.Contains("ready_for_review without asking how to finish", interactiveNote);
        Assert.Contains("gh pr ready", interactiveNote);
    }

    private void Amend(string tid, string text, string source) =>
        Patch(tid, new JsonObject
        {
            ["amendments"] = new JsonArray(new JsonObject
            {
                ["n"] = 1,
                ["text"] = text,
                ["at"] = Ago(0),
                ["source"] = source,
            }),
        });
}

/// <summary>The last words of a session that waits.</summary>
public sealed class BlockedSessionSaysWhyTests : ProjectCase
{
    private string Start()
    {
        Add("a");
        Tick();
        return Sid("a", "planner");
    }

    private void Says(string sid, string text)
    {
        var row = new JsonObject
        {
            ["type"] = "assistant",
            ["message"] = new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
            },
        };
        Env.Transcript($"{JsonRead.Str(Claude.Sessions[sid]["sessionId"])}.jsonl", row.ToJsonString() + "\n", "p");
    }

    [Fact]
    public void EventTellsWhatTheBlockedSessionAsks()
    {
        var sid = Start();
        Claude.Sessions[sid]["state"] = "blocked";
        Claude.Sessions[sid]["waitingFor"] = "ответ";
        Says(sid, "Разрешите защищённый путь .claude/skills/x");
        var events = Tick();
        Assert.Contains("защищённый путь", string.Join(" ", events.Select(e => JsonRead.Str(e["text"]))));
        Assert.Equal("сессия ждёт ответа: Разрешите защищённый путь .claude/skills/x", JsonRead.Str(LiveRow()["needs"]));
    }

    private static (bool, List<string>) Asks(JsonObject row) =>
        (JsonRead.Truthy(row["asks_paths"]), [.. (row["wants_paths"] as JsonArray ?? []).Select(x => JsonRead.Str(x))]);

    private static string Text((bool Asks, List<string> Paths) a) => $"{a.Asks} [{string.Join(", ", a.Paths)}]";

    [Fact]
    public void BlockedReportWithAProtectedPathIsAPathRequest()
    {
        Start();
        Report("a", "planner", "blocked", summary: "the plan needs the memory sampler in ci.yml",
            paths: [".github/workflows/ci.yml"]);
        Claude.FinishTurn(Sid("a", "planner"));
        Tick();
        var t = Task("a");
        Assert.Equal("needs_human", JsonRead.Str(t["state"]));
        Assert.Equal("paths", JsonRead.Str(((JsonArray)t["history"]!)[^1]!["code"]));
        Assert.Equal("True [.github/workflows/ci.yml]", Text(Asks(Row())));
    }

    [Fact]
    public void ActionDeniedByClaudeCodeIsNotAPathRequest()
    {
        Start();
        Report("a", "planner", "blocked",
            summary: "Amendment 2 needs a new file .github/workflows/codeql.yml (listed in allowed_protected_paths), "
                + "but the Claude Code auto-mode classifier denied the Write (Undermining Oversight).");
        Claude.FinishTurn(Sid("a", "planner"));
        Tick();
        var t = Task("a");
        Assert.Equal("needs_human", JsonRead.Str(t["state"]));
        Assert.Contains("Инструмент не дал сессии выполнить действие", JsonRead.Str(t["human_action"]));
        Assert.False(JsonRead.Truthy(Row()["asks_paths"]));
    }

    private static List<string> Paths(JsonObject t) =>
        [.. (t["path_request"] as JsonArray ?? []).Select(x => JsonRead.Str(x))];

    [Theory]
    [InlineData("This plan touches no protected paths")]
    [InlineData("Защищённый путь `.github/workflows/ci.yml` не нужен")]
    [InlineData("A person runs aiflow allow-path a .github/**")]
    public void WordsAboutProtectedPathsAreNotARequest(string said)
    {
        var sid = Start();
        Says(sid, said);
        Gh.AddPr(7, "a");
        Report("a", "planner", "plan_ready", 7, summary: said);
        Tick();
        Assert.Equal("plan_review", JsonRead.Str(Task("a")["state"]));
        Assert.Empty(Paths(Task("a")));
        Assert.Equal("False []", Text(Asks(LiveRow())));
    }

    [Fact]
    public void PlanThatAsksForAProtectedPathShowsTheAllowButton()
    {
        Start();
        Gh.AddPr(7, "a");
        Report("a", "planner", "plan_ready", 7, paths: [".github/**"]);
        Tick();
        Assert.Equal("plan_review", JsonRead.Str(Task("a")["state"]));
        Assert.Equal([".github/**"], Paths(Task("a")));
        Assert.Equal("True [.github/**]", Text(Asks(LiveRow())));
        // aiflow allow-path queues this command while a pass runs
        Store.Command(new JsonObject { ["cmd"] = "allow_paths", ["id"] = "a", ["paths"] = new JsonArray(".github/**") });
        Tick();
        Assert.Equal("False []", Text(Asks(LiveRow())));
    }

    [Fact]
    public void NewPlanWithoutTheRequestClearsIt()
    {
        Start();
        Gh.AddPr(7, "a");
        Report("a", "planner", "plan_ready", 7, paths: [".github/**"]);
        Tick();
        Report("a", "planner", "plan_ready", 7);
        Tick();
        Assert.Empty(Paths(Task("a")));
        Assert.Equal("False []", Text(Asks(LiveRow())));
    }

    [Theory]
    [InlineData("planner", "planning")]
    [InlineData("worker", "in_progress")]
    [InlineData("worker", "in_review")]
    public void StopThatAsksForAPathHasTheCodePaths(string role, string state)
    {
        Gh.AddPr(7, "a");
        Add("a", new JsonObject { ["state"] = state, ["pr"] = 7 });
        // the words of a refusal of Claude Code do not beat the request
        Report("a", role, "blocked", summary: "permission denied without it", paths: [".github/**"]);
        Tick();
        var t = Task("a");
        Assert.Equal("needs_human", JsonRead.Str(t["state"]));
        Assert.Equal("paths", JsonRead.Str(((JsonArray)t["history"]!)[^1]!["code"]));
        Assert.Equal("True [.github/**]", Text(Asks(Row())));
    }

    [Fact]
    public void AllowedPathWakesTheSessionThatAsked()
    {
        var sid = Start();
        Claude.Sessions[sid]["state"] = "blocked";
        Claude.Sessions[sid]["waitingFor"] = "ответ";
        Tick();
        Store.Command(new JsonObject { ["cmd"] = "paths_allowed", ["id"] = "a", ["paths"] = new JsonArray(".claude/skills/x/SKILL.md") });
        Tick();
        Assert.Contains("allowed these protected paths", LastResumed);
    }

    [Theory]
    [InlineData("plan_review")]
    [InlineData("plan_check")]
    [InlineData("approved")]
    public void AllowedPathsDoNotWakePlannerWhileWaitingForWorker(string state)
    {
        var sid = Start();
        Gh.AddPr(7, "a", draft: true);
        Claude.FinishTurn(sid);
        var t = Task("a");
        t["state"] = state;
        t["pr"] = 7;
        t["path_request"] = new JsonArray(".github/**");
        t["paths_to_tell"] = new JsonArray(".github/old.yml");
        Store.SaveTask(t);
        Store.Command(new JsonObject { ["cmd"] = "allow_paths", ["id"] = "a", ["paths"] = new JsonArray(".github/**") });
        Store.Command(new JsonObject { ["cmd"] = "paths_allowed", ["id"] = "a", ["paths"] = new JsonArray(".github/**") });
        Tick();
        Assert.Empty(Claude.Resumed);
        var after = Task("a");
        Assert.Equal([".github/**"], ((JsonArray)after["allowed_protected_paths"]!).Select(JsonRead.Str));
        Assert.False(after.ContainsKey("path_request"));
        Assert.False(after.ContainsKey("paths_to_tell"));
    }

    [Fact]
    public void AllowingPathsAndApprovingPlanMovesToApproved()
    {
        var sid = Start();
        Gh.AddPr(7, "a", draft: true);
        Report("a", "planner", "plan_ready", 7, paths: [".github/**"]);
        Claude.FinishTurn(sid);
        Tick();
        Assert.Equal("plan_review", State("a"));

        Gh.Prs[7]["labels"] = new JsonArray(new JsonObject { ["name"] = "plan-approved" });
        Store.Command(new JsonObject { ["cmd"] = "allow_paths", ["id"] = "a", ["paths"] = new JsonArray(".github/**") });
        Tick();

        Assert.Empty(Claude.Resumed);
        var t = Task("a");
        Assert.True(JsonRead.Str(t["state"]) is "approved" or "in_progress", JsonRead.Str(t["state"]));
        Assert.Equal([".github/**"], ((JsonArray)t["allowed_protected_paths"]!).Select(JsonRead.Str));
        Assert.False(t.ContainsKey("path_request"));
        Assert.False(t.ContainsKey("paths_to_tell"));
    }

    [Fact]
    public void ApprovingPlanClearsRemainingPathRequest()
    {
        var sid = Start();
        Gh.AddPr(7, "a", draft: true);
        Report("a", "planner", "plan_ready", 7, paths: [".github/**"]);
        Claude.FinishTurn(sid);
        Tick();
        Assert.Equal("True [.github/**]", Text(Asks(LiveRow())));

        Gh.Prs[7]["labels"] = new JsonArray(new JsonObject { ["name"] = "plan-approved" });
        Tick();

        var t = Task("a");
        Assert.True(JsonRead.Str(t["state"]) is "approved" or "in_progress", JsonRead.Str(t["state"]));
        Assert.False(t.ContainsKey("path_request"));
        Assert.Equal("False []", Text(Asks(LiveRow())));
    }
}

/// <summary>The reason code of the move to a human.</summary>
public sealed class StatsTests : ProjectCase
{
    [Fact]
    public void TheReasonCodeIsWrittenToTheHistory()
    {
        var d = NewDispatcher();
        var t = Add("a", new JsonObject { ["state"] = "in_review" });
        d.ToHuman(t, "ревьюер не вернул валидный JSON", "tool");
        Assert.Equal("tool", JsonRead.Str(((JsonArray)t["history"]!)[^1]!["code"]));
        t = Add("b", new JsonObject { ["state"] = "in_progress" });
        d.ToHuman(t, "Blocked: src/x.ts is a protected path", "asks");
        Assert.Equal("asks", JsonRead.Str(((JsonArray)t["history"]!)[^1]!["code"])); // words are not a request
        // an older request is open: the report that stops the task asks for nothing
        t = Add("d", new JsonObject { ["state"] = "in_progress", ["path_request"] = new JsonArray("src/x.ts") });
        d.ToHuman(t, "нет доступа к БД", "asks", new JsonObject { ["status"] = "blocked" });
        Assert.Equal("asks", JsonRead.Str(((JsonArray)t["history"]!)[^1]!["code"]));
        // every requested path is allowed already
        t = Add("e", new JsonObject { ["state"] = "in_progress", ["allowed_protected_paths"] = new JsonArray("src/**") });
        d.ToHuman(t, "нет доступа к БД", "asks",
            new JsonObject { ["status"] = "blocked", ["paths"] = new JsonArray("src/x.ts") });
        Assert.Equal("asks", JsonRead.Str(((JsonArray)t["history"]!)[^1]!["code"]));
        t = Add("c", new JsonObject { ["state"] = "in_progress" });
        d.ToHuman(t, "что-то ещё");
        Assert.Equal("other", JsonRead.Str(((JsonArray)t["history"]!)[^1]!["code"]));
    }
}

/// <summary>An error in the aiflow code on one task does not stop the other tasks of the project.</summary>
public sealed class TaskCrashTests : ProjectCase
{
    private sealed class Crashing(Store store, SessionClis clis, IGh gh, DispatchSpawners spawners, string tid)
        : Dispatcher(store, clis, gh, spawners, network: new FakeNetworkProbe())
    {
        protected override void Advance(JsonObject t)
        {
            if (JsonRead.Str(t["id"]) == tid)
            {
                t["title"] = "изменено наполовину";
                throw new KeyNotFoundException("pr");
            }

            base.Advance(t);
        }
    }

    protected override Dispatcher NewDispatcher() => new Crashing(Store, Clis, Gh, Spawners, "a");

    [Fact]
    public void TheOtherTasksGoOnAndThePassReportsTheCrash()
    {
        Add("a", new JsonObject { ["title"] = "как было" });
        Add("b");
        TaskErrors? error = null;
        for (var i = 0; i < 2; i++)
        {
            error = Assert.Throws<TaskErrors>(Tick);
        }

        Assert.Contains("задача a: ошибка в коде Takt (KeyNotFoundException: pr)", error!.Message);
        Assert.NotNull(error.Events);
        Assert.Equal("planning", State("b")); // the schedule reached b
        Assert.Equal("как было", JsonRead.Str(Task("a")["title"])); // the half-changed task did not reach the disk
        var log = File.ReadAllText(Path.Combine(Project.Root, ".aiflow", "a", "log.jsonl"));
        Assert.Single(log.Split('\n'), l => l.Contains("\"traceback\"", StringComparison.Ordinal)); // once a cause
        Assert.Contains("KeyNotFoundException", log);
    }
}

/// <summary>
/// The worker ended its turn and waits for a background command, and the command hung: the session is still "working".
/// </summary>
public sealed class HungBackgroundTests : ProjectCase
{
    private string Transcript(string sid) =>
        Path.Combine(Env.ClaudeDir, "projects", "p", $"{JsonRead.Str(Claude.Sessions[sid]["sessionId"])}.jsonl");

    private string WorkerWaits(double minutes = 45, double outputAge = 45, bool finished = false)
    {
        ToDelegated("a");
        var sid = Sid("a", "worker");
        Assert.Equal("working", JsonRead.Str(Claude.Sessions[sid]["state"]));
        var output = Path.Combine(Env.Dir, "tasks", "bg1.output");
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        File.WriteAllText(output, string.Empty);
        var rows = new List<JsonObject>
        {
            Row("assistant", new JsonArray(new JsonObject
            {
                ["type"] = "tool_use",
                ["id"] = "toolu_1",
                ["name"] = "Bash",
                ["input"] = new JsonObject { ["command"] = "bash tools/check.sh" },
            })),
            Row("user", new JsonArray(new JsonObject
            {
                ["type"] = "tool_result",
                ["tool_use_id"] = "toolu_1",
                ["content"] = "Command did not complete within its 120s timeout and was moved to the background "
                    + $"(ID: bg1). Output is being written to: {output}. You will be notified when it completes.",
            })),
            Row("assistant", new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "The check runs in the background." })),
        };
        if (finished)
        {
            rows.Add(Row("user", "<task-notification>\n<task-id>bg1</task-id>\n<status>completed</status>\n</task-notification>"));
        }

        var path = Env.Transcript($"{JsonRead.Str(Claude.Sessions[sid]["sessionId"])}.jsonl",
            string.Concat(rows.Select(r => r.ToJsonString() + "\n")), "p");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow - TimeSpan.FromMinutes(minutes));
        File.SetLastWriteTimeUtc(output, DateTime.UtcNow - TimeSpan.FromMinutes(outputAge));
        Transcripts.ForgetCaches();
        Age("a", minutes);
        return sid;
    }

    private static JsonObject Row(string type, JsonNode content) =>
        new() { ["type"] = type, ["message"] = new JsonObject { ["content"] = content } };

    [Fact]
    public void HungCommandStopsTheSessionAndContinuesItWithTheReason()
    {
        var sid = WorkerWaits();
        var events = Tick();
        Assert.Equal("in_progress", State("a"));
        Assert.Single(Claude.Resumed);
        Assert.Contains("background command bg1", LastResumed);
        Assert.Contains("bash tools/check.sh", LastResumed);
        Assert.Contains("timeout 20m", LastResumed);
        Assert.Contains("resumed", Kinds(events));
        Assert.Equal("working", JsonRead.Str(Claude.Sessions[sid]["state"])); // continued
    }

    [Fact]
    public void CommandThatStillWritesOutputIsLeftAlone()
    {
        WorkerWaits(outputAge: 3);
        Tick();
        Assert.Equal("in_progress", State("a"));
        Assert.Empty(Claude.Resumed);
    }

    [Fact]
    public void FinishedCommandIsNotTakenForAHungOne()
    {
        WorkerWaits(finished: true);
        Tick();
        Assert.Empty(Claude.Resumed);
    }

    [Fact]
    public void QuietSessionShorterThanTheLimitIsLeftAlone()
    {
        WorkerWaits(minutes: 20, outputAge: 20);
        Tick();
        Assert.Empty(Claude.Resumed);
    }

    [Fact]
    public void TheSameCommandHungAgainGoesToHuman()
    {
        WorkerWaits();
        Tick();
        Assert.Equal(["bg1"], ((JsonArray)Task("a")["hung_jobs"]!).Select(x => JsonRead.Str(x)));
        File.SetLastWriteTimeUtc(Transcript(Sid("a", "worker")), DateTime.UtcNow - TimeSpan.FromMinutes(45));
        Transcripts.ForgetCaches();
        Age("a", 45);
        Tick();
        Assert.Equal("needs_human", State("a"));
        Assert.Contains("фоновую команду", JsonRead.Str(Task("a")["human_reason"]));
        Assert.Single(Claude.Resumed);
    }

    [Fact]
    public void WatchingCanBeTurnedOff()
    {
        SetConfig(new JsonObject { ["background_idle_minutes"] = 0 });
        WorkerWaits();
        Tick();
        Assert.Empty(Claude.Resumed);
    }
}
