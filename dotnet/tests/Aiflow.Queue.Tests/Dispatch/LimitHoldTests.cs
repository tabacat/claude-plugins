using System.Globalization;
using System.Text.Json.Nodes;
using Aiflow.Core.CliTools;
using Aiflow.Queue.Dispatch;
using Aiflow.Tools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>
/// The turns that wait for the permission of the user (<see cref="LimitHolds"/>): each step of the queue that starts a
/// turn stays as it is over any number of passes, and starts one time after the permission.
/// </summary>
public sealed class LimitHoldTests : GoalCase
{
    private const string Question = "Синий или зелёный?";

    /// <summary>What a step leaves: the counters and flags that say "a turn was started" or "a failure happened".</summary>
    private static readonly string[] Counters =
    [
        "nudged", "auto_resumed", "bounced", "api_retries", "limit_hits", "hung_jobs", "ci_wake", "goal_question_wakes", "retry_requested",
        "retry_pending", "paths_to_tell", "plan_seen_at", "goal_round", "human_reason", "report_seen", "auto_review",
    ];

    // a hold that a test starts (the service writes the file)
    private void Hold(params string[] providers)
    {
        var holds = new JsonObject();
        foreach (var provider in providers)
        {
            holds[provider] = new JsonObject
            {
                ["at"] = Ago(1),
                ["windows"] = new JsonObject
                {
                    ["week"] = new JsonObject { ["used_percent"] = 85, ["threshold_percent"] = 80, ["resets_at"] = Ago(-600) },
                },
            };
        }

        AiflowJson.Write(LimitHolds.PathOf(), new JsonObject { ["holds"] = holds, ["allowed"] = new JsonObject() });
    }

    private static void Allow(string provider = "claude") => Assert.Equal(["week"], LimitHolds.Allow(provider, ["week"]));

    private int Turns => Claude.Resumed.Count + Claude.LaunchCalls + Spawned.Count + PlanChecks.Count;

    private (string?, string?) Held(string tid = "a") =>
        (JsonRead.AsString(Task(tid)["limit_hold"]?["provider"]), JsonRead.AsString(Task(tid)["limit_hold"]?["role"]));

    private string Snapshot(string tid)
    {
        var t = Task(tid);
        return JsonRead.Str(t["state"]) + " " + string.Join(' ', Counters.Select(k => $"{k}={(JsonRead.Truthy(t[k]) ? t[k]!.ToJsonString() : "-")}"));
    }

    /// <summary>
    /// The step is due: three passes start nothing and call nobody, then the permission gives exactly one turn.
    /// </summary>
    private void WaitsThenStartsOnce(string tid, string role, string provider = "claude")
    {
        Hold(provider);
        var turns = Turns;
        var stopped = Claude.Stopped.Count;
        var events = Tick();
        var first = Snapshot(tid);
        var at = JsonRead.AsString(Task(tid)["limit_hold"]?["at"]);
        events.AddRange(Tick());
        Age(tid, 90); // hours of waiting are no reason to call a human
        events.AddRange(Tick());

        Assert.Equal((provider, role), Held(tid));
        Assert.Equal(at, JsonRead.AsString(Task(tid)["limit_hold"]!["at"]));
        Assert.Equal((turns, stopped), (Turns, Claude.Stopped.Count));
        Assert.Equal(first, Snapshot(tid));
        Assert.DoesNotContain(events, e => JsonRead.Str(e["kind"]) is "needs_human" or "error" or "nudged" or "resumed" or "report_rejected"
            or "amend_delivered");

        Allow(provider);
        Tick();
        Assert.Equal(turns + 1, Turns);
        Assert.False(Task(tid).ContainsKey("limit_hold"));
        Tick();
        Assert.Equal(turns + 1, Turns);
        Assert.NotEqual("needs_human", State(tid));
    }

    private void Planning(string tid = "a")
    {
        Add(tid);
        Tick();
        Assert.Equal("planning", State(tid));
    }

    private void Journal(string sid, string error, int status, string text, double minutesAgo)
    {
        var at = Ago(minutesAgo);
        var lines = new JsonObject[]
        {
            new() { ["type"] = "user", ["timestamp"] = at, ["message"] = new JsonObject { ["role"] = "user", ["content"] = "go" } },
            new()
            {
                ["type"] = "assistant",
                ["timestamp"] = at,
                ["isApiErrorMessage"] = true,
                ["error"] = error,
                ["apiErrorStatus"] = status,
                ["message"] = new JsonObject
                {
                    ["model"] = "<synthetic>",
                    ["role"] = "assistant",
                    ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
                },
            },
        };
        Env.Transcript($"{JsonRead.Str(Claude.Sessions[sid]["sessionId"])}.jsonl", string.Concat(lines.Select(x => x.ToJsonString() + "\n")), "p");
        Transcripts.ForgetCaches();
        Claude.FinishTurn(sid, minutesAgo: minutesAgo);
    }

