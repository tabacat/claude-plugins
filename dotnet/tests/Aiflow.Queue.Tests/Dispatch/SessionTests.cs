using System.Text.Json.Nodes;
using Aiflow.Queue.Dispatch;
using Aiflow.Tools;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary><c>InteractiveSession</c> of <c>test_session.py</c>: a task the user works on together with a session.</summary>
public sealed class InteractiveSessionTests : ProjectCase
{
    [Fact]
    public void SessionStartsTheSessionAgentWithoutThePlanner()
    {
        Add("live", new JsonObject { ["kind"] = "session", ["worker_model"] = "sonnet" });
        Tick();
        var t = Task("live");
        Assert.Equal("in_progress", Py.Str(t["state"]));
        Assert.True(Py.Truthy(t["direct"]) && Py.Truthy(t["interactive"]));
        var run = LastLaunched;
        Assert.Equal("aiflow:session", Py.Str(run["agent"]));
        Assert.Equal("worker: live", Py.Str(run["name"]));
        Assert.Equal("sonnet", Py.Str(run["model"]));
        Assert.Contains("aiflow serve live", Py.Str(run["prompt"]));
        Assert.Empty((JsonArray)t["sessions"]!["planner"]!);
    }

    [Fact]
    public void SessionTakesNoConcurrencySlot()
    {
        SetConfig(new JsonObject { ["concurrency"] = 1 });
        Add("live", new JsonObject { ["kind"] = "session" });
        Add("work");
        Tick();
        var names = Claude.Launched.Select(x => Py.Str(x["name"])).ToList();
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
        Assert.Contains("ждёт вас", Py.Str(row["needs"]));
        Assert.Equal("интерактивная сессия", Py.Str(row["label"]));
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
        Assert.Equal(7, Py.Int(Task("live")["pr"]));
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
        Assert.Equal("done", Py.Str(t["state"]));
        Assert.Equal(8, Py.Int(t["pr"]));
        Assert.DoesNotContain(Gh.Calls, c => c.Count >= 2 && c[0] == "pr" && c[1] == "close");
    }

    [Fact]
    public void WokenSessionReplacesTheIdleOneItContinues()
    {
        // claude --resume --bg continues the conversation in a new session: the old one must not live beside it
        Add("live", new JsonObject { ["kind"] = "session" });
        Tick();
        var old = Sid("live", "worker");
        Claude.FinishTurn(old, state: "blocked");
        Claude.Sessions[old]["pid"] = 4242;
        Claude.Sessions["s9"] = new JsonObject
        {
            ["id"] = "s9",
            ["name"] = "worker: live",
            ["state"] = "working",
            ["sessionId"] = "uuid-s9",
            ["updatedAt"] = Ago(0),
            ["pid"] = 4343,
        };
        var t = Task("live");
        ((JsonArray)t["sessions"]!["worker"]!).Add(new JsonObject
        {
            ["id"] = "s9",
            ["name"] = "worker: live",
            ["started_at"] = Ago(0),
            ["session_id"] = null,
        });
        Store.SaveTask(t);
        Tick();
        Assert.Equal([old], Claude.Stopped);
        Assert.Equal("working", Py.Str(Claude.Sessions["s9"]["state"]));
        Tick();
        Assert.Equal([old], Claude.Stopped); // the stopped one is not touched again
    }

    [Fact]
    public void InteractiveOrdinaryTaskTellsTheWorkerToWait()
    {
        Add("ui", new JsonObject { ["complexity"] = "trivial", ["interactive"] = true });
        Tick();
        Assert.Equal("aiflow:worker", Py.Str(LastLaunched["agent"]));
        Assert.Contains("This task is interactive", Py.Str(LastLaunched["prompt"]));
    }

    [Fact]
    public void PlannerOfAnInteractiveTaskHoldsASlot()
    {
        SetConfig(new JsonObject { ["concurrency"] = 1 });
        Add("a", new JsonObject { ["interactive"] = true });
        Add("b", new JsonObject { ["interactive"] = true });
        Tick();
        Assert.Equal(["planner: a"], Claude.Launched.Select(x => Py.Str(x["name"])));
        Assert.Contains("interactive", Py.Str(Claude.Launched[0]["prompt"]));
    }

