using System.Text.Json.Nodes;
using Aiflow.Core.CliTools;
using Aiflow.Tools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>
/// The user moves a chat to another CLI: the new session takes the place of the old one in its task or as the coordinator,
/// and the queue goes on with it. A refused move changes nothing.
/// </summary>
public sealed class ChatMoveTests : ProjectCase
{
    private const string Model = "openai/gpt-5";

    private readonly Dictionary<string, FakeAgentCli> _fakes;
    private readonly FakeCodex _codex;

    public ChatMoveTests()
    {
        Env.Trust(Store.Root);
        _fakes = new[] { "claude", "opencode" }
            .ToDictionary(t => t, t => new FakeAgentCli(t, Store.Root) { Tracked = false });
        _codex = new FakeCodex(Store.Root);
    }

    protected override SessionClis Clis => new([.. _fakes.Values.Select(f => f.Cli), _codex.Cli]);

    private FakeAgentCli Old => _fakes["claude"];

    private FakeAgentCli Next => _fakes["opencode"];

    private static HolderCli Cli(FakeAgentCli fake) => (HolderCli)fake.Cli;

    private static JsonObject Record(string sid) => HostedSessions.Read(sid)!;

    private static string Status(string sid) => JsonRead.Str(Record(sid)["status"]);

    private JsonObject Last(string tid, string role) => (JsonObject)((JsonArray)Task(tid)["sessions"]![role]!)[^1]!;

    private string Move(string sid, FakeAgentCli? to = null, string? model = Model, string? task = null) =>
        ChatMove.Project(Store, Cli(Old), Cli(to ?? Next), sid, model, null, task, waitSeconds: 0.2);

    // a task whose planner has ended its first turn on Claude Code
    private string Planner(string tid = "a", JsonObject? fields = null)
    {
        Add(tid, fields);
        Tick();
        return Sid(tid, JsonRead.AsString(fields?["kind"]) == "session" ? "worker" : "planner");
    }

    private IReadOnlyList<JsonObject> Turns(string tool) => tool == "codex" ? _codex.Turns : _fakes[tool].Turns;

