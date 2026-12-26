using System.Text.Json.Nodes;
using Aiflow.Queue.Dispatch;
using Aiflow.Tools.Sessions;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>The session roles on Codex: the queue launches, wakes and stops them through the CLI of their entry.</summary>
public sealed class CodexSessionTests : ProjectCase
{
    public CodexSessionTests() => Codex = new FakeCodex(Store.Root) { RunTurns = false };

    private FakeCodex Codex { get; }

    protected override SessionClis Clis => new([Claude, Codex.Cli]);

    private JsonObject Entry(string tid, string role) => (JsonObject)((JsonArray)Task(tid)["sessions"]![role]!)[^1]!;

    // the host ends the running turn, minutes ago
    private void EndTurn(string sid, double minutesAgo = 0)
    {
        Codex.Finish(sid);
        HostedSessions.Update(sid, r => r["ended_at"] = Ago(minutesAgo));
    }

    [Fact]
    public void A_task_mixes_a_planner_on_codex_and_a_worker_on_claude()
    {
        SetConfig(new JsonObject { ["planner_tool"] = "codex" });
        Add("a");
        Tick();

        var planner = Entry("a", "planner");
        var sid = JsonRead.Str(planner["id"]);
        Assert.Equal(("codex", sid), (JsonRead.AsString(planner["tool"]), JsonRead.AsString(planner["session_id"])));
        Assert.Equal("codex", HostedSessions.ToolOf(sid));
        Assert.Empty(Claude.Launched);
        var turn = Assert.Single(Codex.Turns);
        Assert.Contains("сделать a", JsonRead.Str(turn["prompt"]));
        Assert.Contains("aiflow:planner", JsonRead.Str(HostedSessions.Read(sid)!["agent"]));

        EndTurn(sid);
        Report("a", "planner", "delegate", summary: "поручаю");
        Tick();

        Assert.Equal("in_progress", State("a"));
        Assert.Equal("aiflow:worker", JsonRead.Str(LastLaunched["agent"]));
        Assert.Equal("claude", JsonRead.AsString(Entry("a", "worker")["tool"]));
        Assert.Equal("codex", JsonRead.AsString(Entry("a", "planner")["tool"]));
    }

    [Fact]
    public void The_record_of_a_session_names_the_window_setting_of_its_role()
    {
        SetConfig(new JsonObject { ["planner_tool"] = "codex", ["worker_tool"] = "codex", ["planner_context"] = 300000, ["worker_context"] = 250000 });
        Add("a");
        Add("live", new JsonObject { ["kind"] = "session" });
        Tick();

        foreach (var (task, role, window) in new[] { ("a", "planner", 300000L), ("live", "worker", 250000L) })
        {
            var record = HostedSessions.Read(JsonRead.Str(Entry(task, role)["id"]))!;
            Assert.Equal((window, window, role + "_context"), (JsonRead.Int(record["window"]), JsonRead.Int(record["window_default"]), JsonRead.Str(record["window_setting"])));
        }
    }

    [Fact]
    public void The_record_of_a_session_names_no_setting_for_the_window_of_the_task()
    {
        SetConfig(new JsonObject { ["planner_tool"] = "codex", ["worker_tool"] = "codex", ["planner_context"] = 300000, ["worker_context"] = 250000 });
        Add("a", new JsonObject { ["planner_context"] = "200000" });
        Add("live", new JsonObject { ["kind"] = "session", ["worker_context"] = "150000" });
        Tick();

        foreach (var (task, role, window) in new[] { ("a", "planner", 200000L), ("live", "worker", 150000L) })
        {
            var record = HostedSessions.Read(JsonRead.Str(Entry(task, role)["id"]))!;
            Assert.Equal((window, window, string.Empty), (JsonRead.Int(record["window"]), JsonRead.Int(record["window_default"]), JsonRead.Str(record["window_setting"])));
        }
    }

    [Theory]
    [InlineData(null, "planner", "planner_cache_ttl")]
    [InlineData("goal", "planner", "")]
    [InlineData("discuss", "planner", "")]
    [InlineData("ask", "planner", "")]
    [InlineData("session", "worker", "")]
    public void The_record_of_a_session_names_the_cache_option_of_a_task_that_has_one(string? kind, string role, string option)
    {
        SetConfig(new JsonObject
        {
            ["planner_tool"] = "codex",
            ["worker_tool"] = "codex",
            ["goal_tool"] = "codex",
            ["discuss_tool"] = "codex",
            ["ask_tool"] = "codex",
        });
        Add("a", kind is null ? null : new JsonObject { ["kind"] = kind });
        Tick();

        var record = HostedSessions.Read(JsonRead.Str(Entry("a", role)["id"]))!;
        Assert.Equal(option, JsonRead.AsString(record["cache_setting"]));
    }

