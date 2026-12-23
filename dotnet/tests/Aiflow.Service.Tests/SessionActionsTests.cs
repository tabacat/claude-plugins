using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;
using Aiflow.Service.Actions;
using Aiflow.Service.Sessions;
using Aiflow.Tools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Service.Tests;

/// <summary>The panel actions on a session in a holder and the feed of its events, with a fake holder channel.</summary>
public sealed class SessionActionsTests : PanelCase
{
    private const string Sid = "opencode-0000abcd";
    private const long HolderPid = 4242;

    private readonly List<JsonObject> _channel = [];

    private IReadOnlyDictionary<string, ActionHandler> Handlers() =>
        PanelActions.Handlers(new PanelContext(Seams, new LocalProjects(() => [Root], Clock))
        {
            HostedSeams = new HostedSeams
            {
                Alive = pid => pid == HolderPid,
                Channel = (_, command) =>
                {
                    _channel.Add(command);
                    return new JsonObject { ["ok"] = JsonRead.AsString(command["cmd"]) != "answer" || JsonRead.AsString(command["ask_id"]) == "per_1" };
                },
            },
        });

    private (int Status, JsonObject Body) Call(string action, JsonObject value) =>
        Handlers()[action](null, new JsonObject { ["action"] = action, ["project"] = "~home", ["value"] = value }, "local");

    private static void Session(string status, bool live = true) => HostedSessions.Write(new JsonObject
    {
        ["sid"] = Sid,
        ["tool"] = "opencode",
        ["runner"] = HolderCli.Runner,
        ["format"] = HolderEvents.Format,
        ["status"] = status,
        ["holder"] = live ? new JsonObject { ["pid"] = HolderPid, ["channel"] = "x", ["token"] = "t" } : null,
        ["compact"] = true,
        ["window_default"] = 200_000,
        ["window_setting"] = "worker_context",
    });

    private static JsonObject Row(long seq, string kind, string? id = null, string? text = null) => new()
    {
        ["v"] = 1,
        ["seq"] = seq,
        ["at"] = "2026-12-01T10:00:00Z",
        ["turn"] = 1,
        ["kind"] = kind,
        ["id"] = id,
        ["text"] = text,
    };

    [Fact]
    public void Send_answer_and_interrupt_go_to_the_live_holder_of_the_session()
    {
        Session(HostedSessions.Running);

        Assert.Equal(200, Call("session_send", new JsonObject { ["sid"] = Sid, ["text"] = "also check the tests" }).Status);
        Assert.Equal(200, Call("session_answer", new JsonObject { ["sid"] = Sid, ["ask_id"] = "per_1", ["reply"] = "always" }).Status);
        Assert.Equal(409, Call("session_answer", new JsonObject { ["sid"] = Sid, ["ask_id"] = "per_9", ["reply"] = "once" }).Status);
        Assert.Equal(200, Call("session_interrupt", new JsonObject { ["sid"] = Sid }).Status);

        Assert.Equal(["send", "answer", "answer", "interrupt"], _channel.Select(c => JsonRead.Str(c["cmd"])));
        Assert.Equal(("also check the tests", "panel"), (JsonRead.Str(_channel[0]["text"]), JsonRead.Str(_channel[0]["source"])));
        Assert.Equal("always", JsonRead.Str(_channel[1]["reply"]));

        // continue is for a session whose holder is gone; a running one refuses it
        Assert.Equal(409, Call("session_continue", new JsonObject { ["sid"] = Sid }).Status);
    }

    private static JsonObject Message(string id, string source = "panel") => new() { ["id"] = id, ["text"] = "text " + id, ["source"] = source };

    [Fact]
    public void A_waiting_message_is_taken_back_from_the_live_holder()
    {
        Session(HostedSessions.Running);
        HostedSessions.Update(Sid, r =>
        {
            r["queued"] = new JsonArray(Message("m1"));
            r["pending"] = new JsonArray(Message("m2"));
        });
        // only what waits in the holder: the other one is on its way to the agent
        Assert.Equal(["m1"], ((JsonArray)new SessionFeed().Status(Sid)!["queued"]!).Select(m => JsonRead.Str(m!["id"])));

        Assert.Equal(200, Call("session_unsend", new JsonObject { ["sid"] = Sid, ["id"] = "m1" }).Status);
        Assert.Equal(("unsend", "m1"), (JsonRead.Str(_channel[0]["cmd"]), JsonRead.Str(_channel[0]["id"])));
    }

