using System.Text.Json.Nodes;
using Aiflow.Core.CliTools;
using Aiflow.Tools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>
/// The sessions of the roles on Claude Code in a holder (the real client, a fake holder), and the background sessions of
/// an older aiflow: the queue stops the old process and continues the conversation in a new session.
/// </summary>
public sealed class ClaudeTaskTests : ProjectCase
{
    private const string Uuid = "11111111-2222-4333-8444-555555555555";

    private const string OldId = "a1b2c3d4";

    private readonly FakeAgentCli _cc;

    public ClaudeTaskTests()
    {
        Env.Trust(Store.Root);
        _cc = new FakeAgentCli(CliCatalog.Claude, Store.Root) { RunTurns = false };
    }

    protected override SessionClis Clis => new([_cc.Cli]);

    private JsonObject Entry(string tid, string role) => (JsonObject)((JsonArray)Task(tid)["sessions"]![role]!)[^1]!;

    private JsonObject Options => (JsonObject)_cc.Turns[^1]["launch"]!["claude"]!;

    private string LastPrompt => JsonRead.Str(_cc.Turns[^1]["prompt"]);

    private int Stops => _cc.Commands.Count(c => c.Count == 3 && c[1] == "stop" && c[2] == OldId);

    // a task whose last session was started by an older aiflow, five minutes after its last word
    private void Old(string tid, string role, string state, string name, bool finished, JsonObject? fields = null)
    {
        var t = Add(tid, fields);
        t["state"] = state;
        t["state_at"] = Ago(30);
        t["sessions"] = new JsonObject
        {
            ["planner"] = new JsonArray(),
            ["worker"] = new JsonArray(),
        };
        ((JsonArray)t["sessions"]![role]!).Add(new JsonObject
        {
            ["id"] = OldId,
            ["name"] = name,
            ["session_id"] = Uuid,
            ["started_at"] = Ago(60),
            ["cwd"] = Store.Root,
        });
        Store.SaveTask(t);
        var message = finished
            ? new JsonObject { ["stop_reason"] = "end_turn", ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "Ready." }) }
            : new JsonObject { ["stop_reason"] = "tool_use", ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_use", ["id"] = "t1", ["name"] = "Bash" }) };
        var path = Env.Transcript($"{Uuid}.jsonl", new JsonObject { ["type"] = "assistant", ["message"] = message }.ToJsonString() + "\n", "p");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow - TimeSpan.FromMinutes(5));
    }

    private void Amend(string tid, string text) => Patch(tid, new JsonObject
    {
        ["amendments"] = new JsonArray(new JsonObject { ["n"] = 1, ["text"] = text, ["at"] = Ago(0), ["source"] = "cli" }),
    });

    [Theory]
    [InlineData(null, "planner", "aiflow:planner")]
    [InlineData("ask", "planner", "aiflow:planner")]
    [InlineData("discuss", "planner", "aiflow:planner")]
    [InlineData("session", "worker", "aiflow:session")]
    public void A_role_starts_in_a_holder_and_its_entry_keeps_the_conversation(string? kind, string role, string agent)
    {
        Add("a", kind is null ? null : new JsonObject { ["kind"] = kind });
        Tick();

        var entry = Entry("a", role);
        var sid = JsonRead.Str(entry["id"]);
        Assert.Equal(CliCatalog.Claude, HostedSessions.ToolOf(sid));
        Assert.Equal(JsonRead.Str(HostedSessions.Read(sid)!["thread_id"]), JsonRead.Str(entry["session_id"]));
        Assert.True(Guid.TryParse(JsonRead.Str(entry["session_id"]), out _));
        Assert.Equal(agent, JsonRead.Str(Options["agent"]));
    }

    [Fact]
    public void A_wake_goes_on_in_the_same_session_and_conversation()
    {
        Add("a", new JsonObject { ["kind"] = "session" });
        Tick();
        var sid = Sid("a", "worker");
        _cc.Finish(sid);
        Amend("a", "ещё одно");
        Tick();

        Assert.Equal(2, _cc.Turns.Count);
        Assert.Contains("ещё одно", LastPrompt);
        Assert.Single((JsonArray)Task("a")["sessions"]!["worker"]!);
        Assert.Equal(sid, Sid("a", "worker"));
    }

    [Fact]
    public void An_amendment_goes_into_the_running_turn()
    {
        _cc.KeepHolder = true;
        Add("a", new JsonObject { ["kind"] = "session" });
        Tick();
        Amend("a", "ещё одно");
        Tick();
        Tick();

        Assert.Contains("ещё одно", JsonRead.Str(Assert.Single(_cc.Channel)["text"]));
        Assert.False(File.Exists(Path.Combine(AiflowPaths.InboxDirs().Item1, Conversation("a", "worker") + ".json")));
    }

    [Fact]
    public void A_pass_without_claude_works_and_only_the_launch_on_it_fails()
    {
        _cc.Installed = false;
        Add("a");
        Add("h");
        Store.Command(new JsonObject { ["cmd"] = "hold", ["id"] = "h" });
        var events = Tick();

        Assert.Contains(Texts(events, "error"), x => x.Contains(CliCatalog.Find("claude")!.Install, StringComparison.Ordinal));
        Assert.Equal("new", State("a"));
        Assert.True(JsonRead.Truthy(Task("h")["hold"])); // the pass did the rest
    }

    [Fact]
    public void An_untrusted_project_pauses_the_queue_before_anything_starts()
    {
        File.Delete(Path.Combine(Env.ClaudeDir, ".claude.json"));
        Add("a");
        Tick();

        Assert.True(((JsonObject)Store.Queue()["pauses"]!).ContainsKey("trust"));
        Assert.Empty(_cc.Turns);
        Assert.Equal("new", State("a"));
    }

    [Fact]
    public void A_holder_that_died_in_a_turn_is_resumed()
    {
        Add("a");
        Tick();
        var sid = Sid("a", "planner");
        _cc.Live.Clear(); // the machine was off
        var events = Tick();

        Assert.Contains("resumed", Kinds(events));
        Assert.Equal(2, _cc.Turns.Count);
        Assert.Equal(sid, Sid("a", "planner"));
        Assert.Equal("planning", State("a"));
    }

    [Fact]
    public void A_turn_that_failed_waits_for_a_human_and_the_event_says_the_error()
    {
        _cc.RunTurns = true;
        _cc.FailTurn = true;
        Add("a");
        Tick();
        var events = Tick();

        Assert.Contains(Texts(events, "needs_input"), x => x.Contains("model refused", StringComparison.Ordinal));
        Assert.Single(_cc.Turns); // nothing is resumed by itself
    }

    [Fact]
    public void An_old_session_that_ended_its_turn_is_reminded_in_a_new_session()
    {
        Old("a", "worker", "in_progress", "worker: a", finished: true);
        Tick();

        Assert.Equal(1, Stops);
        var entry = Entry("a", "worker");
        Assert.Equal((OldId, Uuid), (JsonRead.Str(entry["continues"]), JsonRead.Str(entry["session_id"])));
        Assert.StartsWith("claude-", JsonRead.Str(entry["id"]), StringComparison.Ordinal);
        Assert.Equal("aiflow:worker", JsonRead.Str(Options["agent"]));
        Assert.Contains("without a final report", LastPrompt);

        // imported once: the next wake is in the same session
        _cc.Finish(JsonRead.Str(entry["id"]));
        Amend("a", "ещё одно");
        Tick();
        Assert.Equal(2, ((JsonArray)Task("a")["sessions"]!["worker"]!).Count);
        Assert.Equal(1, Stops);
    }

    [Fact]
    public void An_old_session_that_was_interrupted_is_resumed_at_once()
    {
        Old("a", "worker", "in_progress", "worker: a", finished: false);
        var events = Tick();

        Assert.Contains("resumed", Kinds(events));
        Assert.Equal(Uuid, JsonRead.Str(HostedSessions.Read(Sid("a", "worker"))!["thread_id"]));
        Assert.Equal("in_progress", State("a"));
    }

    [Fact]
    public void An_old_interactive_session_waits_for_the_user_and_keeps_its_agent()
    {
        Old("a", "worker", "in_progress", "worker: a", finished: true, new JsonObject { ["kind"] = "session" });
        Patch("a", new JsonObject { ["interactive"] = true });
        var events = Tick();

        Assert.Empty(_cc.Turns);
        Assert.Contains($"claude --resume {Uuid}", Assert.Single(Texts(events, "needs_input")), StringComparison.Ordinal);

        Amend("a", "ещё одно");
        Tick();
        Assert.Equal("aiflow:session", JsonRead.Str(Options["agent"]));
    }

    [Fact]
    public void An_old_planner_that_did_the_task_itself_stays_a_planner()
    {
        Old("a", "worker", "in_progress", "planner: a", finished: false);
        Tick();

        Assert.Equal("aiflow:planner", JsonRead.Str(Options["agent"]));
    }

    [Fact]
    public void An_old_session_is_stopped_before_its_working_copy_is_removed()
    {
        Old("a", "worker", "merged", "worker: a", finished: true, new JsonObject { ["cleaned"] = true });
        Patch("a", new JsonObject { ["state_at"] = Ago(600) });
        Directory.CreateDirectory(Path.Combine(Store.Root, ".claude", "worktrees", "a"));

        Tick();
        Assert.Equal((1, 0), (Stops, Drops.Count)); // its process still exits: the removal is for the next pass
        Tick();
        Assert.Equal((1, 1), (Stops, Drops.Count));
    }

    [Fact]
    public void A_cancel_stops_an_old_session()
    {
        Old("a", "worker", "in_progress", "worker: a", finished: false);

        var r = TaskControl.CancelTasks(Store, ["a"], () => Clis, () => Gh, closePr: false);

        Assert.Equal(1, Stops);
        Assert.Empty(r.Warnings);
    }

    [Fact]
    public void One_conversation_in_two_entries_is_counted_once()
    {
        Old("a", "worker", "in_progress", "worker: a", finished: false);
        Tick();
        Env.Transcript($"{Uuid}.jsonl", new JsonObject
        {
            ["type"] = "assistant",
            ["message"] = new JsonObject
            {
                ["id"] = "m1",
                ["model"] = "claude-opus-5-5",
                ["usage"] = new JsonObject { ["input_tokens"] = 10, ["output_tokens"] = 5 },
            },
        }.ToJsonString() + "\n", "p");
        Transcripts.ForgetCaches();
        Tick();

        Assert.Equal(2, ((JsonArray)Task("a")["sessions"]!["worker"]!).Count);
        Assert.Equal(1, JsonRead.Int(Usage.TaskCycles(Task("a"))["worker"]));
    }

    [Fact]
    public void The_project_chat_of_an_older_aiflow_is_stopped_and_replaced()
    {
        AiflowJson.Write(Path.Combine(Store.Runs, "orchestrator_chat.json"), new JsonObject { ["sid"] = OldId, ["session_id"] = Uuid });

        var (sid, started) = Coordinator.Open(Store, Clis);

        Assert.True(started);
        Assert.Equal(1, Stops);
        Assert.Null(_cc.Turns[^1]["prompt"]); // the chat is ready without a turn of the model
        Assert.Equal("aiflow:orchestrator", JsonRead.Str(Options["agent"]));
        Assert.Contains("aiflow status --intake-rules", JsonRead.Str(Options["systemPrompt"]!["append"]));
        var mark = (JsonObject)AiflowJson.Read(Path.Combine(Store.Runs, "orchestrator_chat.json"))!;
        Assert.Equal((sid, _cc.Cli.SessionId(sid)), (JsonRead.Str(mark["sid"]), JsonRead.Str(mark["session_id"])));
        Assert.Equal((sid, false), Coordinator.Open(Store, Clis));
    }

    [Fact]
    public void The_aiflow_chat_of_an_older_version_keeps_its_conversation()
    {
        var home = Env.AiflowHome;
        Env.Trust(home);
        var cc = new FakeAgentCli(CliCatalog.Claude, home);
        var clis = new SessionClis([cc.Cli]);
        AiflowJson.Write(Path.Combine(home, HomeCoordinator.MarkFile), new JsonObject { ["sid"] = OldId, ["session_id"] = Uuid });

        var (sid, started) = HomeCoordinator.Open(home, clis);

        Assert.True(started);
        Assert.Contains(cc.Commands, c => c.SequenceEqual(["/fake/bin/claude", "stop", OldId]));
        Assert.Equal(Uuid, cc.Cli.SessionId(sid));
        var turn = Assert.Single(cc.Turns);
        Assert.Null(turn["prompt"]);
        Assert.Contains("aiflow-home", JsonRead.Str(turn["launch"]!["claude"]!["systemPrompt"]!["append"]));
        Assert.Equal((sid, false), HomeCoordinator.Open(home, clis));

        cc.Cli.Stop(sid);
        Assert.Equal((sid, true), HomeCoordinator.Open(home, clis)); // the same chat, by its conversation
    }

    [Fact]
    public void The_aiflow_chat_in_a_folder_that_is_not_trusted_asks_for_the_trust()
    {
        var home = Env.AiflowHome;
        var clis = new SessionClis([new FakeAgentCli(CliCatalog.Claude, home).Cli]);
        var mark = new JsonObject { ["sid"] = OldId, ["session_id"] = Uuid };
        AiflowJson.Write(Path.Combine(home, HomeCoordinator.MarkFile), mark);

        Assert.Throws<HomeCoordinator.NotTrustedError>(() => HomeCoordinator.Open(home, clis));

        Assert.True(JsonNode.DeepEquals(mark, AiflowJson.Read(Path.Combine(home, HomeCoordinator.MarkFile)))); // the conversation is not lost
    }
}
