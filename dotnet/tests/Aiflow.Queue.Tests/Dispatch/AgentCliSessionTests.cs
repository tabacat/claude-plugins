using System.Text.Json.Nodes;
using Aiflow.Core.CliTools;
using Aiflow.Queue.Dispatch;
using Aiflow.Tools.Sessions;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>
/// The session roles on the CLIs whose sessions run in a holder: the queue launches and wakes them through their CLI.
/// </summary>
public sealed class AgentCliSessionTests : ProjectCase
{
    public AgentCliSessionTests()
    {
        Qwen = new FakeAgentCli(CliCatalog.Qwen, Store.Root) { RunTurns = false };
        Agy = new FakeAgentCli(CliCatalog.Antigravity, Store.Root) { RunTurns = false };
    }

    private FakeAgentCli Qwen { get; }

    private FakeAgentCli Agy { get; }

    protected override SessionClis Clis => new([Claude, Qwen.Cli, Agy.Cli]);

    private JsonObject Entry(string tid, string role) => (JsonObject)((JsonArray)Task(tid)["sessions"]![role]!)[^1]!;

    [Fact]
    public void A_planner_on_qwen_hands_over_to_a_worker_on_antigravity()
    {
        SetConfig(new JsonObject { ["planner_tool"] = "qwen", ["worker_tool"] = "antigravity" });
        Add("a");
        Tick();

        var planner = Entry("a", "planner");
        var sid = JsonRead.Str(planner["id"]);
        Assert.Equal(("qwen", sid), (JsonRead.AsString(planner["tool"]), JsonRead.AsString(planner["session_id"])));
        Assert.Equal("qwen", HostedSessions.ToolOf(sid));
        Assert.Empty(Claude.Launched);
        Assert.Contains("сделать a", JsonRead.Str(Assert.Single(Qwen.Turns)["prompt"]));

        Qwen.Finish(sid);
        Report("a", "planner", "delegate", summary: "поручаю");
        Tick();

        var worker = Entry("a", "worker");
        var wsid = JsonRead.Str(worker["id"]);
        Assert.Equal("antigravity", JsonRead.AsString(worker["tool"]));
        Assert.Contains("aiflow:worker", JsonRead.Str(HostedSessions.Read(wsid)!["agent"]));
        Assert.Single(Agy.Turns);
        Assert.Empty(Claude.Launched);
    }

    [Fact]
    public void A_wake_continues_the_antigravity_conversation()
    {
        SetConfig(new JsonObject { ["worker_tool"] = "antigravity" });
        Add("live", new JsonObject { ["kind"] = "session" });
        Tick();
        var sid = JsonRead.Str(Entry("live", "worker")["id"]);
        Agy.Finish(sid);
        HostedSessions.Update(sid, r => r["ended_at"] = Ago(5));

        Patch("live", new JsonObject
        {
            ["amendments"] = new JsonArray(new JsonObject { ["n"] = 1, ["text"] = "ещё", ["at"] = Ago(0), ["source"] = "cli" }),
        });
        Tick();

        // a new holder on the same conversation: the amendment is its first message
        Assert.Equal(2, Agy.Turns.Count);
        Assert.NotNull(Agy.Turns[^1]["launch"]);
        Assert.Contains("ещё", JsonRead.Str(Agy.Turns[^1]["prompt"]));
        Assert.Equal($"ses_{sid}", JsonRead.AsString(HostedSessions.Read(sid)!["thread_id"]));
        Assert.Empty(Claude.Launched);
    }

