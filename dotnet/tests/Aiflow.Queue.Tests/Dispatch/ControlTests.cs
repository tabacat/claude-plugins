using System.Globalization;
using System.Text.Json.Nodes;
using Aiflow.Queue.Dispatch;
using Aiflow.Tools;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>The reasons to pause the queue.</summary>
public sealed class PausesTests : ProjectCase
{
    private List<string> PauseNames() => [.. ((JsonObject)Store.Queue()["pauses"]!).Select(p => p.Key).Order(StringComparer.Ordinal)];

    [Fact]
    public void ReasonsDoNotOverwriteEachOther()
    {
        Store.Command(new JsonObject { ["cmd"] = "pause" });
        Tick();
        Add("a");
        Tick();
        Assert.Equal("new", State("a"));
        var q = Store.Queue();
        q["pauses"]!["rate_limit"] = new JsonObject { ["at"] = Ago(40), ["until"] = Ago(10), ["note"] = "" };
        Store.SaveQueue(q);
        var events = Tick();
        Assert.Equal(["manual"], PauseNames()); // the limit is over, the manual pause stays
        Assert.DoesNotContain("unpaused", Kinds(events));
        Assert.Equal("new", State("a"));
    }

    [Fact]
    public void QueueFileOfTheOldVersion()
    {
        AiflowJson.Write(Path.Combine(Project.Root, ".aiflow", "queue.json"), new JsonObject
        {
            ["paused"] = new JsonObject { ["reason"] = "manual", ["at"] = Ago(5), ["until"] = null },
            ["review_lock"] = "x",
        });
        var q = Store.Queue();
        Assert.Equal(["manual"], ((JsonObject)q["pauses"]!).Select(p => p.Key));
        Assert.Equal(["x"], ((JsonArray)q["review_locks"]!).Select(x => JsonRead.Str(x)));
        Assert.Equal("manual", JsonRead.Str(q["paused"]!["reason"]));
    }

    [Fact]
    public void PrimaryPauseForThePanel()
    {
        var q = Store.SyncQueue(new JsonObject
        {
            ["pauses"] = new JsonObject
            {
                ["rate_limit"] = new JsonObject { ["at"] = Ago(9), ["until"] = Ago(-20) },
                ["manual"] = new JsonObject { ["at"] = Ago(1), ["until"] = null },
            },
            ["review_locks"] = new JsonArray("a", "b"),
        });
        Assert.Equal("manual", JsonRead.Str(q["paused"]!["reason"]));
        Assert.Equal(["manual", "rate_limit"], ((JsonArray)q["paused"]!["reasons"]!).Select(x => JsonRead.Str(x)));
        Assert.Equal("a", JsonRead.Str(q["review_lock"]));
        Assert.Null(Store.SyncQueue(new JsonObject { ["pauses"] = new JsonObject() })["paused"]);
    }
}