    [Fact]
    public void The_worker_of_a_delegated_task_takes_the_option_of_the_worker()
    {
        SetConfig(new JsonObject { ["planner_tool"] = "codex", ["worker_tool"] = "codex" });
        Add("a");
        Tick();
        EndTurn(JsonRead.Str(Entry("a", "planner")["id"]));
        Report("a", "planner", "delegate", summary: "поручаю");
        Tick();

        var record = HostedSessions.Read(JsonRead.Str(Entry("a", "worker")["id"]))!;
        Assert.Equal("worker_cache_ttl", JsonRead.AsString(record["cache_setting"]));
    }

    [Fact]
    public void A_wake_of_the_queue_names_the_cache_option_in_the_record_of_an_older_session()
    {
        SetConfig(new JsonObject { ["planner_tool"] = "codex" });
        Add("a");
        Tick();
        var sid = JsonRead.Str(Entry("a", "planner")["id"]);
        EndTurn(sid);
        HostedSessions.Update(sid, r => r.Remove("cache_setting"));

        Assert.True(NewDispatcher().Wake(Task("a"), "planner", "go on", why: "nudge"));

        Assert.Equal("planner_cache_ttl", JsonRead.AsString(HostedSessions.Read(sid)!["cache_setting"]));
    }

    [Fact]
    public void A_worker_on_codex_works_in_the_task_worktree_that_aiflow_creates()
    {
        SetConfig(new JsonObject { ["worker_tool"] = "codex" });
        Add("live", new JsonObject { ["kind"] = "session", ["worker_model"] = "gpt-5.2" });
        Tick();

        var sid = JsonRead.Str(Entry("live", "worker")["id"]);
        var path = Path.Combine(Store.Root, ".claude", "worktrees", "live");
        Assert.Contains(Codex.Commands, c => c.Contains("worktree") && c.Contains(path));
        var record = HostedSessions.Read(sid)!;
        Assert.Equal((path, "gpt-5.2", "aiflow:session"),
            (JsonRead.AsString(record["cwd"]), JsonRead.AsString(record["model"]), JsonRead.AsString(record["agent"])));
        Assert.Contains("aiflow serve live", JsonRead.Str(Codex.Turns[^1]["prompt"]));
        Assert.Empty(Claude.Launched);
    }

    [Fact]
    public void An_answered_question_waits_for_a_turn_that_started_after_the_answer()
    {
        SetConfig(new JsonObject { ["ask_tool"] = "codex", ["planner_tool"] = "codex" });
        Add("a", new JsonObject { ["kind"] = "ask" });
        Tick();
        var sid = JsonRead.Str(Entry("a", "planner")["id"]);
        HostedSessions.Update(sid, r => r["turn_at"] = Ago(5));
        Report("a", "planner", "answered", summary: "ответ");
        Tick();
        Tick(); // the record still says "running": the turn writes its last message
        Assert.Equal("answered", State("a"));

        HostedSessions.Update(sid, r => r["turn_at"] = Ago(-1));
        Tick();
        Assert.Equal("discussing", State("a"));
    }

    [Fact]
    public void A_wake_resumes_the_thread_on_the_cli_of_the_entry_after_a_config_change()
    {
        SetConfig(new JsonObject { ["worker_tool"] = "codex" });
        Add("live", new JsonObject { ["kind"] = "session" });
        Tick();
        var sid = JsonRead.Str(Entry("live", "worker")["id"]);
        EndTurn(sid, 5);
        SetConfig(new JsonObject { ["worker_tool"] = "claude" }); // the entry keeps its CLI

        Patch("live", new JsonObject
        {
            ["amendments"] = new JsonArray(new JsonObject
            {
                ["n"] = 1,
                ["text"] = "сделай кнопку синей",
                ["at"] = Ago(0),
                ["source"] = "cli",
            }),
        });
        Tick();

        Assert.Empty(Claude.Launched);
        Assert.Empty(Claude.Resumed);
        Assert.Equal(2, Codex.Turns.Count);
        var turn = Codex.Turns[^1];
        Assert.Equal((sid, FakeCodex.HolderExe), (JsonRead.AsString(turn["sid"]), JsonRead.Str(((JsonArray)turn["argv"]!)[0])));
        Assert.Contains("next step of the session", JsonRead.Str(turn["prompt"]));
        Assert.Equal($"thread-{sid}", JsonRead.AsString(HostedSessions.Read(sid)!["thread_id"])); // the holder resumes it
        Assert.Equal("codex", JsonRead.AsString(Entry("live", "worker")["tool"]));
    }