    [Fact]
    public void An_amendment_to_a_working_antigravity_session_goes_into_it_at_once_and_one_time()
    {
        Agy.KeepHolder = true;
        SetConfig(new JsonObject { ["worker_tool"] = "antigravity" });
        Add("live", new JsonObject { ["kind"] = "session" });
        Tick();
        var sid = JsonRead.Str(Entry("live", "worker")["id"]);
        Assert.Equal(HostedSessions.Running, JsonRead.AsString(HostedSessions.Read(sid)!["status"])); // its turn runs

        Patch("live", new JsonObject
        {
            ["amendments"] = new JsonArray(new JsonObject { ["n"] = 1, ["text"] = "ещё", ["at"] = Ago(0), ["source"] = "cli" }),
        });
        Tick();
        Tick();

        var sent = Assert.Single(Agy.Channel);
        Assert.Equal(("send", "queue"), (JsonRead.Str(sent["cmd"]), JsonRead.Str(sent["source"])));
        Assert.Contains("ещё", JsonRead.Str(sent["text"]));
        Assert.False(File.Exists(Path.Combine(AiflowPaths.InboxDirs().Item1, $"{sid}.json"))); // the hook has nothing to repeat
        Assert.Single(Agy.Turns, t => t["launch"] is not null); // no second holder
    }

    [Fact]
    public void An_ask_of_an_antigravity_worker_blocks_its_entry_until_the_answer()
    {
        Agy.KeepHolder = true;
        Agy.AskNext = "permission";
        SetConfig(new JsonObject { ["worker_tool"] = "antigravity" });
        Add("live", new JsonObject { ["kind"] = "session" });
        Tick();
        var sid = JsonRead.Str(Entry("live", "worker")["id"]);
        Agy.Finish(sid); // the turn runs up to the ask

        Assert.Contains("needs_input", Kinds(Tick()));
        Assert.Equal("blocked", JsonRead.AsString(Agy.Cli.Sessions()[sid]["state"]));
        Assert.Single(Agy.Turns); // nobody wakes a session that waits for the user

        Assert.True(((HolderCli)Agy.Cli).Answer(sid, "a1", JsonValue.Create("once"), null).Ok);
        Tick();

        Assert.Equal(HostedSessions.Idle, JsonRead.AsString(HostedSessions.Read(sid)!["status"]));
        Assert.Equal("done", JsonRead.AsString(Agy.Cli.Sessions()[sid]["state"]));
    }

    [Fact]
    public void A_wake_continues_the_qwen_session()
    {
        SetConfig(new JsonObject { ["worker_tool"] = "qwen" });
        Add("live", new JsonObject { ["kind"] = "session" });
        Tick();
        var sid = JsonRead.Str(Entry("live", "worker")["id"]);
        Qwen.Finish(sid);
        HostedSessions.Update(sid, r => r["ended_at"] = Ago(5));

        Patch("live", new JsonObject
        {
            ["amendments"] = new JsonArray(new JsonObject { ["n"] = 1, ["text"] = "ещё", ["at"] = Ago(0), ["source"] = "cli" }),
        });
        Tick();

        Assert.Equal(2, Qwen.Turns.Count);
        Assert.Equal($"ses_{sid}", JsonRead.AsString(HostedSessions.Read(sid)!["thread_id"]));
        Assert.Contains("ещё", JsonRead.Str(Qwen.Turns[^1]["prompt"]));
        Assert.Empty(Claude.Launched);
    }

    [Fact]
    public void Cancelling_a_task_stops_its_running_qwen_and_antigravity_sessions()
    {
        SetConfig(new JsonObject { ["planner_tool"] = "qwen", ["worker_tool"] = "antigravity" });
        Add("a");
        Tick();
        var planner = JsonRead.Str(Entry("a", "planner")["id"]);
        Qwen.Finish(planner);
        Report("a", "planner", "delegate", summary: "поручаю");
        Tick();
        Assert.Single(Agy.Live); // the worker's turn still runs

        var result = TaskControl.CancelTasks(Store, ["a"], () => Clis, () => Gh, closePr: false);

        Assert.Empty(result.Warnings);
        Assert.True(result.FreedSlot); // a live session stopped: the queue may start another task
        Assert.Single(Agy.Killed);
        Assert.Empty(Agy.Live);
        Assert.Equal("cancelled", JsonRead.Str(Task("a")["state"]));
    }

