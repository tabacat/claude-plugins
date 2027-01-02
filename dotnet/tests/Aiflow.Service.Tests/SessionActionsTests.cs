using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;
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

    // what the holder does with `close`: by default it agrees and has left the record at once
    private Func<JsonObject> _onClose = () =>
    {
        HostedSessions.Update(Sid, r => r["holder"] = null);
        return new JsonObject { ["ok"] = true };
    };

    private double _closeWait = 15;

    // the holder is of an older aiflow: it does not know send_now
    private bool _older;

    private Action _spawn = () => { };

    private IReadOnlyDictionary<string, ActionHandler> Handlers() =>
        PanelActions.Handlers(new PanelContext(Seams, new LocalProjects(() => [Root], Clock))
        {
            HostedSeams = new HostedSeams
            {
                Alive = pid => pid == HolderPid,
                CloseWaitSeconds = _closeWait,
                // the CLIs that a chat goes to are there, but no process starts here
                Aiflow = () => ["aiflow"],
                Which = name => Programs.Contains(name) ? name : null,
                Holder = _ => ("holder", null),
                Run = (cmd, _, _, _) => new ProcessResult([.. cmd], 0, "1.2.3", string.Empty),
                Spawn = (_, _, _) =>
                {
                    _spawn();
                    return null;
                },
                Channel = (_, command) =>
                {
                    _channel.Add(command);
                    if (_older && JsonRead.AsString(command["cmd"]) == "send_now")
                    {
                        return new JsonObject { ["ok"] = false, ["error"] = "unknown command send_now" };
                    }

                    if (JsonRead.AsString(command["cmd"]) == "close")
                    {
                        return _onClose();
                    }

                    return new JsonObject { ["ok"] = JsonRead.AsString(command["cmd"]) != "answer" || JsonRead.AsString(command["ask_id"]) == "per_1" };
                },
            },
        });

    private (int Status, JsonObject Body) Call(string action, JsonObject value, string project = "~home") =>
        Handlers()[action](null, new JsonObject { ["action"] = action, ["project"] = project, ["value"] = value }, "local");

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

    [Theory]
    [InlineData(false, true, "send_now")]
    [InlineData(true, true, "send_now", "interrupt")]
    [InlineData(true, false, "send_now")] // nothing waits: the turn is not stopped for it
    public void Send_now_goes_to_the_live_holder_and_stops_the_turn_of_an_older_one(bool older, bool waits, params string[] commands)
    {
        _older = older;
        Session(HostedSessions.Waiting);
        HostedSessions.Update(Sid, r => r["queued"] = waits ? new JsonArray(Message("m1", "queue")) : new JsonArray());

        var (status, _) = Call("session_continue", new JsonObject { ["sid"] = Sid, ["now"] = true });

        Assert.Equal(older && !waits ? 409 : 200, status);
        Assert.Equal(commands, _channel.Select(c => JsonRead.Str(c["cmd"])));
    }

    [Fact]
    public void Send_now_without_a_holder_starts_one_for_the_messages()
    {
        Programs.Add("opencode");
        Session(HostedSessions.Idle, live: false);
        HostedSessions.Update(Sid, r =>
        {
            r["pending"] = new JsonArray(Message("m1"));
            r["thread_id"] = "ses_1";
            r["root"] = Root;
            r["cwd"] = Root;
        });
        var spawned = 0;
        _spawn = () => ++spawned;

        var (_, body) = Call("session_continue", new JsonObject { ["sid"] = Sid, ["now"] = true });

        Assert.True(spawned == 1, body.ToJsonString());
        Assert.Empty(_channel);
    }

    [Fact]
    public void The_status_has_the_messages_of_a_start_in_progress()
    {
        string[] Arriving() => [.. ((JsonArray)new SessionFeed().Status(Sid)!["arriving"]!).Select(m => $"{m!["id"]} {m["text"]} {m["source"]}")];
        Session(HostedSessions.Running, live: false);
        HostedSessions.Update(Sid, r =>
        {
            HolderStart.Claim(r, "s1");
            r["pending"] = new JsonArray(Message("m1"), Message("m2", "queue"));
        });
        Assert.Equal(["m1 text m1 panel", "m2 text m2 queue"], Arriving());
        // on their way to the agent: nothing to take back
        Assert.Empty((JsonArray)new SessionFeed().Status(Sid)!["queued"]!);

        HostedSessions.Update(Sid, r => r["starting"] = null);
        Assert.Empty(Arriving());
    }

    [Fact]
    public void The_status_tells_when_the_messages_held_back_by_the_limit_are_sent()
    {
        JsonObject? Limit() => new SessionFeed().Status(Sid)!["limit"] as JsonObject;
        Session(HostedSessions.Failed, live: false);
        void Wait(int tries, string? text = "usage limit") => HostedSessions.Update(Sid, r =>
        {
            r["pending"] = new JsonArray(Message("m1"));
            r["limit_wait"] = new JsonObject { ["at"] = "2026-03-01T10:00:00Z", ["text"] = text, ["tries"] = tries };
        });

        Wait(2);
        Assert.Equal("2026-03-01T10:32:00+00:00", JsonRead.Str(Limit()!["at"]));
        Assert.Equal(["m1"], ((JsonArray)new SessionFeed().Status(Sid)!["queued"]!).Select(m => JsonRead.Str(m!["id"])));
        Wait(HolderStart.LimitTries); // aiflow does not send them by itself any more
        Assert.True(Limit()!.ContainsKey("at"));
        Assert.Null(Limit()!["at"]);

        Wait(2, text: null); // the next attempt has begun
        Assert.Null(Limit());
        Wait(2);
        HostedSessions.Update(Sid, r => r["pending"] = new JsonArray());
        Assert.Null(Limit());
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
        // the page shows all of them; only the user's own ones can be taken back
        Assert.Equal(["m1 panel", "m2 panel", "m3 queue"], ((JsonArray)new SessionFeed().Status(Sid)!["queued"]!).Select(m => $"{m!["id"]} {m["source"]}"));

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
        var worktree = Directory.CreateDirectory(Path.Combine(Root, ".takt", "worktrees", "a")).FullName;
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

        File.WriteAllText(Path.Combine(Env.ClaudeDir, ".claude.json"),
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
            ("session_model", new() { ["model"] = "openai/gpt-5", ["effort"] = "" }),
            ("session_model", new() { ["tool"] = "claude", ["model"] = "", ["effort"] = "" }),
            ("session_edit", new() { ["turn"] = 1, ["text"] = "hi" }),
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

    // the user has stopped the answer of the turn 3
    private static void Stopped(string? reference, string status = HostedSessions.Idle)
    {
        Session(status);
        HostedSessions.Update(Sid, r => r["edit"] = new JsonObject { ["turn"] = 3, ["ref"] = reference });
    }

    private (int Status, JsonObject Body) Edit(JsonNode? turn, string text = "the new text") =>
        Call("session_edit", new JsonObject { ["sid"] = Sid, ["turn"] = turn, ["text"] = text });

    [Fact]
    public void The_status_says_what_happens_to_the_message_of_the_stopped_turn()
    {
        var feed = new SessionFeed();
        Session(HostedSessions.Idle);
        Assert.Null(feed.Status(Sid)!["edit"]);

        Stopped("msg_7");
        var edit = (JsonObject)feed.Status(Sid)!["edit"]!;
        Assert.Equal((3L, true), (JsonRead.Int(edit["turn"]), (bool)edit["rewind"]!));
        Assert.DoesNotContain("msg_7", edit.ToJsonString(), StringComparison.Ordinal);

        Stopped(null);
        Assert.False((bool)feed.Status(Sid)!["edit"]!["rewind"]!);

        // another message waits for the next start: it comes first. An earlier edit of this turn does not count
        HostedSessions.Update(Sid, r => HolderStart.SetPending(r, [new PendingMessage("m1", "newer", "panel", Edits: new MessageEdit(3, null))]));
        Assert.NotNull(feed.Status(Sid)!["edit"]);
        HostedSessions.Update(Sid, r => HolderStart.SetPending(r, [new PendingMessage("m2", "in between", "panel")]));
        Assert.Null(feed.Status(Sid)!["edit"]);

        // the start of another holder has begun: its turn is on the way
        Stopped("msg_7", HostedSessions.Running);
        Assert.Null(feed.Status(Sid)!["edit"]);
    }

    [Fact]
    public void An_edited_message_goes_to_the_live_holder_with_the_turn_it_corrects()
    {
        Stopped(null);

        var (code, body) = Edit(3);

        Assert.Equal((200, Sid), (code, JsonRead.Str(body["sid"])));
        var command = Assert.Single(_channel);
        Assert.Equal(("send", "the new text", 3L), (JsonRead.Str(command["cmd"]), JsonRead.Str(command["text"]), JsonRead.Int(command["edits"]!["turn"])));
    }

    [Fact]
    public void An_edit_is_refused_with_its_reason()
    {
        Stopped(null);
        Assert.Equal(400, Edit(3, "  ").Status);
        Assert.Equal(400, Edit(3, new string('x', 100_001)).Status);
        foreach (var turn in new JsonNode?[] { null, 0, "three" })
        {
            Assert.Equal(400, Edit(turn).Status);
        }

        Assert.Equal(409, Edit(2).Status); // the feed was old
        Stopped(null, HostedSessions.Running);
        Assert.Equal(409, Edit(3).Status);
        Assert.Empty(_channel);

        // a rewind needs the holder closed, and this one has just begun to work
        Stopped("msg_7");
        _onClose = () => new JsonObject { ["ok"] = false, ["busy"] = true, ["error"] = "the agent is working" };
        var (code, body) = Edit(3);
        Assert.Equal(409, code);
        Assert.NotEmpty(JsonRead.Str(body["error"]));
        Assert.Equal(["close"], _channel.Select(c => JsonRead.Str(c["cmd"])));
    }

    // a session with a model of the project settings
    private static void Modelled(string status, bool live = true)
    {
        Session(status, live);
        HostedSessions.Update(Sid, r =>
        {
            r["model"] = "deepseek/deepseek-chat";
            r["effort"] = "high";
            r["model_source"] = "project";
        });
    }

    private static (string? Model, string? Effort, string? Source) Chosen()
    {
        var record = HostedSessions.Read(Sid)!;
        return (JsonRead.AsString(record["model"]), JsonRead.AsString(record["effort"]), JsonRead.AsString(record["model_source"]));
    }

    private static readonly (string?, string?, string?) Before = ("deepseek/deepseek-chat", "high", "project");

    // the installed opencode takes --variant, so it has effort levels
    private void WithVariant() => Seams = Seams with
    {
        Run = (cmd, _, _, _) => new ProcessResult(cmd, 0, cmd.Contains("--help") ? "  --variant  the variant" : ModelsOutput, string.Empty),
    };

    private (int Status, JsonObject Body) Change(string model = "openai/gpt-5", string effort = "low") =>
        Call("session_model", new JsonObject { ["sid"] = Sid, ["model"] = model, ["effort"] = effort });

    [Fact]
    public void A_change_of_the_model_closes_the_idle_holder_and_goes_into_the_record()
    {
        WithVariant();
        Modelled(HostedSessions.Idle);

        var (code, body) = Change();

        Assert.Equal((200, Sid, "openai/gpt-5", "low"), (code, JsonRead.Str(body["sid"]), JsonRead.Str(body["model"]), JsonRead.Str(body["effort"])));
        var command = Assert.Single(_channel);
        Assert.Equal(("close", true), (JsonRead.Str(command["cmd"]), (bool)command["if_idle"]!));
        Assert.Contains("openai/gpt-5 · low", JsonRead.Str(command["why"]), StringComparison.Ordinal);
        Assert.Equal(("openai/gpt-5", "low", "session"), Chosen());
        var status = new SessionFeed().Status(Sid)!;
        Assert.Equal(("openai/gpt-5", "session"), (JsonRead.Str(status["model"]), JsonRead.Str(status["model_source"])));

        // the same choice again changes nothing; the default of the CLI is no model and no effort in the record
        Session(HostedSessions.Idle);
        HostedSessions.Update(Sid, r => r["model"] = "openai/gpt-5");
        Assert.Equal(200, Change(effort: "").Status);
        Assert.Single(_channel);
        Assert.Equal(200, Change(model: "", effort: "").Status);
        Assert.Equal((null, null, "session"), Chosen());
    }

    [Fact]
    public void Without_a_holder_a_change_of_the_model_starts_none()
    {
        WithVariant();
        foreach (var status in new[] { HostedSessions.Idle, HostedSessions.Stopped, HostedSessions.Failed })
        {
            Modelled(status, live: false);
            Assert.Equal(200, Change().Status);
            Assert.Equal(("openai/gpt-5", "low", "session"), Chosen());
            var record = HostedSessions.Read(Sid)!;
            Assert.Equal((status, true, true), (JsonRead.Str(record["status"]), record["holder"] is null, record["starting"] is null));
        }

        Assert.Empty(_channel);
    }

    [Fact]
    public void During_a_turn_a_compaction_or_a_start_the_model_stays()
    {
        WithVariant();
        Modelled(HostedSessions.Running);
        Assert.Equal(409, Change().Status);
        Modelled(HostedSessions.Idle);
        HostedSessions.Update(Sid, r => r["compacting"] = true);
        Assert.Equal(409, Change().Status);

        // a start without a holder yet: its claim and its message stay as they are
        Modelled(HostedSessions.Idle, live: false);
        HostedSessions.Update(Sid, r =>
        {
            HolderStart.Claim(r, "c1");
            r["pending"] = new JsonArray(Message("m1"));
        });
        Assert.Equal(409, Change().Status);

        var record = HostedSessions.Read(Sid)!;
        Assert.True(HolderStart.Is(record, "c1"));
        Assert.Equal(["m1"], HolderStart.Pending(record).Select(m => m.Id));
        Assert.Equal(Before, Chosen());
        Assert.Empty(_channel);
    }

    [Theory]
    [InlineData("question")]
    [InlineData("permission")]
    public void Changing_the_model_while_waiting_closes_the_holder_and_clears_waiting(string kind)
    {
        WithVariant();
        Modelled(HostedSessions.Waiting);
        HostedSessions.Update(Sid, r => r["waiting_for"] = new JsonObject { ["id"] = "ask_1", ["kind"] = kind, ["text"] = "Proceed?" });

        Assert.Equal(200, Change().Status);

        var close = Assert.Single(_channel);
        Assert.Equal(("close", true, true), (JsonRead.Str(close["cmd"]), (bool)close["if_idle"]!, (bool)close["allow_waiting"]!));
        Assert.Equal(("openai/gpt-5", "low", "session"), Chosen());
        var record = HostedSessions.Read(Sid)!;
        Assert.Equal(HostedSessions.Idle, JsonRead.Str(record["status"]));
        Assert.Null(record["waiting_for"]);
    }

    [Fact]
    public void Changing_the_model_on_a_stale_waiting_record_clears_waiting_without_a_holder()
    {
        WithVariant();
        Modelled(HostedSessions.Waiting, live: false);
        HostedSessions.Update(Sid, r => r["waiting_for"] = new JsonObject { ["id"] = "ask_1", ["kind"] = "question", ["text"] = "Which?" });

        Assert.Equal(200, Change().Status);

        Assert.Empty(_channel);
        Assert.Equal(("openai/gpt-5", "low", "session"), Chosen());
        var record = HostedSessions.Read(Sid)!;
        Assert.Equal(HostedSessions.Idle, JsonRead.Str(record["status"]));
        Assert.Null(record["waiting_for"]);
    }

    [Fact]
    public void A_holder_that_refuses_to_close_keeps_its_model()
    {
        WithVariant();
        Modelled(HostedSessions.Idle);
        _onClose = () => new JsonObject { ["ok"] = false, ["busy"] = true, ["error"] = "the agent is working" };

        Assert.Equal(409, Change().Status);

        Assert.Equal(Before, Chosen());
    }

    [Fact]
    public async Task The_change_waits_until_the_holder_has_left_the_record()
    {
        WithVariant();
        Modelled(HostedSessions.Idle);
        Task? leaves = null;
        _onClose = () =>
        {
            leaves = Task.Run(async () =>
            {
                await Task.Delay(300);
                HostedSessions.Update(Sid, r => r["holder"] = null);
            });
            return new JsonObject { ["ok"] = true };
        };

        Assert.Equal(200, Change().Status);
        await leaves!;
        Assert.Equal(("openai/gpt-5", "low", "session"), Chosen());

        // one that never leaves
        Modelled(HostedSessions.Idle);
        _onClose = () => new JsonObject { ["ok"] = true };
        _closeWait = 0.2;
        Assert.Equal(409, Change().Status);
        Assert.Equal(Before, Chosen());
    }

    [Fact]
    public void A_message_that_starts_a_new_holder_in_between_wins_over_the_change()
    {
        WithVariant();
        Modelled(HostedSessions.Idle);
        _onClose = () =>
        {
            HostedSessions.Update(Sid, r =>
            {
                r["holder"] = null;
                HolderStart.Claim(r, "c1");
            });
            return new JsonObject { ["ok"] = true };
        };

        Assert.Equal(409, Change().Status);

        Assert.Equal(Before, Chosen());
        Assert.True(HolderStart.Is(HostedSessions.Read(Sid)!, "c1"));
    }

    [Fact]
    public void A_model_or_an_effort_that_the_cli_cannot_have_is_refused()
    {
        WithVariant();
        Modelled(HostedSessions.Idle);
        Assert.Equal(400, Change(model: "gpt-5").Status); // not provider/model
        Assert.Equal(400, Change(effort: "max").Status); // a level of another CLI
        Assert.Equal(400, Call("session_model", new JsonObject { ["sid"] = Sid, ["model"] = "openai/gpt-5" }).Status);
        Assert.Equal(400, Call("session_model", new JsonObject { ["sid"] = Sid, ["effort"] = "low" }).Status);

        // an opencode plugin without efforts refuses effort changes
        var baseDesc = Aiflow.Testing.TestCliPlugins.OpencodeDescriptor();
        CliRegistry.Current = new CliRegistry([baseDesc with { Capabilities = baseDesc.Capabilities with { Efforts = [] } }]);
        Assert.Equal(400, Change().Status);

        Assert.Equal(Before, Chosen());
        Assert.Empty(_channel);
        Assert.Equal(200, Change(effort: "").Status);
    }

    private JsonObject Offered(string sid)
    {
        HostedSessions.Write(new JsonObject { ["sid"] = sid, ["tool"] = HostedSessions.ToolOf(sid), ["runner"] = HolderCli.Runner, ["status"] = HostedSessions.Idle });
        var (status, body) = Call("session_models", new JsonObject { ["sid"] = sid });
        Assert.Equal(200, status);
        return body;
    }

    private static IEnumerable<string> Values(JsonObject body) => ((JsonArray)body["models"]!).Select(m => JsonRead.Str(m!["value"]));

    private static IEnumerable<string>? Efforts(JsonObject body) => (body["efforts"] as JsonArray)?.Select(e => JsonRead.Str(e));

    [Fact]
    public void The_chat_is_offered_what_its_own_cli_has()
    {
        // the sessions belong to no project: the actions run for ~home, the chat of the shared coordinator
        var claude = Offered("claude-0000abcd");
        Assert.Equal(("claude", "Claude Code"), (JsonRead.Str(claude["tool"]), JsonRead.Str(claude["name"])));
        Assert.Equal(["opus", "sonnet", "haiku", "fable"], Values(claude));
        Assert.Equal(Models.Efforts, Efforts(claude));
        Assert.Equal(0, ModelRuns); // its lists need no program

        var opencode = Offered(Sid);
        Assert.Equal(["deepseek/deepseek-chat", "openai/gpt-5"], Values(opencode));
        Assert.Equal(["low", "medium", "high"], Efforts(opencode));
        Assert.False(opencode.ContainsKey("error"));

        // a CLI that lists no models and is not installed
        var codex = Offered("codex-0000abcd");
        Assert.Empty(Values(codex));
        Assert.NotEmpty(JsonRead.Str(codex["error"]));
        Programs.Add("codex");
        Assert.False(Offered("codex-0000abcd").ContainsKey("error"));
    }

    private string[] Tools(string sid)
    {
        var (status, body) = Call("session_tools", new JsonObject { ["sid"] = sid });
        Assert.Equal((200, HostedSessions.ToolOf(sid)), (status, JsonRead.AsString(body["tool"])));
        Assert.All((JsonArray)body["tools"]!, t => Assert.Equal(CliRegistry.Current.Find(JsonRead.Str(t!["id"]))?.Name ?? JsonRead.Str(t["id"]), JsonRead.Str(t["name"])));
        return [.. ((JsonArray)body["tools"]!).Select(t => JsonRead.Str(t!["id"]))];
    }

    private static void Enable(string tool, bool on = true) => Assert.Null(GlobalSettings.EditTools(tools =>
    {
        tools[tool] = new JsonObject { ["enabled"] = on };
        return null;
    }));

    [Fact]
    public void A_chat_can_go_to_every_harness_that_can_start_a_session_now()
    {
        Session(HostedSessions.Idle);
        Programs.UnionWith(["claude", "codex", "mycli"]);
        Enable("codex");
        GlobalSettings.EditTools(tools =>
        {
            tools["custom-mycli"] = CliToolConfig.Entry(new CustomCli("custom-mycli", "MyCli", "mycli --message-file {prompt}", null, true));
            return null;
        });
        Assert.Equal(["opencode", "claude", "codex"], Tools(Sid));

        // not signed in, disabled, not installed
        var prevBridge = CliBridge.Current;
        CliBridge.Current = new Aiflow.Testing.TestCliPlugins.FakeBridge((pluginId, method, payload) =>
            method == "cli.detect" && pluginId == "cli-codex"
                ? new JsonObject { ["installed"] = true, ["signed_in"] = false, ["version"] = "1.0.0" }
                : prevBridge?.CallAsync(pluginId, method, payload).GetAwaiter().GetResult() ?? new JsonObject { ["ok"] = true });
        Programs.Remove("claude");
        Assert.Equal(["opencode"], Tools(Sid));

        // the harness of the chat stays in the list in each of these states
        foreach (var sid in new[] { "claude-0000abcd", "codex-0000abcd" })
        {
            Offered(sid);
            Assert.Equal([HostedSessions.ToolOf(sid)!, "opencode"], Tools(sid));
        }
    }

    [Fact]
    public void The_models_of_another_harness_are_those_of_that_harness()
    {
        Session(HostedSessions.Idle);
        Programs.Add("claude");
        (int Status, JsonObject Body) Of(string? tool) => Call("session_models", new JsonObject { ["sid"] = Sid, ["tool"] = tool });

        var (status, claude) = Of("claude");
        Assert.Equal((200, "claude", "Claude Code"), (status, JsonRead.Str(claude["tool"]), JsonRead.Str(claude["name"])));
        Assert.Equal(["opus", "sonnet", "haiku", "fable"], Values(claude));
        Assert.Equal(Models.Efforts, Efforts(claude));
        Assert.Equal("opencode", JsonRead.Str(Of(null).Body["tool"]));
        Assert.Equal("opencode", JsonRead.Str(Of("opencode").Body["tool"]));

        foreach (var tool in new[] { "qwen", "custom-mycli", "nothing", "" })
        {
            Assert.Equal(400, Of(tool).Status);
        }
    }

    // the chat of the worker of the task "a", or the coordinator of the project
    private (int Status, JsonObject Body) Go(string tool = "codex", string model = "", string effort = "") =>
        Call("session_model", new JsonObject { ["sid"] = Sid, ["tool"] = tool, ["model"] = model, ["effort"] = effort, ["task"] = "a" }, Key);

    [Fact]
    public void A_task_chat_goes_on_in_a_new_session_of_the_picked_harness()
    {
        Session(HostedSessions.Idle);
        HostedSessions.Update(Sid, r => (r["root"], r["cwd"], r["agent"]) = (Root, Root, "aiflow:worker"));
        Add("a", new JsonObject { ["sessions"] = JsonNode.Parse($$"""{"worker": [{"id": "{{Sid}}", "name": "worker: a"}]}""") });
        Programs.Add("codex");
        Enable("codex");

        var (status, body) = Go();

        Assert.Equal(200, status);
        var sid = JsonRead.Str(body["sid"]);
        Assert.Equal((Sid, "codex", "", ""), (JsonRead.Str(body["moved"]), JsonRead.Str(body["tool"]), JsonRead.Str(body["model"]), JsonRead.Str(body["effort"])));
        Assert.Equal("codex", HostedSessions.ToolOf(sid));
        Assert.Equal(sid, JsonRead.Str(Store.Task("a")!["sessions"]!["worker"]![1]!["id"]));
        Assert.Equal(HostedSessions.Stopped, JsonRead.Str(HostedSessions.Read(Sid)!["status"]));
        Assert.Equal(["close"], _channel.Select(c => JsonRead.Str(c["cmd"])));

        // the old chat is over: a second move of it is refused
        Assert.Equal(409, Go().Status);
    }

    [Fact]
    public void A_refused_move_changes_neither_the_session_nor_its_place()
    {
        WithVariant();
        var mark = Path.Combine(Store.Runs, "orchestrator_chat.json");
        AiflowJson.Write(mark, new JsonObject { ["sid"] = Sid });
        Add("a", new JsonObject { ["sessions"] = JsonNode.Parse($$"""{"worker": [{"id": "{{Sid}}"}]}""") });
        Programs.UnionWith(["claude", "codex"]);
        Session(HostedSessions.Idle);
        string Now() => string.Concat(new[] { mark, Store.TaskPath("a"), HostedSessions.RecordPath(Sid) }.Select(File.ReadAllText));
        void Refused(int code, string tool, string model = "", string effort = "")
        {
            var before = Now();
            var (status, body) = Go(tool, model, effort);
            Assert.Equal((code, before), (status, Now()));
            Assert.NotEmpty(JsonRead.Str(body["error"]));
            Assert.Equal([Sid], HostedSessions.All().Select(r => JsonRead.Str(r["sid"])));
        }

        Refused(400, "nothing");
        Refused(400, "custom-mycli");
        Refused(400, "codex"); // not enabled
        Refused(400, "claude", "openai/gpt-5"); // a model of the old harness
        Refused(400, "claude", "sonnet", "minimal");
        Enable("codex");
        Refused(400, "codex", effort: "max"); // not an effort of codex
        Assert.Empty(_channel);

        Session(HostedSessions.Running);
        Refused(409, "codex");

        Session(HostedSessions.Idle);
        HostedSessions.Update(Sid, r => r["pending"] = new JsonArray(Message("m1")));
        Refused(409, "codex");

        Session(HostedSessions.Idle);
        _onClose = () => new JsonObject { ["ok"] = false, ["busy"] = true, ["error"] = "the agent is working" };
        Refused(409, "codex");
    }

    [Theory]
    [InlineData("question")]
    [InlineData("permission")]
    public void A_task_chat_moves_to_another_harness_while_waiting(string kind)
    {
        Session(HostedSessions.Waiting);
        HostedSessions.Update(Sid, r =>
        {
            (r["root"], r["cwd"], r["agent"]) = (Root, Root, "aiflow:worker");
            r["waiting_for"] = new JsonObject { ["id"] = "ask_1", ["kind"] = kind, ["text"] = "Proceed?" };
        });
        Add("a", new JsonObject
        {
            ["sessions"] = JsonNode.Parse($$"""{"worker": [{"id": "{{Sid}}", "name": "worker: a"}]}"""),
            ["waits"] = new JsonObject { ["sid"] = Sid, ["role"] = "worker", ["kind"] = kind },
        });
        Programs.Add("codex");
        Enable("codex");

        var (status, body) = Go();

        Assert.Equal(200, status);
        var sid = JsonRead.Str(body["sid"]);
        Assert.Equal((Sid, "codex"), (JsonRead.Str(body["moved"]), JsonRead.Str(body["tool"])));
        Assert.Equal(sid, JsonRead.Str(Store.Task("a")!["sessions"]!["worker"]![1]!["id"]));
        Assert.Null(Store.Task("a")!["waits"]);
        var oldRecord = HostedSessions.Read(Sid)!;
        Assert.Equal(HostedSessions.Stopped, JsonRead.Str(oldRecord["status"]));
        Assert.Null(oldRecord["waiting_for"]);
        var close = Assert.Single(_channel);
        Assert.Equal(("close", true, true), (JsonRead.Str(close["cmd"]), (bool)close["if_idle"]!, (bool)close["allow_waiting"]!));
    }

    [Fact]
    public void The_chat_of_a_plugin_agent_stays_with_its_harness()
    {
        Session(HostedSessions.Idle);
        HostedSessions.Update(Sid, r => (r["root"], r["cwd"], r["run"]) = (Root, Root, new JsonObject { ["access"] = "read", ["task"] = "a", ["secret"] = "s", ["tool_seconds"] = 20 }));
        Add("a", new JsonObject { ["sessions"] = JsonNode.Parse($$"""{"worker": [{"id": "{{Sid}}"}]}""") });
        Programs.UnionWith(["claude", "qwen"]);
        Enable("qwen");

        Assert.Equal(["opencode"], Tools(Sid));
        var (status, body) = Go("claude");

        Assert.Equal(400, status);
        Assert.Contains("харнесс агента плагина не меняется", JsonRead.Str(body["error"]), StringComparison.Ordinal);
        Assert.Equal([Sid], HostedSessions.All().Select(r => JsonRead.Str(r["sid"])));
        Assert.Empty(_channel);
    }

    [Fact]
    public void The_model_of_a_plugin_agent_stays_the_one_of_its_plugin()
    {
        Session(HostedSessions.Idle);
        HostedSessions.Update(Sid, r => (r["root"], r["cwd"], r["run"]) = (Root, Root, new JsonObject { ["access"] = "read", ["task"] = "a", ["secret"] = "s", ["tool_seconds"] = 20 }));
        var before = HostedSessions.Read(Sid)!.ToJsonString();

        var (status, body) = Call("session_model", new JsonObject { ["sid"] = Sid, ["model"] = "openai/gpt-5", ["effort"] = "" });

        Assert.Equal(400, status);
        Assert.Contains("модель агента плагина задаёт плагин", JsonRead.Str(body["error"]), StringComparison.Ordinal);
        Assert.Equal(before, HostedSessions.Read(Sid)!.ToJsonString());
        Assert.Empty(_channel);
    }

    [Fact]
    public void The_aiflow_coordinator_moves_without_a_project()
    {
        Session(HostedSessions.Idle);
        Programs.Add("codex");
        Enable("codex");
        JsonObject Value() => new() { ["sid"] = Sid, ["tool"] = "codex", ["model"] = "", ["effort"] = "" };
        Assert.Equal(409, Call("session_model", Value()).Status); // no mark: it is not the chat of the home folder

        var mark = Path.Combine(AiflowPaths.Home(), Aiflow.Queue.HomeCoordinator.MarkFile);
        AiflowJson.Write(mark, new JsonObject { ["sid"] = Sid });
        var (status, body) = Call("session_model", Value());

        Assert.Equal((200, Sid), (status, JsonRead.Str(body["moved"])));
        Assert.Equal(JsonRead.Str(body["sid"]), JsonRead.Str(AiflowJson.Read(mark)!["sid"]));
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

    [Fact]
    public void The_tail_gives_each_line_once_as_it_is_written()
    {
        Session(HostedSessions.Running);
        var log = HostedSessions.EventLog(Sid);
        static string Line(long seq) => AiflowJson.Line(Row(seq, "text", $"x{seq}", "слова")) + "\n";
        File.WriteAllText(log, Line(1) + Line(2));
        var tail = new SessionFeed().Tail(Sid, 1)!;
        long[] Next() => [.. tail.Next().Select(e => JsonRead.Int(e["seq"]) ?? 0)];

        Assert.Equal([2L], Next());
        Assert.Empty(Next());

        // only what was added is read: the start of the log is not JSON any more
        var bytes = File.ReadAllBytes(log);
        Array.Fill(bytes, (byte)'#', 0, bytes.Length - 1);
        File.WriteAllBytes(log, bytes);
        File.AppendAllText(log, Line(3) + Line(4)[..^12]);
        Assert.Equal([3L], Next()); // the last line is half written
        File.AppendAllText(log, Line(4)[^12..]);
        Assert.Equal([4L], Next());

        // a shorter log is read from its start, without the events that were given
        File.WriteAllText(log, Line(4) + Line(5));
        Assert.Equal([5L], Next());

        Assert.Null(new SessionFeed().Tail("opencode-ffffffff", 0));
        Assert.Null(new SessionFeed().Tail("../x", 0));
    }
}