/// <summary>The usage limit told by the error of the session.</summary>
public sealed class RateLimitTests : ProjectCase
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
        Transcripts.ForgetCaches();
    }

    // the turn ended with an error of the CLI: "failed" when its process died, "blocked" when the CLI told the error
    private void Fails(string sid, string error, string state = "failed")
    {
        Claude.Sessions[sid]["error"] = error;
        Claude.FinishTurn(sid, state);
    }

    private JsonObject Pauses() => (JsonObject)Store.Queue()["pauses"]!;

    [Theory]
    [InlineData("failed")]
    [InlineData("blocked")]
    public void SessionWithALimitErrorPausesTheQueue(string state)
    {
        Fails(Start(), "You've hit your usage limit. Resets at 5pm.", state);
        Tick();
        Assert.True(Pauses().ContainsKey("rate_limit"));
        Assert.Equal("planning", State("a"));
    }

    [Fact]
    public void ASessionThatStopsAtTheLimitDuringThePauseIsWokenAfterIt()
    {
        var first = Start();
        Add("b");
        Tick();
        Fails(first, "usage limit reached", "blocked");
        Tick();
        Assert.True(Pauses().ContainsKey("rate_limit"));
        var late = Sid("b", "planner");
        Fails(late, "usage limit reached", "blocked");
        Tick();
        Assert.Equal((late, "planner"), (JsonRead.Str(Task("b")["limit_stopped"]!["sid"]), JsonRead.Str(Task("b")["limit_stopped"]!["role"])));
        Assert.False(Task("b").ContainsKey("limit_hits")); // the pause is not of this session
        Assert.Empty(Claude.Resumed);

        var q = Store.Queue();
        q["pauses"]!["rate_limit"]!["until"] = Ago(1);
        Store.SaveQueue(q);
        Tick();
        Assert.Equal(new[] { first, late }.Order(), Claude.Resumed.Select(r => JsonRead.Str(r["sid"])).Order());
    }

    [Theory]
    [InlineData("You've hit your 5-hour limit · resets 8:20am (America/New_York)")]
    [InlineData("usage limit reached")]
    public void ASessionWokenAfterTheLimitDoesNotWaitForTheUser(string error)
    {
        // this happened: the pass that woke the sessions still had their state from before the wake and told the user
        // that they wait for an answer
        var sid = Start();
        Fails(sid, error, "blocked");
        var t = Task("a");
        t["limit_stopped"] = new JsonObject { ["sid"] = sid, ["role"] = "planner", ["at"] = Ago(120) };
        Store.SaveTask(t);

        var events = Tick();

        Assert.Single(Claude.Resumed);
        Assert.Contains("resumed", Kinds(events));
        Assert.DoesNotContain("needs_input", Kinds(events));
        Assert.False(Task("a").ContainsKey("waits"));
        Assert.Empty(Pauses()); // the old error is not a new stop either

        // a question asked after the wake is told at once
        Claude.Sessions[sid].Remove("error");
        Claude.Sessions[sid]["state"] = "blocked";
        Says(sid, "Which layout?");
        Assert.Contains("needs_input", Kinds(Tick()));
    }

    [Theory]
    [InlineData("grep -n \"429|Retry|RateLimit\" src/App", false)] // a permission for a command
    [InlineData("Add an API key? It only gives a higher rate limit.", true)] // a question to the user
    public void WordsOfAWaitingSessionAreNotALimit(string text, bool question)
    {
        // this happened: a planner that studied the API of a site asked a question, and the queue stood for 30 minutes
        var sid = Start();
        Claude.Sessions[sid]["state"] = "blocked";
        Claude.Sessions[sid]["waitingFor"] = text;
        if (question)
        {
            Claude.Sessions[sid]["question"] = text;
        }

        Assert.Contains("needs_input", Kinds(Tick()));
        Assert.Empty(Pauses());
    }

    [Fact]
    public void BlockedSessionWithAQuestionWaitsForTheUser()
    {
        // this happened: the planner reported its plan, its session became "blocked", and until the pass that read the
        // report "Waiting for you" showed a question
        var sid = Start();
        Assert.Null(Row(sessions: new JsonObject { [sid] = new JsonObject { ["state"] = "blocked" } })["needs"]);
        // no report, the session stands: the pass records its question, now the task waits for the user
        Claude.Sessions[sid]["state"] = "blocked";
        Says(sid, "Which of the two layouts do you want?");
        Assert.Contains("needs_input", Kinds(Tick()));
        Assert.Equal("Which of the two layouts do you want?", JsonRead.Str(Task("a")["waits"]!["text"]));
        Assert.Equal("сессия ждёт ответа: Which of the two layouts do you want?", JsonRead.Str(LiveRow()["needs"]));
    }

    [Fact]
    public void AnsweredQuestionIsForgottenWhenTheSessionGoesOn()
    {
        var sid = Start();
        Claude.Sessions[sid]["state"] = "blocked";
        Says(sid, "Which layout?");
        Tick();
        Assert.Equal("Which layout?", JsonRead.Str(Task("a")["waits"]!["text"]));
        Claude.Sessions[sid]["state"] = "working"; // the user answered, the session went on
        Tick();
        Assert.False(Task("a").ContainsKey("waits"));
        // it ended its next turn: the old question does not come back
        Assert.Null(Row(sessions: new JsonObject { [sid] = new JsonObject { ["state"] = "blocked" } })["needs"]);
    }

    [Fact]
    public void SessionThatReportedDoesNotWaitForAnAnswer()
    {
        // the planner asked a question, got the answer, wrote the plan and reported plan_ready before a pass saw it work:
        // its old question and the live waitingFor stay until the pass that applies the report. The card must not show
        // "waiting for your answer" in that window: the next pass shows "approve the plan"
        var sid = Start();
        Claude.Sessions[sid]["state"] = "blocked";
        Says(sid, "Which layout?");
        Tick();
        Assert.Equal("Which layout?", JsonRead.Str(Task("a")["waits"]!["text"]));
        var live = new JsonObject { [sid] = new JsonObject { ["state"] = "blocked", ["waitingFor"] = "ответ" } };
        Report("a", "planner", "plan_ready", 7, complexity: "complex");
        Assert.Null(Row(sessions: live)["needs"]);
        // a report of another role does not hide the planner's question
        Report("a", "worker", "ready_for_review", 7);
        Assert.Contains("ждёт ответа", JsonRead.Str(Row(sessions: live)["needs"]));
    }

    [Fact]
    public void BlockedSessionOfAFinishedTaskDoesNotWaitForTheUser()
    {
        var sid = Start();
        var live = new JsonObject { [sid] = new JsonObject { ["state"] = "blocked", ["waitingFor"] = "ответ" } };
        Assert.Contains("ждёт ответа", JsonRead.Str(Row(sessions: live)["needs"]));
        Patch("a", new JsonObject { ["state"] = "merged" });
        Assert.Null(Row(sessions: live)["needs"]);
    }

    [Fact]
    public void LastWordsOfAStoppedSessionAreNotALimit()
    {
        var sid = Start();
        Says(sid, "реализуем rate limit для API: too many requests, HTTP 429");
        Claude.FinishTurn(sid, "stopped");
        Tick();
        Assert.Empty(Pauses());
        Assert.Single(Claude.Resumed); // the usual auto-resume
    }

    [Fact]
    public void SameSessionCannotPauseForever()
    {
        // the error of a CLI can be the last lines of its output, with words of the task itself: after the pauses the
        // session is woken, fails again with the same words, and after LimitHitsMax times it is no longer a limit
        var sid = Start();
        for (var n = 0; n < Comments.LimitHitsMax; n++)
        {
            Fails(sid, "rate limit");
            Tick();
            var q = Store.Queue();
            Assert.True(((JsonObject)q["pauses"]!).ContainsKey("rate_limit"));
            q["pauses"] = new JsonObject();
            Store.SaveQueue(q);
            Tick();
            Assert.Equal(n + 1, Claude.Resumed.Count); // the pause is gone: the session was woken
        }

        Fails(sid, "rate limit");
        var t = Task("a");
        ((JsonArray)t["sessions"]!["planner"]!)[^1]!["resumed_at"] = Ago(5); // time passed after the last wake
        Store.SaveTask(t);
        Tick();
        Assert.Empty(Pauses());
        Assert.Equal(Comments.LimitHitsMax + 1, Claude.Resumed.Count); // the usual auto-resume
    }
}