    [Fact]
    public void NewAttemptContinuesTheBranch()
    {
        Add("live", new JsonObject { ["kind"] = "session" });
        Tick();
        var prompt = Py.Str(LastLaunched["prompt"]);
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
        Assert.Equal("session", Py.Str(t["kind"]));
        Assert.Equal("in_progress", Py.Str(t["state"]));
        Assert.Equal("opus", Py.Str(t["worker_model"]));
        Assert.Contains(planner, Claude.Stopped);
        var run = LastLaunched;
        Assert.Equal("aiflow:session", Py.Str(run["agent"]));
        Assert.Equal("opus", Py.Str(run["model"]));
        Assert.Contains("npm run dev", Py.Str(run["prompt"]));
        Assert.Contains("session", Kinds(events));
    }

    [Fact]
    public void TheModelNamedToThePlannerGoesToTheSession()
    {
        Add("ui", new JsonObject { ["kind"] = "discuss" }); // intake of an older version: the model only in the text
        Tick();
        Assert.Contains("--model", Py.Str(LastLaunched["prompt"]));
        Reports.WriteReport(Project.Root, "ui", "planner", "session", summary: "живая правка", model: "opus", effort: "high");
        Claude.FinishTurn(Sid("ui", "planner"));
        Tick();
        var t = Task("ui");
        Assert.Equal("opus", Py.Str(t["worker_model"]));
        Assert.Equal("high", Py.Str(t["worker_effort"]));
        Assert.Equal("aiflow:session", Py.Str(LastLaunched["agent"]));
        Assert.Equal("opus", Py.Str(LastLaunched["model"]));
        var error = Assert.Throws<AiflowError>(() =>
            Reports.WriteReport(Project.Root, "ui", "planner", "session", effort: "huge"));
        Assert.Contains("effort", error.Message);
    }