    [Fact]
    public void Without_a_holder_a_waiting_message_leaves_the_record()
    {
        Session(HostedSessions.Idle, live: false);
        HostedSessions.Update(Sid, r =>
        {
            r["queued"] = new JsonArray(Message("m1"));
            r["pending"] = new JsonArray(Message("m2"), Message("m3", "queue"));
        });
        Assert.Equal(["m1", "m2"], ((JsonArray)new SessionFeed().Status(Sid)!["queued"]!).Select(m => JsonRead.Str(m!["id"])));

        var (code, body) = Call("session_unsend", new JsonObject { ["sid"] = Sid, ["id"] = "m2" });
        Assert.Equal((200, "text m2"), (code, JsonRead.Str(body["text"])));
        foreach (var id in new[] { "m2", "m3", "" })
        {
            Assert.Equal(409, Call("session_unsend", new JsonObject { ["sid"] = Sid, ["id"] = id }).Status);
        }

        Assert.Equal(["m3"], HolderStart.Pending(HostedSessions.Read(Sid)!).Select(m => m.Id));
        Assert.Empty(_channel);
    }

    [Fact]
    public void A_claude_session_in_a_holder_opens_by_its_id()
    {
        const string claude = "claude-0000abcd";
        Session(HostedSessions.Idle);
        var record = HostedSessions.Read(Sid)!;
        record["sid"] = claude;
        record["tool"] = "claude";
        HostedSessions.Write(record);

        Assert.Equal(200, Call("session_send", new JsonObject { ["sid"] = claude, ["text"] = "why is it blocking?" }).Status);

        Assert.Equal("why is it blocking?", JsonRead.Str(Assert.Single(_channel)["text"]));
        Assert.Equal(HostedSessions.Idle, JsonRead.Str(new SessionFeed().Status(claude)!["status"]));
    }