    [Theory]
    [InlineData("claude", "opencode")]
    [InlineData("claude", "codex")]
    [InlineData("opencode", "claude")]
    [InlineData("codex", "claude")]
    public void The_queue_goes_on_with_the_new_session_on_its_cli_and_model(string from, string to)
    {
        SetConfig(new JsonObject { ["planner_tool"] = from });
        var old = Planner();
        Assert.Equal(from, HostedSessions.ToolOf(old));
        Patch("a", new JsonObject
        {
            ["waits"] = new JsonObject { ["sid"] = old, ["text"] = "?" },
            ["limit_hits"] = new JsonObject { ["sid"] = old, ["n"] = 1 },
            ["api_retries"] = new JsonObject { [old] = 2, ["claude-ffffffff"] = 1 },
        });
        var target = (HolderCli)Clis.For(to);

        var sid = ChatMove.Project(Store, (HolderCli)Clis.For(from), target, old, Model, null, waitSeconds: 0.2);

        var entry = Last("a", "planner");
        Assert.Equal((sid, to, Model, old, "planner: a"), (JsonRead.Str(entry["id"]), JsonRead.Str(entry["tool"]),
            JsonRead.Str(entry["model"]), JsonRead.Str(entry["continues"]), JsonRead.Str(entry["name"])));
        // the transcript of Claude Code has the name of the conversation, which aiflow gives before the start
        var conversation = JsonRead.Str(entry["session_id"]);
        Assert.Equal(to == "claude" ? JsonRead.Str(Record(sid)["thread_id"]) : sid, conversation);
        Assert.NotEmpty(conversation);
        Assert.NotNull(Time.ParseIso(JsonRead.Str(entry["started_at"])));
        Assert.Equal(2, ((JsonArray)Task("a")["sessions"]!["planner"]!).Count);
        Assert.Equal((HostedSessions.Stopped, HostedSessions.Idle), (Status(old), Status(sid)));
        Assert.Equal(("takt:planner", JsonRead.Str(Record(old)["cwd"])), (JsonRead.Str(Record(sid)["agent"]), JsonRead.Str(Record(sid)["cwd"])));
        Assert.Null(Task("a")["waits"]);
        Assert.Null(Task("a")["limit_hits"]);
        Assert.Equal(["claude-ffffffff"], ((JsonObject)Task("a")["api_retries"]!).Select(x => x.Key));
        Assert.Empty(Turns(to));

        // the wake is the first message of the new session: it brings the conversation
        string? note = null;
        void Spawning(string s) => note = HolderStart.Pending(Record(s))[0].Note;
        _codex.Spawning = Spawning;
        foreach (var fake in _fakes.Values)
        {
            fake.Spawning = Spawning;
        }

        var turns = Turns(from).Count;
        Assert.True(NewDispatcher().Wake(Task("a"), "planner", "go on with it", why: "nudge"));

        var turn = Assert.Single(Turns(to));
        Assert.Equal((sid, "go on with it", Model), (JsonRead.Str(turn["sid"]), JsonRead.Str(turn["prompt"]), JsonRead.Str(Record(sid)["model"])));
        Assert.Contains(Model, turn["launch"]!.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("сделать a", note, StringComparison.Ordinal);
        Assert.Equal(conversation, target.SessionId(sid));
        Assert.Equal(turns, Turns(from).Count);
        Assert.Equal(HostedSessions.Stopped, Status(old));
    }

    [Fact]
    public void The_window_of_the_role_and_not_of_the_old_session_goes_along()
    {
        SetConfig(new JsonObject { ["planner_context"] = 250_000 });
        var old = Planner();
        HostedSessions.Update(old, r =>
        {
            r["window"] = 150_000;
            r["window_source"] = "session";
        });

        var record = Record(Move(old, _fakes["claude"], model: null)); // a claude has a window of its own

        Assert.Equal((250_000L, 250_000L, "planner_context"),
            (JsonRead.Int(record["window"]), JsonRead.Int(record["window_default"]), JsonRead.Str(record["window_setting"])));
        Assert.Equal("planner_cache_ttl", JsonRead.AsString(record["cache_setting"]));
        Assert.Equal(250_000, JsonRead.Int(Last("a", "planner")["window"]));
        Assert.False(Last("a", "planner").ContainsKey("model"));
    }

    [Fact]
    public void A_planner_that_did_the_task_itself_moves_in_both_roles()
    {
        var old = Planner();
        var t = Task("a");
        t["self_executed"] = true;
        t["sessions"]!["worker"] = new JsonArray(Last("a", "planner").DeepClone());
        Store.SaveTask(t);

        var sid = Move(old, task: "a");

        Assert.Equal((sid, sid), (Sid("a", "planner"), Sid("a", "worker")));
    }

    [Fact]
    public void A_planner_under_a_newer_worker_leaves_the_worker_alone()
    {
        var old = Planner();
        Report("a", "planner", "delegate", summary: "поручаю");
        Tick();
        var worker = Sid("a", "worker");
        Assert.NotEqual(old, worker);

        var sid = Move(old);

        Assert.Equal((sid, worker), (Sid("a", "planner"), Sid("a", "worker")));
        Assert.Equal(HostedSessions.Idle, Status(worker));
    }

    [Fact]
    public void An_interactive_session_keeps_its_agent()
    {
        var old = Planner("live", new JsonObject { ["kind"] = "session" });

        var sid = Move(old);

        Assert.Equal(sid, Sid("live", "worker"));
        Assert.Equal("takt:session", JsonRead.Str(Record(sid)["agent"]));
    }

    [Fact]
    public void The_usage_of_both_sessions_counts_for_the_task()
    {
        // the usage of Claude Code comes from its own transcripts, which a fake does not write: count two other CLIs
        var first = Move(Planner());
        Cli(Next).Send(first, "go on", "panel");
        Tick();
        var before = Usage.TaskTokens(Task("a"));
        Assert.True(before > 0);

        var opencode = Cli(_fakes["opencode"]);
        opencode.Send(ChatMove.Project(Store, Cli(Next), opencode, first, null, null), "and on", "panel");
        Tick();

        Assert.Equal(2 * before, Usage.TaskTokens(Task("a"))); // each turn of the fakes costs the same
    }

    [Fact]
    public void A_move_during_a_limit_pause_lets_its_end_wake_the_new_session()
    {
        var old = Planner();
        Patch("a", new JsonObject { ["limit_stopped"] = new JsonObject { ["sid"] = old, ["role"] = "planner", ["at"] = Ago(5) } });
        var q = Store.Queue();
        q["pauses"] = new JsonObject { ["rate_limit"] = new JsonObject { ["at"] = Ago(5), ["until"] = Ago(-30) } };
        Store.SaveQueue(q);

        var sid = Move(old);
        Tick();
        Assert.Empty(Next.Turns);

        q = Store.Queue();
        q["pauses"]!["rate_limit"]!["until"] = Ago(1);
        Store.SaveQueue(q);
        Tick();

        var turn = Assert.Single(Next.Turns);
        Assert.Equal(sid, JsonRead.Str(turn["sid"]));
        Assert.Contains("лимит использования восстановился", JsonRead.Str(turn["prompt"]), StringComparison.Ordinal);
        Assert.Equal(HostedSessions.Stopped, Status(old));
    }

    // what a refused move must not change: the task, the coordinator mark and the old record
    private void Refused(string sid, string message, FakeAgentCli? to = null, HolderCli? own = null)
    {
        string Now() => string.Join('\n', new[] { Store.TaskPath("a"), Path.Combine(Store.Runs, "orchestrator_chat.json"), HostedSessions.RecordPath(sid) }
            .Select(p => File.Exists(p) ? File.ReadAllText(p) : "-"));
        var before = Now();

        var error = Assert.Throws<AiflowError>(() =>
            ChatMove.Project(Store, own ?? Cli(Old), Cli(to ?? Next), sid, Model, null, waitSeconds: 0.2));

        Assert.Contains(message, error.Message, StringComparison.Ordinal);
        Assert.Equal(before, Now());
        Assert.Empty(Next.Cli.Sessions());
    }

    [Fact]
    public void A_move_is_refused_while_the_chat_or_the_queue_is_busy()
    {
        var sid = Planner();
        HostedSessions.Update(sid, r => r["status"] = HostedSessions.Running);
        Refused(sid, "работает");
        HostedSessions.Update(sid, r =>
        {
            r["status"] = HostedSessions.Idle;
            HolderStart.SetPending(r, [new PendingMessage("m1", "later", "queue")]);
        });
        Refused(sid, "ждёт отправки");
        HostedSessions.Update(sid, r => HolderStart.SetPending(r, []));

        var pass = new FileLock(Path.Combine(Store.Runs, "tick.lock"));
        Assert.True(pass.Acquire());
        Refused(sid, "очередь занята");
        pass.Release();

        Next.Installed = false;
        Refused(sid, "opencode");
        Next.Installed = true;
        Move(sid); // and now it goes
    }

    [Theory]
    [InlineData("question")]
    [InlineData("permission")]
    public void A_move_succeeds_while_waiting_for_an_answer_and_clears_waits(string kind)
    {
        Old.KeepHolder = true;
        var old = Planner();
        HostedSessions.Update(old, r =>
        {
            r["status"] = HostedSessions.Waiting;
            r["waiting_for"] = new JsonObject { ["id"] = "ask_1", ["kind"] = kind, ["text"] = "Proceed?" };
        });
        Patch("a", new JsonObject { ["waits"] = new JsonObject { ["sid"] = old, ["role"] = "planner", ["kind"] = kind } });

        var sid = Move(old);

        Assert.NotEqual(old, sid);
        Assert.Equal(HostedSessions.Stopped, Status(old));
        Assert.Null(Record(old)["waiting_for"]);
        Assert.Null(Task("a")["waits"]);
        var close = Assert.Single(Old.Channel, c => JsonRead.AsString(c["cmd"]) == "close");
        Assert.Equal((true, true), ((bool)close["if_idle"]!, (bool)close["allow_waiting"]!));
    }

    [Fact]
    public void Only_the_current_session_of_a_role_can_move()
    {
        var first = Planner();
        var t = Task("a");
        var newer = Last("a", "planner").DeepClone();
        newer["id"] = "claude-ffffffff";
        ((JsonArray)t["sessions"]!["planner"]!).Add(newer);
        Store.SaveTask(t);

        Refused(first, "не ведёт работу");
    }

    [Fact]
    public void A_message_between_the_close_and_the_end_keeps_the_old_session()
    {
        Old.KeepHolder = true;
        var sid = Planner();
        var seams = Old.Seams with
        {
            Channel = (record, command) =>
            {
                var reply = Old.Seams.Channel!(record, command);
                HostedSessions.Update(sid, r => HolderStart.SetPending(r, [new PendingMessage("m1", "one more thing", "panel")]));
                return reply;
            },
        };
        var task = File.ReadAllText(Store.TaskPath("a"));

        Assert.Throws<AiflowError>(() => ChatMove.Project(Store, new PluginHolderCli(Store.Root, TestCliPlugins.ClaudeDescriptor(), seams, TestCliPlugins.FakeBridge.SessionBridge(() => true)), Cli(Next), sid, Model, null));

        Assert.Empty(Next.Cli.Sessions());
        Assert.Equal(task, File.ReadAllText(Store.TaskPath("a")));
        Assert.Equal(HostedSessions.Idle, Status(sid));
        Assert.Equal("one more thing", Assert.Single(HolderStart.Pending(Record(sid))).Text);
    }

    private JsonObject Mark() => (JsonObject)AiflowJson.Read(Path.Combine(Store.Runs, "orchestrator_chat.json"))!;

    [Fact]
    public void The_coordinator_opens_again_as_it_was_moved_until_a_setting_changes()
    {
        var (old, _) = Coordinator.Open(Store, Clis);
        Cli(Old).Send(old, "queue the login fix", "panel");
        var settings = Mark();

        var sid = Move(old);

        Assert.Equal((sid, sid), (JsonRead.Str(Mark()["sid"]), JsonRead.Str(Mark()["session_id"])));
        foreach (var key in new[] { "rev", "version", "model", "effort", "tool" })
        {
            Assert.True(JsonNode.DeepEquals(settings[key], Mark()[key]), key);
        }

        Assert.Equal(("takt:orchestrator", old), (JsonRead.Str(Record(sid)["agent"]), JsonRead.Str(Record(sid)["previous"])));
        Assert.Contains("takt status --intake-rules", JsonRead.Str(Record(sid)["instructions"]), StringComparison.Ordinal);
        Assert.Equal((sid, false), Coordinator.Open(Store, Clis));

        // both chats count for the project, also when nobody opened the chat after the move
        Cli(Next).Send(sid, "and the logout", "panel");
        var opencode = Cli(_fakes["opencode"]);
        var third = ChatMove.Project(Store, Cli(Next), opencode, sid, null, null);
        opencode.Send(third, "and the menu", "panel");
        Tick();
        var chats = Usage.CoordinatorSessions(Store);
        Assert.All(new[] { sid, third }, id => Assert.Contains(chats, c => JsonRead.AsString(c.Value?["sid"]) == id && JsonRead.Truthy(c.Value?["usage"])));

        SetConfig(new JsonObject { ["coordinator_model"] = "haiku" });
        var (fresh, started) = Coordinator.Open(Store, Clis);
        Assert.True(started);
        Assert.Equal("claude", HostedSessions.ToolOf(fresh));
        Assert.Equal(third, JsonRead.Str(Record(fresh)["previous"]));
    }

    [Fact]
    public void The_coordinator_that_is_not_the_current_one_does_not_move()
    {
        var (old, _) = Coordinator.Open(Store, Clis);
        Coordinator.Open(Store, Clis, fresh: true);

        Refused(old, "не ведёт работу");
    }

    [Fact]
    public void The_aiflow_coordinator_opens_again_as_it_was_moved_until_the_setting_changes()
    {
        var home = Env.AiflowHome;
        Env.Trust(home);
        var claude = new FakeAgentCli("claude", home);
        var opencode = new FakeAgentCli("opencode", home);
        var clis = new SessionClis([claude.Cli, opencode.Cli]);
        JsonObject HomeMark() => (JsonObject)AiflowJson.Read(Path.Combine(home, HomeCoordinator.MarkFile))!;
        string MoveHome(string from) => ChatMove.Home(home, Cli(claude), Cli(opencode), from, null, null, waitSeconds: 0.2);
        var (old, _) = HomeCoordinator.Open(home, clis);
        Cli(claude).Send(old, "why did the queue stop?", "panel");

        // refused: the mark stays
        var before = HomeMark().ToJsonString();
        HostedSessions.Update(old, r => r["status"] = HostedSessions.Running);
        Assert.Throws<AiflowError>(() => MoveHome(old));
        HostedSessions.Update(old, r => r["status"] = HostedSessions.Idle);
        var gate = new FileLock(Path.Combine(home, "coordinator_chat.lock"));
        Assert.True(gate.Acquire());
        Assert.Throws<AiflowError>(() => MoveHome(old));
        gate.Release();
        Assert.Equal((before, HostedSessions.Idle), (HomeMark().ToJsonString(), Status(old)));
        Assert.Empty(opencode.Cli.Sessions());

        var sid = MoveHome(old);

        Assert.Equal((sid, sid), (JsonRead.Str(HomeMark()["sid"]), JsonRead.Str(HomeMark()["session_id"])));
        Assert.Contains(AppFiles.Text(AppFiles.HomeSkill).Trim(), JsonRead.Str(Record(sid)["instructions"]), StringComparison.Ordinal);
        Assert.Throws<AiflowError>(() => MoveHome(old)); // it is not the chat any more
        Assert.Equal((sid, false), HomeCoordinator.Open(home, clis));
        opencode.Cli.Stop(sid);
        Assert.Equal((sid, true), HomeCoordinator.Open(home, clis)); // the same chat, on its CLI
        Assert.Equal((sid, false), HomeCoordinator.Open(home, clis));
        Assert.Empty(opencode.Turns); // the first message still has to bring the conversation

        AiflowJson.Write(Path.Combine(home, "config.json"), new JsonObject { ["coordinator_tool"] = "opencode" });
        var (fresh, _) = HomeCoordinator.Open(home, clis);
        Assert.NotEqual(sid, fresh);
        Assert.Equal((fresh, false), HomeCoordinator.Open(home, clis));
    }
}