    [Fact]
    public void A_planner_on_opencode_hands_over_to_a_worker_on_cursor_and_an_amendment_resumes_its_chat()
    {
        var opencode = new FakeAgentCli(CliCatalog.Opencode, Store.Root) { RunTurns = false };
        var cursor = new FakeAgentCli(CliCatalog.Cursor, Store.Root) { RunTurns = false, Tracked = false };
        var dispatcher = new Dispatcher(Store, new SessionClis([Claude, opencode.Cli, cursor.Cli]), Gh, Spawners,
            mergeInspect: (_, _) => new MergeCheck("wait", string.Empty, 0, true));
        SetConfig(new JsonObject { ["planner_tool"] = "opencode", ["worker_tool"] = "cursor" });
        Add("a");
        dispatcher.Tick();

        var sid = JsonRead.Str(Entry("a", "planner")["id"]);
        Assert.Equal(("opencode", "opencode"), (JsonRead.AsString(Entry("a", "planner")["tool"]), HostedSessions.ToolOf(sid)));
        opencode.Finish(sid);
        Report("a", "planner", "delegate", summary: "поручаю");
        dispatcher.Tick();

        var wsid = JsonRead.Str(Entry("a", "worker")["id"]);
        Assert.Equal("cursor", JsonRead.AsString(Entry("a", "worker")["tool"]));
        cursor.Finish(wsid);
        HostedSessions.Update(wsid, r => r["ended_at"] = Ago(5));
        Patch("a", new JsonObject
        {
            ["amendments"] = new JsonArray(new JsonObject { ["n"] = 1, ["text"] = "ещё", ["at"] = Ago(0), ["source"] = "cli" }),
        });
        dispatcher.Tick();

        Assert.Equal(2, cursor.Turns.Count);
        Assert.Contains("ещё", JsonRead.Str(cursor.Turns[^1]["prompt"]));
        Assert.Equal($"ses_{wsid}", JsonRead.AsString(HostedSessions.Read(wsid)!["thread_id"]));
        Assert.Empty(Claude.Launched);
    }

    [Fact]
    public void An_amendment_to_a_working_opencode_session_goes_into_it_at_once_and_one_time()
    {
        var opencode = new FakeAgentCli(CliCatalog.Opencode, Store.Root) { RunTurns = false, KeepHolder = true };
        var dispatcher = new Dispatcher(Store, new SessionClis([Claude, opencode.Cli]), Gh, Spawners,
            mergeInspect: (_, _) => new MergeCheck("wait", string.Empty, 0, true));
        SetConfig(new JsonObject { ["worker_tool"] = "opencode" });
        Add("live", new JsonObject { ["kind"] = "session" });
        dispatcher.Tick();
        var sid = JsonRead.Str(Entry("live", "worker")["id"]);
        Assert.Equal(HostedSessions.Running, JsonRead.AsString(HostedSessions.Read(sid)!["status"])); // its turn runs

        Patch("live", new JsonObject
        {
            ["amendments"] = new JsonArray(new JsonObject { ["n"] = 1, ["text"] = "ещё", ["at"] = Ago(0), ["source"] = "cli" }),
        });
        dispatcher.Tick();
        dispatcher.Tick();

        var sent = Assert.Single(opencode.Channel);
        Assert.Equal(("send", "queue"), (JsonRead.Str(sent["cmd"]), JsonRead.Str(sent["source"])));
        Assert.Contains("ещё", JsonRead.Str(sent["text"]));
        Assert.Single(opencode.Turns, t => t["launch"] is not null); // no second holder
        Assert.Equal($"aiflow session-events {sid} --chat", dispatcher.OpenHint(Entry("live", "worker")));
    }

    [Fact]
    public void A_session_role_saved_on_gemini_fails_with_the_cause_and_launches_nothing()
    {
        SetConfig(new JsonObject { ["planner_tool"] = "gemini" });
        Add("a");
        Tick();

        Assert.Empty(Claude.Launched);
        Assert.Empty(Qwen.Turns);
        Assert.Empty(Agy.Turns);
    }
}