    [Fact]
    public void A_message_to_a_session_in_a_worktree_needs_the_trust_of_the_main_checkout_only()
    {
        const string claude = "claude-0000abcd";
        var worktree = Directory.CreateDirectory(Path.Combine(Root, ".claude", "worktrees", "a")).FullName;
        Session(HostedSessions.Idle, live: false);
        var record = HostedSessions.Read(Sid)!;
        record["sid"] = claude;
        record["tool"] = "claude";
        record["root"] = Root;
        record["cwd"] = worktree;
        HostedSessions.Write(record);
        var exe = Path.Combine(worktree, "claude.exe");
        File.WriteAllText(exe, string.Empty);
        var handlers = PanelActions.Handlers(new PanelContext(Seams, new LocalProjects(() => [Root], Clock))
        {
            HostedSeams = new HostedSeams
            {
                Aiflow = () => null, // the check after the trust: no process starts here
                Which = name => name == "claude" ? exe : null,
                Run = (cmd, _, _, _) => new ProcessResult(cmd, 0, "2.1.354 (Claude Code)", string.Empty),
            },
        });
        string Refusal()
        {
            var value = new JsonObject { ["sid"] = claude, ["text"] = "go on" };
            var (status, body) = handlers["session_send"](null, new JsonObject { ["action"] = "session_send", ["value"] = value }, "local");
            Assert.Equal(409, status);
            return body.ToJsonString();
        }

        var untrusted = Refusal();
        Assert.Contains("workspace not trusted", untrusted, StringComparison.Ordinal);
        Assert.DoesNotContain("worktrees", untrusted, StringComparison.Ordinal);

        File.WriteAllText(Path.Combine(ClaudeTrust.ProfileDirectory!, ".claude.json"),
            new JsonObject { ["projects"] = new JsonObject { [Root] = new JsonObject { ["hasTrustDialogAccepted"] = true } } }.ToJsonString());
        Assert.DoesNotContain("workspace not trusted", Refusal(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_bad_or_unknown_session_is_refused_without_a_command()
    {
        Session(HostedSessions.Idle);

        Assert.Equal(400, Call("session_send", new JsonObject { ["sid"] = "../x", ["text"] = "hi" }).Status);
        Assert.Equal(404, Call("session_send", new JsonObject { ["sid"] = "opencode-ffffffff", ["text"] = "hi" }).Status);
        Assert.Equal(400, Call("session_send", new JsonObject { ["sid"] = Sid, ["text"] = "  " }).Status);
        Assert.Equal(400, Call("session_answer", new JsonObject { ["sid"] = Sid }).Status);
        HostedSessions.Write(new JsonObject { ["sid"] = "custom-mycli-0000abcd", ["tool"] = "custom-mycli", ["status"] = HostedSessions.Idle });
        Assert.Equal(400, Call("session_send", new JsonObject { ["sid"] = "custom-mycli-0000abcd", ["text"] = "hi" }).Status); // no holder
        Assert.Empty(_channel);
    }

    [Fact]
    public void The_panel_does_not_write_to_a_reviewer_session()
    {
        Session(HostedSessions.Idle);
        var record = HostedSessions.Read(Sid)!;
        record["launch_fixed"] = true;
        record["launch"] = new JsonObject();
        HostedSessions.Write(record);

        foreach (var (action, value) in new (string, JsonObject)[]
        {
            ("session_send", new() { ["text"] = "hi" }),
            ("session_answer", new() { ["ask_id"] = "per_1", ["reply"] = "once" }),
            ("session_interrupt", []),
            ("session_continue", []),
            ("session_window", new() { ["tokens"] = 150_000 }),
            ("session_unsend", new() { ["id"] = "m1" }),
        })
        {
            value["sid"] = Sid;
            Assert.Equal(409, Call(action, value).Status);
        }

        Assert.Empty(_channel);
        Assert.Null(HostedSessions.Read(Sid)!["window"]);
    }

    [Fact]
    public void The_compaction_threshold_goes_to_the_live_holder_or_into_the_record()
    {
        Session(HostedSessions.Idle);
        var (code, body) = Call("session_window", new JsonObject { ["sid"] = Sid, ["tokens"] = 150_000 });
        Assert.Equal((200, Sid, 150_000L), (code, JsonRead.Str(body["sid"]), JsonRead.Int(body["window"])));
        var command = Assert.Single(_channel);
        Assert.Equal(("window", 150_000L), (JsonRead.Str(command["cmd"]), JsonRead.Int(command["tokens"])));
        Assert.Null(HostedSessions.Read(Sid)!["window"]); // the holder writes its own record

        // the holder is down: the record keeps it for the next one
        Session(HostedSessions.Stopped, live: false);
        Assert.Equal(200, Call("session_window", new JsonObject { ["sid"] = Sid, ["tokens"] = 100_000 }).Status);
        Assert.Single(_channel);
        var record = HostedSessions.Read(Sid)!;
        Assert.Equal((100_000L, "session"), (JsonRead.Int(record["window"]), JsonRead.Str(record["window_source"])));
    }

    [Fact]
    public void A_threshold_out_of_range_or_for_a_session_that_does_not_compact_is_refused()
    {
        Session(HostedSessions.Idle);
        foreach (var tokens in new JsonNode?[] { 99_999, 1_000_001, "many", null })
        {
            Assert.Equal(400, Call("session_window", new JsonObject { ["sid"] = Sid, ["tokens"] = tokens }).Status);
        }

        HostedSessions.Update(Sid, r => r["compact"] = false);
        Assert.Equal(409, Call("session_window", new JsonObject { ["sid"] = Sid, ["tokens"] = 200_000 }).Status);
        HostedSessions.Write(new JsonObject { ["sid"] = "custom-mycli-0000abcd", ["tool"] = "custom-mycli", ["status"] = HostedSessions.Idle });
        Assert.Equal(400, Call("session_window", new JsonObject { ["sid"] = "custom-mycli-0000abcd", ["tokens"] = 200_000 }).Status); // no holder
        Assert.Empty(_channel);
    }

    [Fact]
    public void The_status_carries_the_threshold_in_force_and_its_default()
    {
        Session(HostedSessions.Idle);
        var feed = new SessionFeed();

        var status = feed.Status(Sid)!;
        Assert.Equal((200_000L, 200_000L, "worker_context"), (JsonRead.Int(status["window"]), JsonRead.Int(status["window_default"]), JsonRead.Str(status["window_setting"])));
        Assert.Equal((true, false), ((bool)status["compact"]!, (bool)status["compacting"]!));

        HostedSessions.Update(Sid, r =>
        {
            r["window"] = 150_000;
            r["compacting"] = true;
        });
        status = feed.Status(Sid)!;
        Assert.Equal((150_000L, 200_000L, true), (JsonRead.Int(status["window"]), JsonRead.Int(status["window_default"]), (bool)status["compacting"]!));
    }

    [Fact]
    public void Files_of_a_message_go_to_the_task_folder_and_their_paths_into_the_text()
    {
        Session(HostedSessions.Idle);
        Add("a", new JsonObject { ["sessions"] = JsonNode.Parse($$"""{"worker": [{"id": "{{Sid}}"}]}""") });
        var data = Convert.ToBase64String("hello"u8.ToArray());
        JsonArray Files() => [new JsonObject { ["name"] = "..\\notes.txt", ["data"] = data }];
        (int Status, JsonObject Body) Send(JsonObject value, string project) =>
            Handlers()["session_send"](null, new JsonObject { ["action"] = "session_send", ["project"] = project, ["value"] = value }, "local");

        Assert.Equal(200, Send(new JsonObject { ["sid"] = Sid, ["text"] = "see the file", ["task"] = "a", ["files"] = Files() }, Key).Status);
        // empty text with files is a message; the same name does not overwrite the first file
        Assert.Equal(200, Send(new JsonObject { ["sid"] = Sid, ["text"] = "", ["task"] = "a", ["files"] = Files() }, Key).Status);

        var folder = Aiflow.Queue.TaskControl.TaskFilesDir(Store, "a");
        var first = Path.Combine(folder, "notes.txt");
        var second = Path.Combine(folder, "notes (2).txt");
        Assert.Equal("hello", File.ReadAllText(first));
        Assert.True(File.Exists(second));
        Assert.Equal($"see the file\n\nAttached: {first}", JsonRead.Str(_channel[0]["text"]));
        Assert.Equal($"Attached: {second}", JsonRead.Str(_channel[1]["text"]));

        // a session of no task of the project (a coordinator chat): the files of the session in the aiflow home
        Assert.Equal(200, Send(new JsonObject { ["sid"] = Sid, ["text"] = "x", ["task"] = "other", ["files"] = Files() }, Key).Status);
        Assert.Equal($"x\n\nAttached: {Path.Combine(AiflowPaths.Home(), "sessions", "files", Sid, "notes.txt")}", JsonRead.Str(_channel[2]["text"]));

        // bad base64 and a file over the limit are refused before anything is sent
        Assert.Equal(400, Send(new JsonObject { ["sid"] = Sid, ["files"] = new JsonArray(new JsonObject { ["name"] = "a", ["data"] = "%%%" }) }, Key).Status);
        var big = Convert.ToBase64String(new byte[(50 << 20) + 1]);
        Assert.Equal(400, Send(new JsonObject { ["sid"] = Sid, ["files"] = new JsonArray(new JsonObject { ["name"] = "a", ["data"] = big }) }, Key).Status);
        Assert.Equal(3, _channel.Count);
    }

    [Fact]
    public void The_feed_gives_the_history_by_part_and_every_line_after_a_seq()
    {
        Session(HostedSessions.Waiting);
        HostedSessions.Update(Sid, r => r["waiting_for"] = new JsonObject { ["id"] = "per_1", ["text"] = "Run rm?" });
        var rows = new[] { Row(1, "turn_start"), Row(2, "text", "x1", "wor"), Row(3, "text", "x1", "words") };
        File.WriteAllText(HostedSessions.EventLog(Sid), string.Concat(rows.Select(r => AiflowJson.Line(r) + "\n")) + "{\"v\":1,\"seq\":4");
        var feed = new SessionFeed();

        var history = feed.Events(Sid, 0)!;
        Assert.Equal([1L, 3L], history.Select(e => JsonRead.Int(e["seq"]) ?? 0));
        Assert.Equal("words", JsonRead.Str(history[^1]["text"]));
        Assert.Equal([3L], feed.Events(Sid, 2)!.Select(e => JsonRead.Int(e["seq"]) ?? 0)); // the torn last line waits
        Assert.Empty(feed.Events(Sid, 3)!);

        var status = feed.Status(Sid)!;
        Assert.Equal((HostedSessions.Waiting, "Run rm?", true), (JsonRead.Str(status["status"]), JsonRead.Str(status["waiting_for"]!["text"]), (bool)status["live"]!));
        Assert.Null(feed.Events("opencode-ffffffff", 0));
        Assert.Null(feed.Events("../x", 0));
    }
}