/// <summary>
/// The five-hour limit, as Claude Code writes it in the session journal (an API error record with <c>rate_limit</c> and
/// status 429).
/// </summary>
public sealed class UsageLimitInTheJournalTests : ProjectCase
{
    private void Journal(string sessionId, IEnumerable<JsonObject> lines)
    {
        var dir = Path.Combine(Env.ClaudeDir, "projects", "p");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, $"{sessionId}.jsonl"), string.Concat(lines.Select(x => x.ToJsonString() + "\n")));
        Transcripts.ForgetCaches();
    }

    private static JsonObject LimitLine(string at, string text) => new()
    {
        ["type"] = "assistant",
        ["timestamp"] = at,
        ["isApiErrorMessage"] = true,
        ["error"] = "rate_limit",
        ["apiErrorStatus"] = 429,
        ["message"] = new JsonObject
        {
            ["model"] = "<synthetic>",
            ["role"] = "assistant",
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        },
    };

    private static JsonObject UserLine(string at) => new()
    {
        ["type"] = "user",
        ["timestamp"] = at,
        ["message"] = new JsonObject { ["role"] = "user", ["content"] = "go" },
    };

    private string Start(string tid = "a")
    {
        Add(tid);
        Tick();
        return Sid(tid, "planner");
    }

    private void StopOnLimit(string sid, double resetInMinutes = 120, string state = "done", double saidMinutesAgo = 1)
    {
        var at = DateTimeOffset.UtcNow - TimeSpan.FromMinutes(saidMinutesAgo);
        var reset = TimeZoneInfo.ConvertTime(at + TimeSpan.FromMinutes(resetInMinutes), TimeZoneInfo.Local);
        var hour = reset.ToString("h:mmtt", CultureInfo.InvariantCulture).ToLowerInvariant();
        Journal(JsonRead.Str(Claude.Sessions[sid]["sessionId"]),
        [
            UserLine(Time.Iso(at - TimeSpan.FromMinutes(5))),
            LimitLine(Time.Iso(at), $"You've hit your session limit · resets {hour}"),
        ]);
        Claude.FinishTurn(sid, state, minutesAgo: 5);
    }

    private JsonObject Pauses() => (JsonObject)Store.Queue()["pauses"]!;

    [Fact]
    public void QueueWaitsUntilTheResetAndThenEveryStoppedSessionContinues()
    {
        var (a, b) = (Start("a"), Start("b"));
        StopOnLimit(a, state: "done"); // ended its turn with the error
        StopOnLimit(b, state: "failed"); // or crashed
        var events = Tick();
        var q = Store.Queue();
        Assert.True(((JsonObject)q["pauses"]!).ContainsKey("rate_limit"));
        var until = Time.ParseIso(JsonRead.Str(q["pauses"]!["rate_limit"]!["until"]))!.Value;
        Assert.True(until > DateTimeOffset.UtcNow + TimeSpan.FromMinutes(110)); // until the reset, not for 30 minutes
        Assert.Contains("очередь на паузе до", string.Join(" ", events.Select(e => JsonRead.Str(e["text"]))));
        Assert.DoesNotContain("nudged", Kinds(events)); // not a turn without a report
        Assert.DoesNotContain("needs_human", Kinds(events));
        Assert.Empty(Claude.Resumed);
        foreach (var tid in new[] { "a", "b" })
        {
            Assert.Equal("planning", State(tid));
            Assert.True(Task(tid).ContainsKey("limit_stopped"));
        }

        var row = LiveRow();
        Assert.Contains("остановилась на лимите использования — продолжит сама в", JsonRead.Str(row["activity"]));
        Assert.Null(row["needs"]);
        Tick(); // nothing is woken during the pause
        Assert.Empty(Claude.Resumed);
        q["pauses"]!["rate_limit"]!["until"] = Ago(1); // the reset time passed
        Store.SaveQueue(q);
        events = Tick();
        Assert.False(Pauses().ContainsKey("rate_limit"));
        Assert.Equal(2, Claude.Resumed.Count);
        Assert.All(Claude.Resumed, r => Assert.Contains("лимит использования восстановился", JsonRead.Str(r["prompt"])));
        foreach (var tid in new[] { "a", "b" })
        {
            Assert.False(Task(tid).ContainsKey("limit_stopped"));
        }

        Assert.Contains("unpaused", Kinds(events));
    }

    [Fact]
    public void ManualResumeAlsoWakesTheStoppedSessions()
    {
        StopOnLimit(Start());
        Tick();
        Store.Command(new JsonObject { ["cmd"] = "resume" });
        Tick();
        Assert.Single(Claude.Resumed);
    }

    [Fact]
    public void ResumePassesTheWindow()
    {
        StopOnLimit(Start());
        Tick();
        Store.Command(new JsonObject { ["cmd"] = "resume" });
        Tick();
        Assert.Equal(400000, JsonRead.Int(Claude.Resumed[0]["window"]));
    }

    [Fact]
    public void BlockedSessionOnTheLimitIsNotAQuestion()
    {
        StopOnLimit(Start(), state: "blocked");
        var events = Tick();
        Assert.DoesNotContain("needs_input", Kinds(events));
        Assert.True(Pauses().ContainsKey("rate_limit"));
    }

    [Fact]
    public void LostConnectionToTheApiIsRetriedNotAsked()
    {
        var a = Start();

        void Stop(double minutesAgo)
        {
            var at = Time.Iso(DateTimeOffset.UtcNow - TimeSpan.FromMinutes(minutesAgo));
            var error = new JsonObject
            {
                ["type"] = "assistant",
                ["timestamp"] = at,
                ["isApiErrorMessage"] = true,
                ["error"] = "server_error",
                ["message"] = new JsonObject
                {
                    ["model"] = "<synthetic>",
                    ["role"] = "assistant",
                    ["content"] = new JsonArray(new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = "API Error: No response from API (waited 3m, then 10m on the retry).",
                    }),
                },
            };
            Journal(JsonRead.Str(Claude.Sessions[a]["sessionId"]), [UserLine(at), error]);
            Claude.FinishTurn(a, "blocked", minutesAgo: minutesAgo);
        }

        Stop(0.5);
        var events = Tick();
        Assert.DoesNotContain("needs_input", Kinds(events));
        Assert.Empty(Claude.Resumed); // the connection may not be back yet: wait a couple of minutes
        Stop(Aiflow.Queue.Dispatch.Dispatcher.ApiRetryWait + 1);
        Tick();
        Assert.Single(Claude.Resumed);
        Tick(); // the same error in the journal: not woken twice
        Assert.Single(Claude.Resumed);
        Assert.NotEqual("needs_human", State("a"));
    }

    [Fact]
    public void LimitThatAlreadyResetResumesAtOnce()
    {
        var a = Start();
        StopOnLimit(a, resetInMinutes: 60, saidMinutesAgo: 120); // the service was off: the reset passed already
        Claude.Sessions[a]["updatedAt"] = Ago(5);
        Tick();
        Tick();
        Assert.False(Pauses().ContainsKey("rate_limit"));
        Assert.Single(Claude.Resumed);
    }

    [Fact]
    public void LaterResetExtendsThePause()
    {
        var (a, b) = (Start("a"), Start("b"));
        StopOnLimit(a, resetInMinutes: 60);
        Tick();
        var first = Time.ParseIso(JsonRead.Str(Pauses()["rate_limit"]!["until"]))!.Value;
        StopOnLimit(b, resetInMinutes: 180);
        Tick();
        Assert.True(Time.ParseIso(JsonRead.Str(Pauses()["rate_limit"]!["until"]))!.Value > first + TimeSpan.FromMinutes(100));
    }
}