    // -- a new session

    [Theory]
    [InlineData("task", "planner")]
    [InlineData("goal", "planner")]
    [InlineData("ask", "planner")]
    [InlineData("discuss", "planner")]
    [InlineData("session", "worker")]
    public void Launch_from_the_queue_waits(string kind, string role)
    {
        Add("a", new JsonObject { ["kind"] = kind, ["title"] = "a", ["direct"] = kind == "session" });
        WaitsThenStartsOnce("a", role);
    }

    [Fact]
    public void Designer_of_a_new_task_waits()
    {
        SetConfig(new JsonObject { ["ui_preview"] = new JsonObject { ["command"] = "npm run storybook -- --port {port}", ["dir"] = "web" } });
        Add("a", new JsonObject { ["design"] = true });
        WaitsThenStartsOnce("a", "designer");
        Assert.Equal("designing", State("a"));
    }

    [Fact]
    public void Worker_of_an_approved_plan_waits_and_a_new_attempt_is_still_one()
    {
        ToPlanReview("a", 7);
        Gh.AddLabel(7, "plan-approved");
        Patch("a", new JsonObject { ["retry_pending"] = true });
        WaitsThenStartsOnce("a", "worker");
        Assert.Equal("in_progress", State("a"));
        Assert.False(Task("a").ContainsKey("retry_pending"));
    }

    [Fact]
    public void Delegated_task_waits_in_the_queue_with_the_notes_of_the_planner()
    {
        Planning();
        Report("a", "planner", "delegate", summary: "мелочь", details: "поправь README.md:3");
        Claude.FinishTurn(Sid("a", "planner"));

        WaitsThenStartsOnce("a", "worker");
        Assert.Contains("поправь README.md:3", JsonRead.Str(LastLaunched["prompt"]), StringComparison.Ordinal);
    }

    // -- a turn of the session

    [Fact]
    public void Reminder_about_the_report_waits()
    {
        Planning();
        Claude.FinishTurn(Sid("a", "planner"), minutesAgo: 5);
        WaitsThenStartsOnce("a", "planner");
        Assert.Contains("without a final report", LastResumed, StringComparison.Ordinal);
    }

    [Fact]
    public void Resume_of_a_lost_session_waits()
    {
        ToDelegated("a");
        Claude.FinishTurn(Sid("a", "worker"), "failed");
        WaitsThenStartsOnce("a", "worker");
    }

    [Fact]
    public void New_designer_instead_of_a_lost_one_waits_with_the_session_as_it_is()
    {
        SetConfig(new JsonObject { ["ui_preview"] = new JsonObject { ["command"] = "npm run storybook -- --port {port}", ["dir"] = "web" }, ["auto_resume"] = 0 });
        Add("a", new JsonObject { ["design"] = true });
        Tick();
        var lost = Sid("a", "designer");
        Claude.FinishTurn(lost, "failed");
        WaitsThenStartsOnce("a", "designer");
        Assert.Equal("designing", State("a"));
        Assert.NotEqual(lost, Sid("a", "designer"));
    }

    /// <summary>No turn is due when the attempts are used up: the permission could not help, only the user can.</summary>
    [Theory]
    [InlineData("nudged")]
    [InlineData("auto_resumed")]
    [InlineData("bounced")]
    public void Task_without_attempts_left_calls_the_user_and_does_not_wait_for_the_permission(string counter)
    {
        Planning();
        Patch("a", new JsonObject { [counter] = new JsonObject { ["planner"] = 2 } });
        if (counter == "bounced")
        {
            Gh.AddPr(7, "a", branch: "ai/other");
            Report("a", "planner", "plan_ready", 7);
        }

        Claude.FinishTurn(Sid("a", "planner"), counter == "auto_resumed" ? "failed" : "done", minutesAgo: 5);
        Hold("claude");
        var turns = Turns;
        Tick();
        Assert.Equal(("needs_human", turns), (State("a"), Turns));
        Assert.Null(Held().Item1);
    }

