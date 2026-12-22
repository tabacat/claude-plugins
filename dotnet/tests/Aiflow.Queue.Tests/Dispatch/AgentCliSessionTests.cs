using System.Text.Json.Nodes;
using Aiflow.Core.CliTools;
using Aiflow.Queue.Dispatch;
using Aiflow.Tools.Sessions;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>
/// The session roles on Qwen Code and Antigravity CLI (in a holder): the queue launches and wakes them through their CLI.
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

    protected override Dispatcher NewDispatcher() => new(Store, Claude, Gh, Spawners,
        mergeInspect: (_, _) => new MergeCheck("wait", string.Empty, 0, true), hosted: [Qwen.Cli, Agy.Cli]);

    private JsonObject Entry(string tid, string role) => (JsonObject)((JsonArray)Task(tid)["sessions"]![role]!)[^1]!;

    [Fact]
    public void A_planner_on_qwen_hands_over_to_a_worker_on_antigravity()
    {
        SetConfig(new JsonObject { ["planner_tool"] = "qwen", ["worker_tool"] = "antigravity" });
        Add("a");
        Tick();

        var planner = Entry("a", "planner");
        var sid = Py.Str(planner["id"]);
        Assert.Equal(("qwen", sid), (Py.AsString(planner["tool"]), Py.AsString(planner["session_id"])));
        Assert.Equal("qwen", HostedSessions.ToolOf(sid));
        Assert.Empty(Claude.Launched);
        Assert.Contains("сделать a", Py.Str(Assert.Single(Qwen.Turns)["prompt"]));

        Qwen.Finish(sid);
        Report("a", "planner", "delegate", summary: "поручаю");
        Tick();

        var worker = Entry("a", "worker");
        var wsid = Py.Str(worker["id"]);
        Assert.Equal("antigravity", Py.AsString(worker["tool"]));
        Assert.Contains("aiflow:worker", Py.Str(HostedSessions.Read(wsid)!["agent"]));
        Assert.Single(Agy.Turns);
        Assert.Empty(Claude.Launched);
    }

    [Fact]
    public void A_wake_continues_the_antigravity_conversation()
    {
        SetConfig(new JsonObject { ["worker_tool"] = "antigravity" });
        Add("live", new JsonObject { ["kind"] = "session" });
        Tick();
        var sid = Py.Str(Entry("live", "worker")["id"]);
        Agy.Finish(sid);
        HostedSessions.Update(sid, r => r["ended_at"] = Ago(5));

        Patch("live", new JsonObject
        {
            ["amendments"] = new JsonArray(new JsonObject { ["n"] = 1, ["text"] = "ещё", ["at"] = Ago(0), ["source"] = "cli" }),
        });
        Tick();

        // a new holder on the same conversation: the amendment is its first message, without the rules again
        Assert.Equal(2, Agy.Turns.Count);
        Assert.NotNull(Agy.Turns[^1]["launch"]);
        Assert.Contains("ещё", Py.Str(Agy.Turns[^1]["prompt"]));
        Assert.DoesNotContain("<aiflow-instructions>", Py.Str(Agy.Turns[^1]["prompt"]));
        Assert.Equal($"ses_{sid}", Py.AsString(HostedSessions.Read(sid)!["thread_id"]));
        Assert.Empty(Claude.Launched);
    }

    [Fact]
    public void An_amendment_to_a_working_antigravity_session_goes_to_the_inbox_hook_not_the_channel()
    {
        Agy.KeepHolder = true;
        SetConfig(new JsonObject { ["worker_tool"] = "antigravity" });
        Add("live", new JsonObject { ["kind"] = "session" });
        Tick();
        var sid = Py.Str(Entry("live", "worker")["id"]);
        Assert.Equal(HostedSessions.Running, Py.AsString(HostedSessions.Read(sid)!["status"])); // its turn runs

        Patch("live", new JsonObject
        {
            ["amendments"] = new JsonArray(new JsonObject { ["n"] = 1, ["text"] = "ещё", ["at"] = Ago(0), ["source"] = "cli" }),
        });
        Tick();

        // agy would take a channel message only after its turn: the hook delivers it mid-turn
        Assert.Empty(Agy.Channel);
        var (inbox, _) = AiflowPaths.InboxDirs();
        var file = (JsonObject)PyJson.Read(Path.Combine(inbox, $"{sid}.json"))!;
        Assert.Contains("ещё", Py.Str(file["text"]));
        Assert.Null(Amendments.Active(Task("live")).Single()["delivered_at"]);
        Assert.Single(Agy.Turns);
    }

    [Fact]
    public void A_wake_continues_the_qwen_session()
    {
        SetConfig(new JsonObject { ["worker_tool"] = "qwen" });
        Add("live", new JsonObject { ["kind"] = "session" });
        Tick();
        var sid = Py.Str(Entry("live", "worker")["id"]);
        Qwen.Finish(sid);
        HostedSessions.Update(sid, r => r["ended_at"] = Ago(5));

        Patch("live", new JsonObject
        {
            ["amendments"] = new JsonArray(new JsonObject { ["n"] = 1, ["text"] = "ещё", ["at"] = Ago(0), ["source"] = "cli" }),
        });
        Tick();

        Assert.Equal(2, Qwen.Turns.Count);
        var argv = ((JsonArray)Qwen.Turns[^1]["argv"]!).Select(a => Py.Str(a)).ToList();
        Assert.Equal($"thread-{sid}", argv[argv.IndexOf("--resume") + 1]);
        Assert.Contains("ещё", Py.Str(Qwen.Turns[^1]["prompt"]));
        Assert.Empty(Claude.Launched);
    }

    [Fact]
    public void Cancelling_a_task_stops_its_running_qwen_and_antigravity_sessions()
    {
        SetConfig(new JsonObject { ["planner_tool"] = "qwen", ["worker_tool"] = "antigravity" });
        Add("a");
        Tick();
        var planner = Py.Str(Entry("a", "planner")["id"]);
        Qwen.Finish(planner);
        Report("a", "planner", "delegate", summary: "поручаю");
        Tick();
        Assert.Single(Agy.Live); // the worker's turn still runs

        var result = TaskControl.CancelTasks(Store, ["a"], () => Claude, () => Gh, closePr: false, hosted: [Qwen.Cli, Agy.Cli]);

        Assert.Empty(result.Warnings);
        Assert.True(result.FreedSlot); // a live session stopped: the queue may start another task
        Assert.Single(Agy.Killed);
        Assert.Empty(Agy.Live);
        Assert.Equal("cancelled", Py.Str(Task("a")["state"]));
    }

    [Fact]
    public void A_planner_on_opencode_hands_over_to_a_worker_on_cursor_and_an_amendment_resumes_its_chat()
    {
        var opencode = new FakeAgentCli(CliCatalog.Opencode, Store.Root) { RunTurns = false };
        var cursor = new FakeAgentCli(CliCatalog.Cursor, Store.Root) { RunTurns = false, Tracked = false };
        var dispatcher = new Dispatcher(Store, Claude, Gh, Spawners,
            mergeInspect: (_, _) => new MergeCheck("wait", string.Empty, 0, true), hosted: [opencode.Cli, cursor.Cli]);
        SetConfig(new JsonObject { ["planner_tool"] = "opencode", ["worker_tool"] = "cursor" });
        Add("a");
        dispatcher.Tick();

        var sid = Py.Str(Entry("a", "planner")["id"]);
        Assert.Equal(("opencode", "opencode"), (Py.AsString(Entry("a", "planner")["tool"]), HostedSessions.ToolOf(sid)));
        opencode.Finish(sid);
        Report("a", "planner", "delegate", summary: "поручаю");
        dispatcher.Tick();

        var wsid = Py.Str(Entry("a", "worker")["id"]);
        Assert.Equal("cursor", Py.AsString(Entry("a", "worker")["tool"]));
        cursor.Finish(wsid);
        HostedSessions.Update(wsid, r => r["ended_at"] = Ago(5));
        Patch("a", new JsonObject
        {
            ["amendments"] = new JsonArray(new JsonObject { ["n"] = 1, ["text"] = "ещё", ["at"] = Ago(0), ["source"] = "cli" }),
        });
        dispatcher.Tick();

        Assert.Equal(2, cursor.Turns.Count);
        var argv = ((JsonArray)cursor.Turns[^1]["argv"]!).Select(a => Py.Str(a)).ToList();
        Assert.Equal($"chat-{wsid}", argv[argv.IndexOf("--resume") + 1]);
        Assert.Empty(Claude.Launched);
    }

    [Fact]
    public void An_amendment_to_a_working_opencode_session_goes_into_it_at_once_and_one_time()
    {
        var opencode = new FakeAgentCli(CliCatalog.Opencode, Store.Root) { RunTurns = false, KeepHolder = true };
        var dispatcher = new Dispatcher(Store, Claude, Gh, Spawners,
            mergeInspect: (_, _) => new MergeCheck("wait", string.Empty, 0, true), hosted: [opencode.Cli]);
        SetConfig(new JsonObject { ["worker_tool"] = "opencode" });
        Add("live", new JsonObject { ["kind"] = "session" });
        dispatcher.Tick();
        var sid = Py.Str(Entry("live", "worker")["id"]);
        Assert.Equal(HostedSessions.Running, Py.AsString(HostedSessions.Read(sid)!["status"])); // its turn runs

        Patch("live", new JsonObject
        {
            ["amendments"] = new JsonArray(new JsonObject { ["n"] = 1, ["text"] = "ещё", ["at"] = Ago(0), ["source"] = "cli" }),
        });
        dispatcher.Tick();
        dispatcher.Tick();

        var sent = Assert.Single(opencode.Channel);
        Assert.Equal(("send", "queue"), (Py.Str(sent["cmd"]), Py.Str(sent["source"])));
        Assert.Contains("ещё", Py.Str(sent["text"]));
        Assert.Single(opencode.Turns, t => t["launch"] is not null); // no second holder
        Assert.Equal($"aiflow session-events {sid} --follow", Dispatcher.OpenHint(sid));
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