    [Fact]
    public void A_console_that_follows_a_codex_session_does_not_hold_back_its_wake()
    {
        SetConfig(new JsonObject { ["worker_tool"] = "codex" });
        Add("live", new JsonObject { ["kind"] = "session" });
        Tick();
        var sid = JsonRead.Str(Entry("live", "worker")["id"]);
        EndTurn(sid, 5);
        AiflowJson.Write(HostedSessions.ViewMarker(sid), new JsonObject { ["pid"] = 4242 });
        Codex.Live.Add(4242);

        Patch("live", new JsonObject
        {
            ["amendments"] = new JsonArray(new JsonObject { ["n"] = 1, ["text"] = "ещё", ["at"] = Ago(0), ["source"] = "cli" }),
        });
        Tick();

        Assert.Equal(2, Codex.Turns.Count); // the console only reads the events
    }

    [Fact]
    public void A_planner_on_claude_hands_over_to_a_worker_on_codex()
    {
        SetConfig(new JsonObject { ["worker_tool"] = "codex" });
        Add("a");
        Tick();
        Assert.Equal("aiflow:planner", JsonRead.Str(LastLaunched["agent"]));
        Assert.Empty(Codex.Turns);

        Claude.FinishTurn(JsonRead.Str(Entry("a", "planner")["id"]), "done");
        Report("a", "planner", "delegate", summary: "поручаю");
        Tick();

        var worker = Entry("a", "worker");
        Assert.Equal("codex", JsonRead.AsString(worker["tool"]));
        Assert.Single(Claude.Launched);
        Assert.Contains("aiflow:worker", JsonRead.Str(HostedSessions.Read(JsonRead.Str(worker["id"]))!["agent"]));
    }

    [Fact]
    public void A_model_of_claude_code_saved_for_the_role_stays_out_of_the_codex_session()
    {
        SetConfig(new JsonObject { ["planner_tool"] = "codex", ["planner_model"] = "opus" });
        Add("a");
        Tick();

        var sid = JsonRead.Str(Entry("a", "planner")["id"]);
        Assert.Null(HostedSessions.Read(sid)!["model"]);
        Assert.DoesNotContain((JsonArray)Codex.Turns[^1]["argv"]!, a => JsonRead.Str(a).StartsWith("model=", StringComparison.Ordinal));
    }

    [Fact]
    public void A_codex_session_that_waits_for_the_human_goes_on_when_its_console_runs_a_turn()
    {
        SetConfig(new JsonObject { ["planner_tool"] = "codex" });
        Add("a");
        Tick();
        var sid = JsonRead.Str(Entry("a", "planner")["id"]);
        EndTurn(sid);
        Report("a", "planner", "blocked", summary: "нет доступа к базе");
        Tick();
        Assert.Equal("needs_human", State("a"));

        Codex.Cli.Resume(sid, "доступ выдан", new LaunchSpec()); // the human answered in the console
        Tick();

        Assert.Equal("planning", State("a"));
    }

    [Fact]
    public void The_codex_sessions_of_a_merged_task_are_removed_after_the_keep_days()
    {
        var (sid, _) = Codex.Cli.Launch(new LaunchSpec { Name = "worker: a", Prompt = "go" });
        Codex.Finish(sid!);
        Add("a", new JsonObject
        {
            ["state"] = "merged",
            ["pr"] = 1,
            ["sessions"] = new JsonObject
            {
                ["worker"] = new JsonArray(new JsonObject { ["id"] = sid, ["session_id"] = sid, ["tool"] = "codex" }),
            },
        });
        Tick();
        Assert.NotNull(HostedSessions.Read(sid!));

        Patch("a", new JsonObject { ["state_at"] = Ago(15 * 24 * 60) });
        HostedSessions.Update(sid!, r => r["ended_at"] = Ago(15 * 24 * 60));
        Tick();

        Assert.Null(HostedSessions.Read(sid!));
        Assert.Empty(Claude.Removed);
    }

    [Fact]
    public void A_crashed_turn_is_a_failed_turn_with_its_last_lines()
    {
        SetConfig(new JsonObject { ["worker_tool"] = "codex" });
        Add("live", new JsonObject { ["kind"] = "session" });
        Tick();
        var sid = JsonRead.Str(Entry("live", "worker")["id"]);
        HostedSessions.Append(sid, AiflowJson.Line(new JsonObject
        {
            ["v"] = 1,
            ["seq"] = 1,
            ["at"] = Ago(0),
            ["turn"] = 1,
            ["kind"] = "text",
            ["id"] = "msg_1",
            ["text"] = "почти готово",
        }));
        Codex.Live.Clear(); // the holder died

        var live = new SessionClis([Claude, Codex.Cli]).Sessions();

        Assert.Equal("blocked", JsonRead.AsString(live[sid]["state"]));
        Assert.Contains("почти готово", JsonRead.Str(live[sid]["error"]));
    }
}
