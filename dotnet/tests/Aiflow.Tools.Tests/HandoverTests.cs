using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Tools.Tests;

/// <summary>A chat that goes on in a session of another CLI: the text of its conversation, the new record, the first message.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class HandoverTests : IDisposable
{
    private const string Old = "claude-0000abcd";

    private readonly TempEnv _env = new();
    private readonly string _root;
    private readonly CliRegistry _savedRegistry;
    private readonly FakeAgentCli _from;
    private readonly FakeAgentCli _to;

    // the note of the first message of each start of the new agent
    private readonly List<string?> _notes = [];

    public HandoverTests()
    {
        _savedRegistry = CliRegistry.Current;
        CliRegistry.Current = TestCliPlugins.DefaultRegistry();
        _root = Path.Combine(_env.Dir, "repo");
        Directory.CreateDirectory(_root);
        _from = new FakeAgentCli("claude", _root) { Tracked = false };
        _to = new FakeAgentCli("opencode", _root)
        {
            Spawning = sid => _notes.AddRange(HolderStart.Pending(HostedSessions.Read(sid)!).Select(m => m.Note)),
        };
    }

    public void Dispose()
    {
        CliRegistry.Current = _savedRegistry;
        _env.Dispose();
    }

    private HolderCli From => (HolderCli)_from.Cli;

    private HolderCli To => (HolderCli)_to.Cli;

    private static JsonObject Record(string sid) => HostedSessions.Read(sid)!;

    // the old session with these events, each { kind, turn, ... }
    private static JsonObject Talk(string sid, params JsonObject[] events)
    {
        HostedSessions.Write(new JsonObject
        {
            ["sid"] = sid,
            ["tool"] = HostedSessions.ToolOf(sid),
            ["runner"] = HolderCli.Runner,
            ["format"] = HolderEvents.Format,
            ["status"] = HostedSessions.Idle,
        });
        var seq = 0;
        File.WriteAllText(HostedSessions.EventLog(sid), string.Concat(events.Select(e =>
        {
            var row = (JsonObject)e.DeepClone();
            row["v"] = 1;
            row["seq"] = ++seq;
            row["turn"] ??= 1;
            return AiflowJson.Line(row) + "\n";
        })));
        return Record(sid);
    }

    private static JsonObject E(string json) => (JsonObject)JsonNode.Parse(json)!;

    private static JsonObject User(string text, int turn = 1, string source = "panel") =>
        new() { ["kind"] = "user", ["id"] = "u" + turn, ["turn"] = turn, ["text"] = text, ["source"] = source };

    private static JsonObject Said(string text, int turn = 1) => new() { ["kind"] = "text", ["id"] = "x" + turn, ["turn"] = turn, ["text"] = text };

    private static string Text(params JsonObject[] events) => Handover.Text(Talk(Old, events), HostedSessions.Events(Old));

    [Fact]
    public void The_text_has_what_was_said_and_done_without_the_output_of_the_tools()
    {
        var text = Text(
            User("Fix the login", source: "queue"),
            E("""{"kind":"reasoning","id":"r1","text":"secret thought"}"""),
            Said("Looking into it."),
            E("""{"kind":"tool","id":"t1","name":"shell","title":"npm test","status":"running"}"""),
            E("""{"kind":"tool","id":"t1","name":"shell","title":"npm test","status":"done","output":"812 passed","input":{"command":"npm test"}}"""),
            E("""{"kind":"tool","id":"t2","name":"edit","title":"src/login.ts","status":"error","diff":[{"path":"src/login.ts","patch":"+const token"}]}"""),
            E("""{"kind":"ask","id":"q1","ask_kind":"question","text":"Which one?","questions":[{"text":"Which store?","options":["redis","file"]}]}"""),
            E("""{"kind":"answer","ask_id":"q1","reply":["redis"],"text":"the shared one"}"""),
            E("""{"kind":"plan","id":"p1","entries":[{"content":"Add a test","status":"pending"}]}"""),
            User("And the logout?", 2));

        Assert.Contains("## Queue\n\nFix the login", text, StringComparison.Ordinal);
        Assert.Contains("## Agent\n\nLooking into it.", text, StringComparison.Ordinal);
        Assert.Contains("- shell: npm test (done)\n- edit: src/login.ts (failed)", text, StringComparison.Ordinal);
        Assert.Contains("Which store? [redis | file]", text, StringComparison.Ordinal);
        Assert.Contains("Answered: redis; the shared one", text, StringComparison.Ordinal);
        Assert.Contains("- Add a test (pending)", text, StringComparison.Ordinal);
        Assert.EndsWith("## User\n\nAnd the logout?", text, StringComparison.Ordinal);
        foreach (var kept in new[] { "secret thought", "812 passed", "const token", "not finished" })
        {
            Assert.DoesNotContain(kept, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void What_the_agent_was_made_to_forget_is_left_out()
    {
        var text = Text(
            User("first"), Said("one"),
            User("wrong", 2), Said("on it", 2),
            E("""{"kind":"turn_start","turn":3,"replaces":2,"rewound":true}"""), User("right", 3), Said("done", 3),
            // a correction: the agent still has the message before it
            E("""{"kind":"turn_start","turn":4,"replaces":3,"rewound":false}"""), User("also this", 4));

        Assert.DoesNotContain("wrong", text, StringComparison.Ordinal);
        Assert.DoesNotContain("on it", text, StringComparison.Ordinal);
        foreach (var kept in new[] { "first", "one", "right", "done", "also this" })
        {
            Assert.Contains(kept, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_lines_of_a_session_from_before_the_holder_are_read_too()
    {
        const string sid = "opencode-0000beef";
        var old = Talk(sid);
        File.WriteAllText(HostedSessions.EventLog(sid), string.Concat(new[]
        {
            E("""{"aiflow":"turn","model":"m","prompt_at":"2026-11-01T10:00:00Z","prompt":"start here"}"""),
            E("""{"type":"text","sessionID":"ses_1","part":{"type":"text","text":"old answer"}}"""),
            E("""{"v":1,"seq":1,"turn":2,"kind":"user","id":"u2","text":"go on","source":"panel"}"""),
        }.Select(r => AiflowJson.Line(r) + "\n")));

        var text = Handover.Text(old, HostedSessions.Events(sid));

        Assert.True(text.IndexOf("old answer", StringComparison.Ordinal) is > 0 and var answer
            && answer < text.IndexOf("go on", StringComparison.Ordinal), text);
    }

    // the session of `to` that goes on with the chat of `sid`
    private static string Receive(HolderCli to, string sid, LaunchSpec? spec = null)
    {
        var (next, error) = to.Receive(Record(sid), spec ?? new LaunchSpec { Name = "chat" });
        Assert.Equal(string.Empty, error);
        return next!;
    }

    private string Moved(params JsonObject[] events)
    {
        Talk(Old, events.Length > 0 ? events : [User("remember the word plover"), Said("I will.")]);
        return Receive(To, Old);
    }

    [Theory]
    [InlineData("opencode")]
    [InlineData("claude")]
    [InlineData("codex")]
    public void The_new_record_is_that_of_a_launch_but_nothing_runs(string tool)
    {
        _env.Trust(_root);
        var old = Old;
        var spawned = new List<string>();
        var cli = tool == "codex"
            ? new FakeCodex(_root) { Spawning = spawned.Add }.Cli
            : (HolderCli)new FakeAgentCli(tool, _root) { Tracked = false, Spawning = spawned.Add }.Cli;
        var spec = new LaunchSpec
        {
            Agent = "aiflow:worker",
            Name = "worker: a",
            Cwd = _env.Dir,
            Mode = "auto",
            System = "the rules of the chat",
            Dirs = [_env.Dir],
            Window = 300_000,
            WindowDefault = 300_000,
            WindowSetting = "worker_context",
        };
        var launched = Record(cli.Launch(spec with { Prompt = "go" }).Sid!);
        Assert.Single(spawned);
        Talk(old, User("hello"));

        var record = Record(Receive(cli, old, spec with { Model = "openai/gpt-5", Effort = "high" }));

        Assert.Single(spawned);
        Assert.Equal(HostedSessions.Idle, JsonRead.Str(record["status"]));
        Assert.Null(record["holder"]);
        foreach (var key in new[] { "tool", "root", "cwd", "name", "agent", "runner", "format", "mode", "dirs", "window", "window_default", "window_setting" })
        {
            Assert.True(JsonNode.DeepEquals(launched[key], record[key]), key);
        }

        Assert.Contains("the rules of the chat", JsonRead.Str(record["instructions"]), StringComparison.Ordinal);
        Assert.Equal(launched["thread_id"] is null || tool != "claude", record["thread_id"] is null); // Claude Code gets its id from aiflow
        Assert.Equal(("openai/gpt-5", "high", "session", old),
            (JsonRead.Str(record["model"]), JsonRead.Str(record["effort"]), JsonRead.Str(record["model_source"]), JsonRead.Str(record["previous"])));
        Assert.Contains("hello", File.ReadAllText(JsonRead.Str(record["handover"]!["path"])), StringComparison.Ordinal);
    }

    [Fact]
    public void A_second_move_takes_the_whole_chat_along()
    {
        var second = Moved();
        To.Send(second, "and the word heron", "panel");

        var third = Receive(From, second);

        var text = File.ReadAllText(JsonRead.Str(Record(third)["handover"]!["path"]));
        Assert.True(text.IndexOf("plover", StringComparison.Ordinal) < text.IndexOf("heron", StringComparison.Ordinal), text);
        Assert.Equal(second, JsonRead.Str(Record(third)["previous"]));

        // nobody wrote to it: the feed of the next one shows the chat before it
        var fourth = Receive(To, Receive(From, second));
        Assert.Equal(second, JsonRead.Str(Record(fourth)["previous"]));
        Assert.Contains("heron", File.ReadAllText(JsonRead.Str(Record(fourth)["handover"]!["path"])), StringComparison.Ordinal);
    }

    [Fact]
    public void A_chat_without_a_word_takes_nothing_along()
    {
        Talk(Old);
        var sid = Receive(To, Old);
        Assert.Null(Record(sid)["handover"]);
        Assert.Null(Record(sid)["previous"]);

        To.Send(sid, "hello", "panel");
        Assert.Null(Assert.Single(_notes));
    }

    [Theory]
    [InlineData("panel")]
    [InlineData("queue")]
    public void The_first_message_brings_the_conversation_and_the_second_does_not(string source)
    {
        var sid = Moved();

        // no turn, no holder: opened again by the panel or by the queue, the session only waits
        Assert.Equal(sid, To.Continue(sid).Sid);
        Assert.Equal(sid, To.Resume(sid, null, new LaunchSpec { Name = "chat" }).Sid);
        Assert.Empty(_to.Turns);

        Assert.Equal(sid, source == "queue" ? To.Resume(sid, "which word?", new LaunchSpec { Name = "chat" }).Sid : To.Send(sid, "which word?", source).Sid);
        var note = Assert.Single(_notes)!;
        Assert.Contains("remember the word plover", note, StringComparison.Ordinal);
        Assert.Contains("Claude Code", note, StringComparison.Ordinal);
        Assert.Contains(JsonRead.Str(Record(sid)["handover"]!["path"]), note, StringComparison.Ordinal);
        // the feed has the message only
        Assert.DoesNotContain(HostedSessions.Events(sid), e => JsonRead.Str(e["text"]).Contains("plover", StringComparison.Ordinal));

        To.Send(sid, "thanks", "panel");
        Assert.Equal(2, _notes.Count);
        Assert.Null(_notes[1]);
        Assert.Null(Record(sid)["handover"]);
    }

    [Fact]
    public void Until_the_agent_has_answered_each_start_brings_the_conversation_again()
    {
        var sid = Moved();
        _to.FailSpawn = true;
        Assert.Null(To.Send(sid, "one", "panel").Sid);
        _to.FailSpawn = false;
        _to.FailTurn = true; // the agent took the message and failed without a word
        To.Send(sid, "two", "panel");
        _to.FailTurn = false;
        To.Send(sid, "three", "panel");
        To.Send(sid, "four", "panel");

        Assert.Equal([true, true, true, false], _notes.Select(n => n?.Contains("plover", StringComparison.Ordinal) == true));
    }

    [Fact]
    public void Two_messages_of_one_start_bring_the_conversation_once()
    {
        var sid = Moved();
        _to.Opening = true;
        To.Send(sid, "one", "panel");
        To.Send(sid, "two", "queue");

        Assert.Equal([true, false], HolderStart.Pending(Record(sid)).Select(m => m.Note is not null));

        // the holder died before the agent took them: the next start has them all, still with one note
        _to.Opening = false;
        _to.Die(JsonRead.Int(Record(sid)["starting"]!["pid"])!.Value, 1);
        _notes.Clear();
        To.Send(sid, "three", "panel");
        Assert.Equal([true, false, false], _notes.Select(n => n is not null));
    }

    [Fact]
    public void A_rewind_of_the_first_turn_brings_the_conversation_again()
    {
        var sid = Moved();
        To.Send(sid, "which word?", "panel");
        HostedSessions.Update(sid, r => r["edit"] = new JsonObject { ["turn"] = 1, ["ref"] = "msg_1" });

        Assert.Equal(sid, To.Edit(sid, 1, "which bird?").Sid);

        Assert.Equal(2, _notes.Count);
        Assert.Contains("plover", _notes[1], StringComparison.Ordinal);
        Assert.Contains("still on disk", _notes[1], StringComparison.Ordinal); // with what the rewind itself has to say
    }

    [Fact]
    public void A_long_conversation_goes_in_its_end_with_the_path_of_the_rest()
    {
        var line = new string('w', 99);
        var sid = Moved(User("the very first word"), Said(string.Join('\n', Enumerable.Repeat(line, 700))), User("the last word", 2));

        To.Send(sid, "go on", "panel");

        var note = Assert.Single(_notes)!;
        var path = JsonRead.Str(Record(sid)["handover"]!["path"]);
        Assert.InRange(note.Length, Handover.NoteChars - 200, Handover.NoteChars + 2000);
        Assert.Contains($"all of it is in {path}", note, StringComparison.Ordinal);
        Assert.Contains("the last word", note, StringComparison.Ordinal);
        Assert.DoesNotContain("the very first word", note, StringComparison.Ordinal);
        Assert.Contains("<conversation>\n" + line + "\n", note, StringComparison.Ordinal); // from the start of a line
        Assert.Contains("the very first word", File.ReadAllText(path), StringComparison.Ordinal);
    }

    [Fact]
    public void A_session_leaves_only_when_it_rests_and_no_message_waits()
    {
        _env.Trust(_root);
        _from.KeepHolder = true;
        var sid = From.Launch(new LaunchSpec { Name = "chat", Prompt = "go" }).Sid!;
        Assert.Null(From.LeaveError(sid));
        Assert.NotNull(From.Retire(sid)); // its holder still runs
        Assert.Null(From.CloseToLeave(sid, "moved"));

        // a message came between the close and the end: the session goes on
        HostedSessions.Update(sid, r => HolderStart.SetPending(r, [new PendingMessage("m1", "wait", "queue")]));
        Assert.NotNull(From.LeaveError(sid));
        Assert.NotNull(From.Retire(sid));
        Assert.Equal(HostedSessions.Idle, JsonRead.Str(Record(sid)["status"]));
        Assert.Single(HolderStart.Pending(Record(sid)));

        HostedSessions.Update(sid, r => HolderStart.SetPending(r, []));
        Assert.Null(From.Retire(sid));
        Assert.Equal(HostedSessions.Stopped, JsonRead.Str(Record(sid)["status"]));

        HostedSessions.Update(sid, r => r["status"] = HostedSessions.Running);
        Assert.NotNull(From.LeaveError(sid));
        Assert.NotNull(From.LeaveError("cursor-ffffffff"));
    }

    [Fact]
    public void A_waiting_session_can_leave_with_allow_waiting_while_edit_stays_blocked()
    {
        _env.Trust(_root);
        _from.KeepHolder = true;
        var sid = From.Launch(new LaunchSpec { Name = "chat", Prompt = "go" }).Sid!;
        HostedSessions.Update(sid, r =>
        {
            r["status"] = HostedSessions.Waiting;
            r["waiting_for"] = new JsonObject { ["id"] = "q1", ["kind"] = "question", ["text"] = "Which?" };
            r["edit"] = new JsonObject { ["turn"] = 1, ["ref"] = "msg_1" };
        });

        Assert.Null(From.Edit(sid, 1, "changed").Sid);
        Assert.DoesNotContain(_from.Channel, c => JsonRead.AsString(c["cmd"]) == "close");

        Assert.Null(From.LeaveError(sid));
        Assert.Null(From.CloseToLeave(sid, "moved"));
        var close = Assert.Single(_from.Channel, c => JsonRead.AsString(c["cmd"]) == "close");
        Assert.Equal((true, true), ((bool)close["if_idle"]!, (bool)close["allow_waiting"]!));

        Assert.Null(From.Retire(sid));
        Assert.Equal(HostedSessions.Stopped, JsonRead.Str(Record(sid)["status"]));
        Assert.Null(Record(sid)["waiting_for"]);
    }
}