    [Fact]
    public void PlannerMovesATaskToASession()
    {
        Add("ui");
        Tick();
        Report("ui", "planner", "session");
        Claude.FinishTurn(Sid("ui", "planner"));
        Tick();
        Assert.Equal("session", Py.Str(Task("ui")["kind"]));
        Assert.Equal("aiflow:session", Py.Str(LastLaunched["agent"]));
        Assert.Contains("--status session", Py.Str(Claude.Launched[0]["prompt"]));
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
    public void WokenSessionReopensTheTabTheUserHadOpen()
    {
        // This happened: an annotation woke the session, the old one was stopped, and the user's tab with
        // claude attach closed. Now the tab opens for the new session.
        Add("live", new JsonObject { ["kind"] = "session" });
        Tick();
        var old = WokenByAnAmendment("live", "worker", attached: true, "сдвинь иконку", "agentation");
        var sid = Sid("live", "worker");
        Assert.NotEqual(old, sid);
        Assert.Equal([old], Claude.Stopped);
        Assert.Equal([("live", sid)], Tabs);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WakeIsLoggedAsAQueueHandoffWhoeverWatched(bool attached)
    {
        Add("live", new JsonObject { ["kind"] = "session" });
        Tick();
        var old = WokenByAnAmendment("live", "worker", attached, "сдвинь иконку", "agentation");
        var sid = Sid("live", "worker");

        var line = Assert.Single(ServiceLog);
        Assert.StartsWith("attach open:", line, StringComparison.Ordinal);
        Assert.Contains("task=live", line, StringComparison.Ordinal);
        Assert.Contains($"sid={sid} ", line, StringComparison.Ordinal);
        Assert.Contains($"from={old} ", line, StringComparison.Ordinal);
        Assert.Contains("by=queue-handoff", line, StringComparison.Ordinal);
    }

    [Fact]
    public void WokenSessionOpensNoTabNobodyWatched()
    {
        Add("live", new JsonObject { ["kind"] = "session" });
        Tick();
        var old = WokenByAnAmendment("live", "worker", attached: false, "сдвинь иконку", "agentation");
        Assert.Equal([old], Claude.Stopped);
        Assert.Empty(Tabs);
    }

    [Fact]
    public void WokenOrdinaryTaskReopensTheTabThatWasOpen()
    {
        // this happened: the user answered the planner's questions with a file attached: the tab closed and did not open
        Add("plain");
        Tick();
        var old = WokenByAnAmendment("plain", "planner", attached: true, "и ещё README", "cli");
        var sid = Sid("plain", "planner");
        Assert.NotEqual(old, sid); // the session was woken
        Assert.Equal([("plain", sid)], Tabs);
        Assert.Equal(old, Py.Str(((JsonArray)Task("plain")["sessions"]!["planner"]!)[^1]!["continues"]));
    }

    [Fact]
    public void WokenOrdinaryTaskOpensNoTabNobodyWatched()
    {
        // this happened: a tab opened once was opened again at each wake, even after the user closed it
        Add("plain");
        Tick();
        var old = WokenByAnAmendment("plain", "planner", attached: false, "и ещё README", "cli");
        Assert.NotEqual(old, Sid("plain", "planner"));
        Assert.Empty(Tabs);
    }

    [Fact]
    public void WokenSessionRecordsTheLaunchWindowInItsNewEntry()
    {
        Add("plain");
        Tick();
        WokenByAnAmendment("plain", "planner", attached: false, "и ещё README", "cli");
        var planners = (JsonArray)((JsonObject)Task("plain")["sessions"]!)["planner"]!;
        Assert.Equal(2, planners.Count);
        Assert.Equal(400000, Py.Int(planners[1]!["window"]));
    }

    [Fact]
    public void WokenTaskWatchedInThePanelConsoleOpensNoExternalTab()
    {
        // this happened: the session was open in the panel console, and the wake opened it in an external terminal
        Add("plain");
        Tick();
        var old = WokenByAnAmendment("plain", "planner", attached: false, "и ещё README", "cli", panel: true);
        var sid = Sid("plain", "planner");
        Assert.NotEqual(old, sid);
        Assert.Empty(Tabs);
        var log = File.ReadAllText(Path.Combine(Store.Runs, "plain", "log.jsonl"));
        Assert.Contains("\"tab_in_panel\":\"" + sid + "\"", log.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    // the session ended its turn, claude --resume --bg forks it, and an amendment wakes it; the old sid. attached: an
    // external terminal shows it; panel: the panel console shows it
    private string WokenByAnAmendment(string tid, string role, bool attached, string text, string source, bool panel = false)
    {
        var old = Sid(tid, role);
        Claude.FinishTurn(old);
        Claude.Sessions[old]["pid"] = 4242;
        Claude.ForkOnResume = true;
        if (attached)
        {
            Claude.AttachedIds.Add(old);
        }

        if (panel)
        {
            Claude.PanelIds.Add(old);
        }

        Age(tid, 5, role);
        Amend(tid, text, source);
        Tick();
        return old;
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

/// <summary><c>BlockedSessionSaysWhy</c> of <c>test_dispatcher.py</c>: the last words of a session that waits.</summary>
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
        Env.Transcript($"{Py.Str(Claude.Sessions[sid]["sessionId"])}.jsonl", row.ToJsonString() + "\n", "p");
    }

    [Fact]
    public void EventTellsWhatTheBlockedSessionAsks()
    {
        var sid = Start();
        Claude.Sessions[sid]["state"] = "blocked";
        Claude.Sessions[sid]["waitingFor"] = "ответ";
        Says(sid, "Разрешите защищённый путь .claude/skills/x");
        var events = Tick();
        Assert.Contains("защищённый путь", string.Join(" ", events.Select(e => Py.Str(e["text"]))));
        Assert.Equal("сессия ждёт ответа: Разрешите защищённый путь .claude/skills/x", Py.Str(LiveRow()["needs"]));
    }

    private static (bool, List<string>) Asks(JsonObject row) =>
        (Py.Truthy(row["asks_paths"]), [.. (row["wants_paths"] as JsonArray ?? []).Select(x => Py.Str(x))]);

    private static string Text((bool Asks, List<string> Paths) a) => $"{a.Asks} [{string.Join(", ", a.Paths)}]";

    [Fact]
    public void BlockedReportWithAProtectedPathIsAPathRequest()
    {
        Start();
        Report("a", "planner", "blocked",
            summary: "protected path .github/workflows/ci.yml: the plan needs the memory sampler in ci.yml");
        Claude.FinishTurn(Sid("a", "planner"));
        Tick();
        var t = Task("a");
        Assert.Equal("needs_human", Py.Str(t["state"]));
        Assert.Equal("paths", Py.Str(((JsonArray)t["history"]!)[^1]!["code"]));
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
        Assert.Equal("needs_human", Py.Str(t["state"]));
        Assert.Contains("Claude Code", Py.Str(t["human_action"]));
        Assert.False(Py.Truthy(Row()["asks_paths"]));
    }

    private static List<string> Paths(JsonObject t) =>
        [.. (t["path_request"] as JsonArray ?? []).Select(x => Py.Str(x))];

    [Fact]
    public void PlanThatAsksForAProtectedPathShowsTheAllowButton()
    {
        var sid = Start();
        Says(sid, "До ревью нужно ещё одно действие от вас: разрешить задаче менять .github/. Разрешение может дать "
            + "только человек, иначе ревью заблокирует PR:\naiflow allow-path a .github/**");
        Gh.AddPr(7, "a");
        Report("a", "planner", "plan_ready", 7);
        Tick();
        var t = Task("a");
        Assert.Equal("plan_review", Py.Str(t["state"]));
        Assert.True(Py.Truthy(t["path_asked"]));
        Assert.Equal([".github/**"], Paths(t));
        Assert.Equal("True [.github/**]", Text(Asks(LiveRow())));
        // aiflow allow-path (→ dotnet-cli) queues this command while a pass runs
        Store.Command(new JsonObject { ["cmd"] = "allow_paths", ["id"] = "a", ["paths"] = new JsonArray(".github/**") });
        Tick();
        Assert.Equal("False []", Text(Asks(LiveRow())));
    }

    [Fact]
    public void PathRequestStaysUntilThePathIsAllowed()
    {
        // the answered wait goes, the request stays until the allow_paths command (the aiflow allow-path command →
        // dotnet-cli)
        var sid = Start();
        Claude.Sessions[sid]["state"] = "blocked";
        Claude.Sessions[sid]["waitingFor"] = "ответ";
        Says(sid, "Нужен защищённый путь `.claude/skills/x/SKILL.md`");
        Tick();
        Assert.Equal([".claude/skills/x/SKILL.md"], Paths(Task("a")));
        Assert.NotNull(Task("a")["waits"]);
        Assert.Equal("True [.claude/skills/x/SKILL.md]", Text(Asks(LiveRow())));
        Claude.Sessions[sid]["state"] = "working";
        Claude.Sessions[sid]["waitingFor"] = null;
        Says(sid, "Понял, жду");
        Transcripts.ForgetCaches();
        Tick();
        var t = Task("a");
        Assert.Null(t["waits"]);
        Assert.True(Py.Truthy(t["path_asked"]));
        Assert.Equal([".claude/skills/x/SKILL.md"], Paths(t));
        var row = LiveRow();
        Assert.Null(row["needs"]); // the session works: it does not wait for an answer
        Assert.True(Py.Truthy(row["asks_paths"])); // the button stays until the path is allowed
        Store.Command(new JsonObject { ["cmd"] = "allow_paths", ["id"] = "a", ["paths"] = new JsonArray(".claude/skills/x/SKILL.md") });
        Tick();
        t = Task("a");
        Assert.Empty(Paths(t));
        Assert.False(Py.Truthy(t["path_asked"]));
        Assert.Equal("False []", Text(Asks(LiveRow())));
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
}

/// <summary><c>Stats</c> of <c>test_dispatcher.py</c>: the reason code of the move to a human.</summary>
public sealed class StatsTests : ProjectCase
{
    [Fact]
    public void TheReasonCodeIsWrittenToTheHistory()
    {
        var d = NewDispatcher();
        var t = Add("a", new JsonObject { ["state"] = "in_review" });
        d.ToHuman(t, "ревьюер не вернул валидный JSON", "tool");
        Assert.Equal("tool", Py.Str(((JsonArray)t["history"]!)[^1]!["code"]));
        t = Add("b", new JsonObject { ["state"] = "in_progress" });
        d.ToHuman(t, "Blocked: src/x.ts is a protected path", "asks");
        Assert.Equal("paths", Py.Str(((JsonArray)t["history"]!)[^1]!["code"])); // the path matters more than who said it
        t = Add("c", new JsonObject { ["state"] = "in_progress" });
        d.ToHuman(t, "что-то ещё");
        Assert.Equal("other", Py.Str(((JsonArray)t["history"]!)[^1]!["code"]));
    }
}

/// <summary>
/// <c>TaskCrash</c> of <c>test_dispatcher.py</c>: an error in the aiflow code on one task does not stop the other
/// tasks of the project.
/// </summary>
public sealed class TaskCrashTests : ProjectCase
{
    private sealed class Crashing(Store store, IClaude claude, IGh gh, DispatchSpawners spawners, string tid)
        : Dispatcher(store, claude, gh, spawners)
    {
        protected override void Advance(JsonObject t)
        {
            if (Py.Str(t["id"]) == tid)
            {
                t["title"] = "изменено наполовину";
                throw new KeyNotFoundException("pr");
            }

            base.Advance(t);
        }
    }

    protected override Dispatcher NewDispatcher() => new Crashing(Store, Claude, Gh, Spawners, "a");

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

        Assert.Contains("задача a: ошибка в коде aiflow (KeyNotFoundException: pr)", error!.Message);
        Assert.NotNull(error.Events);
        Assert.Equal("planning", State("b")); // the schedule reached b
        Assert.Equal("как было", Py.Str(Task("a")["title"])); // the half-changed task did not reach the disk
        var log = File.ReadAllText(Path.Combine(Project.Root, ".aiflow", "a", "log.jsonl"));
        Assert.Single(log.Split('\n'), l => l.Contains("\"traceback\"", StringComparison.Ordinal)); // once a cause
        Assert.Contains("KeyNotFoundException", log);
    }
}

/// <summary>
/// <c>HungBackground</c> of <c>test_dispatcher.py</c>: the worker ended its turn and waits for a background command,
/// and the command hung: for claude agents the session is "busy".
/// </summary>
public sealed class HungBackgroundTests : ProjectCase
{
    private string Transcript(string sid) =>
        Path.Combine(Env.ClaudeDir, "projects", "p", $"{Py.Str(Claude.Sessions[sid]["sessionId"])}.jsonl");

    private string WorkerWaits(double minutes = 45, double outputAge = 45, bool finished = false)
    {
        ToDelegated("a");
        var sid = Sid("a", "worker");
        Assert.Equal("working", Py.Str(Claude.Sessions[sid]["state"]));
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

        var path = Env.Transcript($"{Py.Str(Claude.Sessions[sid]["sessionId"])}.jsonl",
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
        Assert.Equal("working", Py.Str(Claude.Sessions[sid]["state"])); // continued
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
        Assert.Equal(["bg1"], ((JsonArray)Task("a")["hung_jobs"]!).Select(x => Py.Str(x)));
        File.SetLastWriteTimeUtc(Transcript(Sid("a", "worker")), DateTime.UtcNow - TimeSpan.FromMinutes(45));
        Transcripts.ForgetCaches();
        Age("a", 45);
        Tick();
        Assert.Equal("needs_human", State("a"));
        Assert.Contains("фоновую команду", Py.Str(Task("a")["human_reason"]));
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