    /// <summary>The chat was moved to another model in the panel; the entry of the task keeps the one of the launch.</summary>
    [Theory]
    [InlineData("opencode-go/glm", null, "session", false)] // to the default of opencode, no key of opencode Go
    [InlineData("opencode-go/glm", "acme/large", "session", false)]
    [InlineData("acme/large", "opencode-go/glm", "session", true)]
    [InlineData("opencode-go/glm", null, "project", true)] // not a choice of the user: the wake gives the model of the entry
    [InlineData("sonnet", "opencode-go/glm", "project", true)] // opencode does not take a name of Claude Code
    public void Session_moved_to_another_model_waits_for_the_subscription_of_that_model(string entry, string? record, string source, bool held)
    {
        var opencode = new FakeAgentCli(CliCatalog.Opencode, Store.Root) { RunTurns = false };
        Dispatcher Queue() => new(Store, new SessionClis([Claude, opencode.Cli]), Gh, Spawners);
        SetConfig(new JsonObject { ["planner_tool"] = "opencode" });
        Add("a");
        Queue().Tick();
        var sid = Sid("a", "planner");
        opencode.Finish(sid);
        HostedSessions.Update(sid, r =>
        {
            r["model"] = record;
            r["model_source"] = source;
            r["turn_at"] = Ago(35);
            r["ended_at"] = Ago(30);
        });
        var t = Task("a");
        t["state_at"] = Ago(30);
        ((JsonArray)t["sessions"]!["planner"]!)[^1]!["model"] = entry;
        Store.SaveTask(t);

        Hold("opencode");
        Queue().Tick();
        Assert.Equal(held ? "opencode" : null, Held().Item1);
        Assert.Equal(held ? 0 : 1, JsonRead.Int(Task("a")["nudged"]?["planner"]) ?? 0);
    }

    [Fact]
    public void Launch_and_wake_of_codex_wait_while_a_task_on_claude_goes_on()
    {
        var codex = new FakeCodex(Store.Root) { RunTurns = false };
        List<JsonObject> Pass() => new Dispatcher(Store, new SessionClis([Claude, codex.Cli]), Gh, Spawners).Tick();
        Planning("b"); // on Claude
        Claude.FinishTurn(Sid("b", "planner"), minutesAgo: 5);
        SetConfig(new JsonObject { ["planner_tool"] = "codex" });
        Add("a");

        Hold("codex");
        Pass();
        Pass();
        Assert.Equal(("codex", "planner"), Held("a"));
        Assert.Empty(codex.Turns);
        Assert.Single(Claude.Resumed); // the reminder of "b"
        Assert.Null(Held("b").Item1);

        Allow("codex");
        Pass();
        Pass();
        Assert.Equal("planning", State("a"));
        Assert.Single(codex.Turns);

        var sid = Sid("a", "planner");
        codex.Finish(sid);
        HostedSessions.Update(sid, r =>
        {
            r["turn_at"] = Ago(35);
            r["ended_at"] = Ago(30);
        });
        Patch("a", new JsonObject { ["state_at"] = Ago(30) });
        Hold("codex");
        Pass();
        Pass();
        Assert.Equal(("codex", "planner"), Held("a"));
        Assert.Single(codex.Turns);

        Allow("codex");
        Pass();
        Assert.Equal(2, codex.Turns.Count);
        Assert.Null(Held("a").Item1);
    }

    [Fact]
    public void Wake_after_an_api_failure_waits()
    {
        Planning();
        Journal(Sid("a", "planner"), "server_error", 500, "API Error: No response from API (waited 3m, then 10m on the retry).", 10);
        WaitsThenStartsOnce("a", "planner");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Wake_after_the_pause_of_an_exhausted_limit_waits_without_a_new_pause(bool journal)
    {
        Planning();
        var sid = Sid("a", "planner");
        if (journal)
        {
            var reset = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow.AddHours(1), TimeZoneInfo.Local).ToString("h:mmtt", CultureInfo.InvariantCulture);
            Journal(sid, "rate_limit", 429, $"You've hit your session limit · resets {reset.ToLowerInvariant()}", 5);
        }
        else
        {
            Claude.Sessions[sid]["state"] = "failed";
            Claude.Sessions[sid]["error"] = "rate limit";
        }

        Tick();
        Assert.True(((JsonObject)Store.Queue()["pauses"]!).ContainsKey("rate_limit"));
        var q = Store.Queue();
        q["pauses"] = new JsonObject(); // the pause is over
        Store.SaveQueue(q);
        if (journal)
        {
            Journal(sid, "rate_limit", 429, "You've hit your session limit", 5); // the reset time cannot be read any more
        }

        Add("other", new JsonObject { ["state"] = "answered" });
        Hold("claude");
        Tick();
        Assert.Empty((JsonObject)Store.Queue()["pauses"]!); // the same stop does not pause the queue of the others again
        WaitsThenStartsOnce("a", "planner");
    }