public sealed class DependenciesTests : ProjectCase
{
    [Fact]
    public void DependentWaitsForMerge()
    {
        Add("a");
        Add("b", new JsonObject { ["depends_on"] = new JsonArray("a") });
        Tick();
        Assert.Equal("new", State("b"));
        Patch("a", new JsonObject { ["state"] = "merged", ["cleaned"] = true });
        Tick();
        Assert.Equal("planning", State("b"));
    }

    [Fact]
    public void CancelledDependencyIsReported()
    {
        Add("a");
        Add("b", new JsonObject { ["depends_on"] = new JsonArray("a") });
        Patch("a", new JsonObject { ["state"] = "cancelled", ["cleaned"] = true });
        var events = Tick();
        Assert.Equal("needs_human", State("b"));
        Assert.Contains("needs_human", Kinds(events));
        Assert.Contains("a", JsonRead.Str(Task("b")["human_reason"]));
    }

    [Fact]
    public void OnlyOneTaskFixesTheBaseBranch()
    {
        // the dispatcher part: a fix task at work keeps a second one out (the refusal of enqueue is in the CLI)
        SetConfig(new JsonObject { ["base_fix"] = "ask" });
        Add("fix-ci", new JsonObject { ["base_fix"] = true });
        Gh.PushRun = new JsonObject
        {
            ["status"] = "completed",
            ["conclusion"] = "failure",
            ["url"] = "https://example.test/runs/7",
            ["headSha"] = "abc1234def5678",
            ["databaseId"] = 7,
        };
        Tick();
        Store.Command(new JsonObject { ["cmd"] = "fix_base" });
        var events = Tick();
        Assert.Contains("уже чинит задача fix-ci", string.Join(" ", Texts(events, "pause_kept")));
        Assert.Equal(["fix-ci"], Store.Tasks().Where(t => JsonRead.Truthy(t["base_fix"])).Select(t => JsonRead.Str(t["id"])));
    }
}