    [Fact]
    public void Message_about_allowed_paths_waits()
    {
        Planning();
        Claude.Sessions[Sid("a", "planner")]["state"] = "blocked";
        Claude.Sessions[Sid("a", "planner")]["waitingFor"] = "ответ";
        Tick();
        Store.Command(new JsonObject { ["cmd"] = "paths_allowed", ["id"] = "a", ["paths"] = new JsonArray(".github/x.yml") });
        WaitsThenStartsOnce("a", "planner");
        Assert.Contains(".github/x.yml", LastResumed, StringComparison.Ordinal);
    }

    [Fact]
    public void Session_with_a_hung_command_is_stopped_only_when_it_can_go_on()
    {
        ToDelegated("a");
        var sid = Sid("a", "worker");
        var output = Path.Combine(Env.Dir, "bg1.output");
        File.WriteAllText(output, string.Empty);
        JsonObject Row(string type, JsonObject content) =>
            new() { ["type"] = type, ["message"] = new JsonObject { ["content"] = new JsonArray(content) } };
        var path = Env.Transcript($"{JsonRead.Str(Claude.Sessions[sid]["sessionId"])}.jsonl", string.Join('\n',
            Row("assistant", new JsonObject
            {
                ["type"] = "tool_use",
                ["id"] = "toolu_1",
                ["name"] = "Bash",
                ["input"] = new JsonObject { ["command"] = "bash tools/check.sh" },
            }).ToJsonString(),
            Row("user", new JsonObject
            {
                ["type"] = "tool_result",
                ["tool_use_id"] = "toolu_1",
                ["content"] = $"Command was moved to the background (ID: bg1). Output is being written to: {output}. You will be notified when it completes.",
            }).ToJsonString()) + "\n", "p");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-45));
        File.SetLastWriteTimeUtc(output, DateTime.UtcNow.AddMinutes(-45));
        Transcripts.ForgetCaches();
        Age("a", 45);

        WaitsThenStartsOnce("a", "worker");
        Assert.Contains("bg1", LastResumed, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejected_report_stays_unread()
    {
        Planning();
        Gh.AddPr(7, "a", branch: "ai/other");
        Report("a", "planner", "plan_ready", 7);
        Claude.FinishTurn(Sid("a", "planner"));
        WaitsThenStartsOnce("a", "planner");
        Assert.Contains("ai/other", LastResumed, StringComparison.Ordinal);
    }

    [Fact]
    public void Refusal_of_work_before_the_merge_of_a_dependency_waits()
    {
        Add("dep", new JsonObject { ["state"] = "in_review", ["pr"] = 1, ["hold"] = true });
        Gh.AddPr(1, "dep");
        Add("a", new JsonObject { ["depends_on"] = new JsonArray("dep") });
        Tick();
        Report("a", "planner", "self_execute");
        Claude.FinishTurn(Sid("a", "planner"));
        WaitsThenStartsOnce("a", "planner");
        Assert.Contains("was refused", LastResumed, StringComparison.Ordinal);
    }

    [Fact]
    public void Refusal_of_the_design_stage_waits()
    {
        Planning();
        Report("a", "planner", "design", details: "found");
        Claude.FinishTurn(Sid("a", "planner"));
        WaitsThenStartsOnce("a", "planner");
        Assert.Contains("ui_preview", LastResumed, StringComparison.Ordinal);
    }

    [Fact]
    public void Amendment_of_a_finished_turn_waits_and_arrives_with_its_text()
    {
        ToPlanReview("a", 7);
        Store.Command(new JsonObject { ["cmd"] = "amend", ["id"] = "a", ["text"] = "и ещё README" });
        WaitsThenStartsOnce("a", "planner");
        Assert.Contains("и ещё README", LastResumed, StringComparison.Ordinal);
        Assert.Single(Claude.Resumed, r => JsonRead.Str(r["prompt"]).Contains("и ещё README", StringComparison.Ordinal));
    }

    [Fact]
    public void Amendment_to_an_approved_pr_stops_its_merge_at_once()
    {
        ToReady("a", 1);
        Tick();
        Approve("a", 1);
        Claude.FinishTurn(WorkerSid("a"));
        Tick();
        Assert.Equal("sha1", JsonRead.Str(Task("a")["approved_sha"]));
        Store.Command(new JsonObject { ["cmd"] = "amend", ["id"] = "a", ["text"] = "поменяй цвет" });

        WaitsThenStartsOnce("a", "worker");

        // else the PR merges without the amendment while it waits; one time, not in each pass
        Assert.Single(Gh.Calls, c => c.SequenceEqual(["pr", "merge", "1", "--disable-auto"]));
        Assert.Contains("поменяй цвет", LastResumed, StringComparison.Ordinal);
        Assert.Equal("in_progress", State("a"));
    }

    [Fact]
    public void Amendment_goes_into_the_turn_that_runs()
    {
        Planning();
        Hold("claude");
        Store.Command(new JsonObject { ["cmd"] = "amend", ["id"] = "a", ["text"] = "и ещё README" });
        Tick();
        var inbox = Path.Combine(AiflowPaths.InboxDirs().Inbox, $"{Conversation("a", "planner")}.json");
        Assert.Contains("и ещё README", File.ReadAllText(inbox), StringComparison.Ordinal);
        Assert.Null(Held().Item1);
    }

    [Fact]
    public void Comments_in_the_pr_of_a_plan_wait()
    {
        ToPlanReview("a", 7);
        ((JsonArray)Gh.Prs[7]["comments"]!).Add(new JsonObject
        {
            ["body"] = "добавь шаг про доки",
            ["createdAt"] = Ago(-1),
            ["author"] = new JsonObject { ["login"] = "owner" },
            ["authorAssociation"] = "OWNER",
        });
        WaitsThenStartsOnce("a", "planner");
        Assert.Contains("добавь шаг про доки", LastResumed, StringComparison.Ordinal);
    }

    // -- a goal

    [Fact]
    public void Result_of_a_round_waits_and_the_hold_is_no_stop_of_the_goal()
    {
        Add("g", new JsonObject { ["kind"] = "goal", ["title"] = "g" });
        Tick();
        Add("a", new JsonObject { ["title"] = "a", ["goal"] = "g", ["goal_round"] = 1, ["state"] = "needs_human", ["human_reason"] = "нет доступа" });
        Report("g", "planner", "round", summary: "каркас");
        Claude.FinishTurn(Sid("g", "planner"));
        Tick();
        // the report and the result of the round came in one pass: the wake is the next step
        Patch("g", new JsonObject { ["state"] = "goal_waiting" });
        Claude.FinishTurn(Sid("g", "planner"));

        WaitsThenStartsOnce("g", "planner");
        Assert.Equal("goal_working", State("g"));
        Assert.Contains("нет доступа", LastResumed, StringComparison.Ordinal);
    }

    [Fact]
    public void Round_without_tasks_and_a_question_of_the_goal_wait()
    {
        Add("g", new JsonObject { ["kind"] = "goal", ["title"] = "g" });
        Tick();
        Report("g", "planner", "round");
        Claude.FinishTurn(Sid("g", "planner"));
        WaitsThenStartsOnce("g", "planner");

        var session = Claude.Sessions[Sid("g", "planner")];
        (session["state"], session["question"], session["waitingFor"]) = ("blocked", Question, Question);
        Age("g", 5);
        WaitsThenStartsOnce("g", "planner");
        Assert.Contains("Nobody will answer the question", LastResumed, StringComparison.Ordinal);
    }

    [Fact]
    public void Questions_in_the_plan_of_a_goal_task_wait()
    {
        Add("g", new JsonObject { ["kind"] = "goal", ["title"] = "g", ["state"] = "goal_waiting", ["goal_round"] = 1 });
        Add("a", new JsonObject { ["goal"] = "g", ["goal_round"] = 1 });
        Tick();
        Gh.AddPr(7, "a", body: FakeGh.Plan + "\n## Open questions\n- Postgres или SQLite?\n");
        Report("a", "planner", "plan_ready", 7, complexity: "complex");
        Claude.FinishTurn(Sid("a", "planner"));
        Tick();
        Assert.Equal("plan_review", State("a"));
        WaitsThenStartsOnce("a", "planner");
        Assert.Contains("Postgres или SQLite?", LastResumed, StringComparison.Ordinal);
    }

    [Fact]
    public void Stop_that_the_goal_session_decides_waits_with_it_and_the_user_is_not_called()
    {
        Round("a", "b");
        Hold("claude"); // before the stop: the goal session gets it in the same pass
        Stop("a", "ci", "не выходит");
        WaitsThenStartsOnce("g", "planner");
        Assert.Contains("- a (a) — stopped: не выходит", LastResumed, StringComparison.Ordinal);
        Assert.True(Task("a").ContainsKey("goal_stop"));
    }

    [Fact]
    public void Retry_of_a_goal_task_by_the_queue_waits_and_is_counted_once()
    {
        Round("a", "b");
        Stop("a", "session");
        RetryTimeCame("a");
        Hold("claude");
        var turns = Turns;
        Tick();
        Tick();
        Assert.Equal(("needs_human", ("claude", "planner"), turns), (State("a"), Held(), Turns));
        Allow();
        Tick();
        Tick();
        Assert.Equal(("planning", turns + 1, 1), (State("a"), Turns, JsonRead.Int(Task("a")["goal_retries"])));
    }

    [Fact]
    public void Answer_about_a_protected_path_waits()
    {
        Round("a", "b");
        Says("a", "protected path .github/workflows/ci.yml: нужен раннер");
        Claude.Sessions[Sid("a", "planner")]["state"] = "blocked";
        WaitsThenStartsOnce("a", "planner");
        Assert.Contains(".github/workflows/ci.yml", LastResumed, StringComparison.Ordinal);
    }

    // -- the check of the plan

    [Fact]
    public void Plan_check_waits_for_its_reviewer_and_the_findings_for_the_planner()
    {
        SetConfig(new JsonObject { ["plan_check"] = "advisory", ["reviewer_tool"] = "opencode", ["reviewer_model"] = "opencode-go/glm" });
        Planning();
        Gh.AddPr(7, "a");
        Report("a", "planner", "plan_ready", 7, complexity: "complex");
        Claude.FinishTurn(Sid("a", "planner"));
        Hold("opencode");
        Tick(); // the report; the check is the next step
        WaitsThenStartsOnce("a", "reviewer", "opencode");
        Assert.Equal("reviewing", JsonRead.Str(Task("a")["plan_check"]!["phase"]));

        AiflowJson.Write(Store.PlanReviewPath("a"), new JsonObject
        {
            ["at"] = Ago(0),
            ["pr"] = 7,
            ["status"] = "findings",
            ["findings"] = new JsonArray(new JsonObject { ["severity"] = "blocking", ["section"] = "Files", ["text"] = "функции parse_x нет" }),
        });
        Hold("claude");
        Tick();
        Assert.Equal(("reviewing", null), (JsonRead.Str(Task("a")["plan_check"]!["phase"]), Task("a")["plan_check"]!["asked_at"]));
        WaitsThenStartsOnce("a", "planner");
        Assert.Contains("функции parse_x нет", LastResumed, StringComparison.Ordinal);
        Assert.Equal("answering", JsonRead.Str(Task("a")["plan_check"]!["phase"]));
    }

    // -- the review

    private void ReadyForAutoReview(string tid = "a", int pr = 1)
    {
        SetConfig(new JsonObject { ["reviewer_tool"] = "opencode", ["reviewer_model"] = "opencode-go/glm" });
        ToReady(tid, pr, files: [$"{tid}.py"]);
        var t = Task(tid);
        LastWorker(t)["cwd"] = Env.Dir;
        Store.SaveTask(t);
        Gh.BehindBy = 0;
    }

    [Fact]
    public void Review_waits_when_the_subscription_of_the_reviewer_is_held()
    {
        ReadyForAutoReview();
        WaitsThenStartsOnce("a", "reviewer", "opencode");
        Assert.Single(Spawned);
        Assert.Equal("in_review", State("a"));
    }

    [Fact]
    public void Review_on_codex_waits_while_the_planner_on_claude_starts()
    {
        ReadyForAutoReview();
        SetConfig(new JsonObject { ["reviewer_tool"] = "codex", ["reviewer_model"] = "gpt" });
        Hold("codex");
        Add("b");
        Tick();
        Assert.Equal(("planning", null), (State("b"), Held("b").Item1));

        WaitsThenStartsOnce("a", "reviewer", "codex");
        Assert.Single(Spawned);
    }

    [Fact]
    public void Worker_that_must_merge_the_base_before_the_review_waits()
    {
        ReadyForAutoReview();
        Gh.BehindBy = 2;
        WaitsThenStartsOnce("a", "worker");
        Assert.Equal("in_review", State("a"));
    }

    [Fact]
    public void Findings_of_an_own_round_wait_for_the_worker()
    {
        ReadyForAutoReview();
        Hold("claude");
        Tick(); // the reviewer runs on another subscription: the round starts
        Assert.Single(Spawned);
        WriteReview("a", new JsonObject { ["at"] = Ago(-0.05), ["pr"] = 1, ["status"] = "changes_requested" });
        WaitsThenStartsOnce("a", "worker");
        Assert.Contains("changes_requested", LastResumed, StringComparison.Ordinal);
    }

    [Fact]
    public void Lost_round_waits_for_the_worker()
    {
        ReadyForAutoReview();
        SpawnPid = 0x7FFFFFF0; // no such process
        Tick();
        var info = (JsonObject)Task("a")["auto_review"]!.DeepClone();
        info["at"] = Ago(3);
        Patch("a", new JsonObject { ["auto_review"] = info });
        WaitsThenStartsOnce("a", "worker");
    }

    [Fact]
    public void Result_stays_when_the_session_cannot_go_on_and_a_new_worker_is_held()
    {
        ReadyForAutoReview();
        Tick();
        SetConfig(new JsonObject { ["worker_tool"] = "opencode", ["worker_model"] = "opencode-go/glm" });
        WriteReview("a", new JsonObject { ["at"] = Ago(-0.05), ["pr"] = 1, ["status"] = "changes_requested" });
        Claude.FailResume = true;
        Hold("opencode");
        Tick();
        Tick();
        Assert.Equal("in_review", State("a"));
        Assert.True(Task("a").ContainsKey("auto_review"));
        Assert.Equal(("opencode", "worker"), Held());
    }

    [Fact]
    public void Red_ci_of_an_approved_pr_waits_and_the_long_wait_calls_nobody()
    {
        ToReady("a", 1);
        Tick();
        Approve("a", 1);
        Claude.FinishTurn(WorkerSid("a"));
        Gh.Prs[1]["statusCheckRollup"] = new JsonArray(new JsonObject { ["name"] = "build", ["conclusion"] = "FAILURE" });
        Hold("claude");
        Tick();
        Patch("a", new JsonObject { ["approved_at"] = Ago(500) });
        WaitsThenStartsOnce("a", "worker");
        Assert.Contains("CI checks failed", LastResumed, StringComparison.Ordinal);
    }

    [Fact]
    public void Approved_pr_is_merged_and_a_closed_one_is_seen_during_the_hold()
    {
        ToReady("a", 1);
        ToReady("b", 2);
        SetConfig(new JsonObject { ["review_concurrency"] = 2 });
        Tick();
        Approve("a", 1);
        foreach (var tid in new[] { "a", "b" })
        {
            Claude.FinishTurn(WorkerSid(tid));
        }

        Hold("claude");
        var turns = Turns;
        Tick();
        Assert.True(JsonRead.Truthy(Task("a")["awaiting_merge"]));
        Gh.Prs[1]["state"] = "MERGED";
        Gh.Prs[2]["state"] = "CLOSED";
        Tick();
        Assert.Equal(("merged", "cancelled"), (State("a"), State("b")));
        Assert.Equal(turns, Turns);
    }

    [Fact]
    public void Round_whose_approval_still_stands_starts_for_the_merge()
    {
        ReadyForAutoReview();
        WriteApproval("a", "sha1");
        Hold("opencode");
        Tick();
        Assert.Single(Spawned);
    }

    [Fact]
    public void Round_that_ended_at_the_hold_goes_back_to_the_queue_and_wakes_nobody()
    {
        ReadyForAutoReview();
        Tick();
        Hold("opencode");
        WriteReview("a", new JsonObject
        {
            ["at"] = Ago(-0.05),
            ["pr"] = 1,
            ["status"] = "paused",
            ["reasons"] = new JsonArray("limit_approval"),
        });
        Report("a", "worker", "paused", 1, summary: "лимит");
        var turns = Turns;
        Tick();
        Tick();
        Assert.Equal(("ready", turns), (State("a"), Turns));
        Assert.Empty(ReviewLocks);
        Assert.Contains("разрешения", JsonRead.Str(((JsonArray)Task("a")["history"]!)[^1]!["note"]), StringComparison.Ordinal);
        Allow("opencode");
        Tick();
        Assert.Equal("in_review", State("a"));
    }

    // -- the retry of the user

    [Fact]
    public void Retry_waits_and_the_answer_of_the_user_in_the_chat_replaces_it()
    {
        ToDelegated("a");
        Report("a", "worker", "blocked", summary: "нет доступа");
        Claude.FinishTurn(Sid("a", "worker"));
        Tick();
        Assert.Equal("needs_human", State("a"));
        Hold("claude");
        Store.Command(new JsonObject { ["cmd"] = "retry", ["id"] = "a" });
        var turns = Turns;
        Tick();
        Tick();
        Assert.Equal(("needs_human", ("claude", "worker"), turns), (State("a"), Held(), Turns));
        Assert.True(JsonRead.Truthy(Task("a")["retry_requested"]));

        Claude.Sessions[Sid("a", "worker")]["state"] = "working"; // the user wrote in the chat: that is not held
        Tick();
        Assert.Equal("in_progress", State("a"));
        Assert.False(JsonRead.Truthy(Task("a")["retry_requested"]));
        Assert.Null(Held().Item1);
        Assert.Equal(turns, Turns);
    }

    [Fact]
    public void Retry_starts_after_the_permission()
    {
        ToDelegated("a");
        Report("a", "worker", "blocked", summary: "нет доступа");
        Claude.FinishTurn(Sid("a", "worker"));
        Tick();
        Hold("claude");
        Store.Command(new JsonObject { ["cmd"] = "retry", ["id"] = "a" });
        Tick();
        var turns = Turns;
        Allow();
        Tick();
        Assert.Equal(("in_progress", turns + 1), (State("a"), Turns));
    }

    // -- the others

    [Fact]
    public void Task_on_another_subscription_goes_on_also_after_a_step_on_the_held_one()
    {
        SetConfig(new JsonObject { ["planner_tool"] = "claude", ["worker_tool"] = "opencode", ["worker_model"] = "opencode-go/glm" });
        ToPlanReview("a", 7);
        Gh.AddLabel(7, "plan-approved");
        Add("b");
        Hold("claude");
        Tick();
        // the worker of "a" is asked of opencode (this project has none installed), the planner of "b" waits
        Assert.Contains(Texts(Tick().Concat(Events("a")), "error"), x => x.Contains("не удалось запустить worker", StringComparison.Ordinal));
        Assert.Null(Held("a").Item1);
        Assert.Equal(("claude", "planner"), Held("b"));
    }

    private List<JsonObject> Events(string tid) =>
        [.. File.ReadAllLines(Path.Combine(Store.Runs, "events.jsonl")).Select(x => (JsonObject)AiflowJson.Parse(x)!)
            .Where(e => JsonRead.Str(e["task"]) == tid || JsonRead.Str(e["id"]) == tid)];

    [Fact]
    public void Held_task_takes_no_slot_of_the_work_and_of_the_review()
    {
        SetConfig(new JsonObject { ["concurrency"] = 1, ["review_concurrency"] = 1, ["reviewer_tool"] = "claude" });
        Planning();
        Claude.FinishTurn(Sid("a", "planner"), minutesAgo: 5);
        ReadyForAutoReview("r1", 1);
        ReadyForAutoReview("r2", 2);
        Hold("claude");
        Tick(); // the round of r1 starts on opencode
        Assert.Equal(("in_review", "ready"), (State("r1"), State("r2")));
        WriteReview("r1", new JsonObject { ["at"] = Ago(-0.05), ["pr"] = 1, ["status"] = "changes_requested" });
        SetConfig(new JsonObject { ["planner_tool"] = "codex" });
        Add("b");
        var tried = Claude.LaunchCalls;
        Tick();
        Assert.Equal("in_review", State("r2")); // the worker of r1 waits, its place is free
        Assert.Equal(("claude", "planner"), Held());
        Assert.Contains(Events("b"), e => JsonRead.Str(e["kind"]) == "error"); // its planner was started: no slot is taken
        Assert.Equal(tried, Claude.LaunchCalls);
    }

    [Fact]
    public void Resume_of_the_queue_does_not_lift_the_hold_and_says_where_the_button_is()
    {
        Add("a");
        Hold("claude");
        Store.Command(new JsonObject { ["cmd"] = "resume" });
        var text = Assert.Single(Texts(Tick(), "pause_kept"));
        Assert.Contains("Claude", text, StringComparison.Ordinal);
        Assert.Contains("Разрешить работу", text, StringComparison.Ordinal);
        Assert.Equal(("new", ("claude", "planner")), (State("a"), Held()));
    }

    [Fact]
    public void Task_paused_by_the_user_and_a_cancelled_one_wait_for_no_permission()
    {
        Add("a");
        Add("b");
        Hold("claude");
        Tick();
        Assert.Equal("claude", Held().Item1);
        Patch("a", new JsonObject { ["hold"] = new JsonObject { ["at"] = Ago(0) } });
        Patch("b", new JsonObject { ["state"] = "cancelled" });
        Tick();
        Assert.Equal((null, null), (Held().Item1, Held("b").Item1));
    }
}