/// <summary>"Resume queue" does not lift a kept pause.</summary>
public sealed class PauseTheButtonCannotLiftTests : ProjectCase
{
    /// <summary>The base branch is missing on origin (or is there again), then a pass.</summary>
    private void NoBase(bool missing = true)
    {
        Dispatcher.SeeBase(Store.Root, "master", !missing, DateTimeOffset.UtcNow);
        Tick();
    }

    [Fact]
    public void PanelKnowsTheButtonIsUselessAndWhatToDo()
    {
        NoBase();
        var paused = (JsonObject)PanelState()["paused"]!;
        Assert.Equal(["base_missing"], ((JsonArray)paused["reasons"]!).Select(x => JsonRead.Str(x)));
        var kept = (JsonArray)paused["kept"]!;
        Assert.Equal(["base_missing"], kept.Select(k => JsonRead.Str(k!["reason"])));
        Assert.Contains("появится на origin", JsonRead.Str(kept[0]!["lifts"]));
    }

    [Fact]
    public void BranchOnOriginLiftsThePause()
    {
        NoBase();
        NoBase(missing: false);
        Assert.False(((JsonObject?)Store.Queue()["pauses"] ?? []).ContainsKey("base_missing"));
    }

    [Fact]
    public void ResumeSaysWhyTheQueueStillStands()
    {
        NoBase();
        Store.Command(new JsonObject { ["cmd"] = "resume" });
        var events = Tick();
        var kept = Assert.Single(events, e => JsonRead.Str(e["kind"]) == "pause_kept");
        Assert.Contains("эту паузу не снимает", JsonRead.Str(kept["text"]));
        Assert.Contains("нет базовой ветки", JsonRead.Str(kept["text"]));
        Assert.DoesNotContain("pause_kept", Kinds(Tick())); // one press, one message
        Assert.True(((JsonObject)Store.Queue()["pauses"]!).ContainsKey("base_missing"));
    }
}

/// <summary>The model named for a task.</summary>
public sealed class ModelsTests : ProjectCase
{
    private Dictionary<string, JsonObject> ByName() => Claude.Launched.ToDictionary(x => JsonRead.Str(x["name"]));

    [Fact]
    public void ModelNamedAtIntakeIsUsedForThePlanner()
    {
        Store.SaveTask(TaskIntake.NormalizeTask(new JsonObject
        {
            ["id"] = "a",
            ["text"] = "t",
            ["planner_model"] = "fable",
            ["planner_effort"] = "high",
        }));
        Add("b");
        Tick();
        var byName = ByName();
        Assert.Equal(("fable", "high"), (JsonRead.Str(byName["planner: a"]["model"]), JsonRead.Str(byName["planner: a"]["effort"])));
        Assert.Equal(("opus", "medium"), (JsonRead.Str(byName["planner: b"]["model"]), JsonRead.Str(byName["planner: b"]["effort"])));
    }

    [Fact]
    public void QuestionAndDiscussionUseTheNamedModelToo()
    {
        Store.SaveTask(TaskIntake.NormalizeTask(new JsonObject
        {
            ["id"] = "q",
            ["text"] = "где у нас экспорт?",
            ["kind"] = "ask",
            ["planner_model"] = "fable",
        }));
        Add("d", new JsonObject { ["kind"] = "discuss" });
        Tick();
        var byName = ByName();
        Assert.Equal("fable", JsonRead.Str(byName["planner: q"]["model"]));
        Assert.Equal("opus", JsonRead.Str(byName["planner: d"]["model"])); // discuss_model of the project
    }

    [Fact]
    public void BadValuesAreRejected()
    {
        var e = Assert.Throws<AiflowError>(() => TaskIntake.NormalizeTask(new JsonObject
        {
            ["id"] = "a",
            ["text"] = "t",
            ["planner_model"] = "fable; rm -rf",
        }));
        Assert.Contains("имя модели", e.Message);
        e = Assert.Throws<AiflowError>(() => TaskIntake.NormalizeTask(new JsonObject
        {
            ["id"] = "a",
            ["text"] = "t",
            ["worker_effort"] = "huge",
        }));
        Assert.Contains("effort", e.Message);
        Assert.Equal("claude-sonnet-5-5[1m]", Models.CheckModelField("worker_model", "claude-sonnet-5-5[1m]"));
    }
}

/// <summary>
/// A model cycle is one trip of the whole context to the server and back; the count shows where the task spends its
/// time.
/// </summary>
public sealed class ModelCyclesTests : ProjectCase
{
    private void Transcript(string sessionId, (string Id, string Model)[] replies, string? subagent = null)
    {
        var dir = Path.Combine(Env.ClaudeDir, "projects", "p");
        var path = subagent is null
            ? Path.Combine(dir, $"{sessionId}.jsonl")
            : Path.Combine(dir, sessionId, "subagents", $"{subagent}.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var lines = new List<string>();
        foreach (var (id, model) in replies)
        {
            var msg = new JsonObject
            {
                ["type"] = "assistant",
                ["message"] = new JsonObject
                {
                    ["id"] = id,
                    ["model"] = model,
                    ["usage"] = new JsonObject { ["input_tokens"] = 10, ["output_tokens"] = 5 },
                },
            }.ToJsonString();
            lines.AddRange([msg, msg]); // one reply is written once per block: still one cycle
        }

        File.WriteAllText(path, string.Join("\n", lines) + "\n");
        Transcripts.ForgetCaches();
    }

    private string FirstSession()
    {
        var t = Task("a");
        ((JsonArray)t["sessions"]!["planner"]!)[0]!["session_id"] = "uuid-first";
        Store.SaveTask(t);
        return "uuid-first";
    }

    private static JsonObject ReviewerRun(int round, int steps) => new()
    {
        ["session"] = "ses_1",
        ["round"] = round,
        ["pr"] = 1,
        ["model"] = "m/deepseek",
        ["steps"] = steps,
        ["input"] = 1,
        ["output"] = 1,
    };

    private static Dictionary<string, long> Cycles(JsonObject t) =>
        Usage.TaskCycles(t).ToDictionary(kv => kv.Key, kv => JsonRead.Int(kv.Value) ?? 0);

    [Fact]
    public void CyclesAreCountedBySessionSubagentsAndReviewer()
    {
        Add("a");
        Tick();
        var planner = FirstSession();
        Transcript(planner, [("m1", "claude-opus-5-5"), ("m2", "claude-opus-5-5"), ("m3", "claude-opus-5-5")]);
        Transcript(planner, [("s1", "claude-haiku-5-5"), ("s2", "claude-haiku-5-5")], subagent: "agent-1");
        AiflowJson.Write(Path.Combine(Project.Root, ".aiflow", "a", "reviewer.json"), new JsonObject
        {
            ["runs"] = new JsonArray(ReviewerRun(1, 40), ReviewerRun(2, 7)),
        });
        Tick();
        var t = Task("a");
        Assert.Equal((3L, 2L), (JsonRead.Int(t["usage"]![planner]!["cycles"]), JsonRead.Int(t["usage"]![planner]!["sub_cycles"])));
        Assert.Equal(new Dictionary<string, long> { ["planner"] = 3, ["reviewer"] = 47, ["subagents"] = 2 }, Cycles(t));
        var row = LiveRow();
        Assert.Equal(new Dictionary<string, long> { ["planner"] = 3, ["reviewer"] = 47, ["subagents"] = 2 },
            ((JsonObject)row["cycles"]!).ToDictionary(kv => kv.Key, kv => JsonRead.Int(kv.Value) ?? 0));
        // the "Cycles" column by model
        Assert.Equal(new Dictionary<string, long> { ["claude-opus-5-5"] = 3, ["claude-haiku-5-5"] = 2, ["m/deepseek"] = 47 },
            ((JsonObject)row["usage"]!).ToDictionary(kv => kv.Key, kv => JsonRead.Int(kv.Value!["cycles"]) ?? 0));
    }

    [Fact]
    public void ResumedSessionDoesNotCountTheCopiedHistoryAgain()
    {
        Add("a");
        Tick();
        var first = FirstSession();
        var t = Task("a");
        ((JsonArray)t["sessions"]!["planner"]!).Add(new JsonObject
        {
            ["id"] = "p2",
            ["name"] = "planner: a",
            ["started_at"] = Time.Iso(),
            ["session_id"] = "uuid-second",
        });
        Store.SaveTask(t);
        Transcript(first, [("m1", "claude-opus-5-5"), ("m2", "claude-opus-5-5")]);
        Transcript("uuid-second", [("m1", "claude-opus-5-5"), ("m2", "claude-opus-5-5"), ("m3", "claude-opus-5-5")]);
        Tick();
        Assert.Equal(new Dictionary<string, long> { ["planner"] = 3 }, Cycles(Task("a")));
    }
}

/// <summary>The end of a batch.</summary>
public sealed class BatchDoneTests : ProjectCase
{
    [Fact]
    public void BatchDoneIsAnnouncedOnce()
    {
        Add("a");
        Tick();
        Report("a", "planner", "done", summary: "сделано");
        Assert.Contains("batch_done", Kinds(Tick()));
        Assert.DoesNotContain("batch_done", Kinds(Tick()));
    }
}
