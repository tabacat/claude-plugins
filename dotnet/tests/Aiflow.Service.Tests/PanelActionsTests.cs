using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Queue;
using Aiflow.Server.Modes;
using Aiflow.Service.Actions;

namespace Aiflow.Service.Tests;

/// <summary>The handlers of the panel actions through <see cref="LocalActions"/>, on a real project store.</summary>
public sealed class PanelActionsTests : PanelCase
{
    private static readonly string[] Remote =
    [
        "tick", "pause", "resume", "retry", "approve", "undo", "cancel", "cancel_preview", "hold", "unhold", "auto_approve", "amend", "after",
        "set_description", "set_explorer", "set_reviewer_model", "enqueue", "get_settings", "rerun_ci", "goal_rounds",
        "get_project_config", "set_project_config",
        "open_session", "open_reviewer", "open_orchestrator", "get_task_review",
        "session_send", "session_unsend", "session_answer", "session_interrupt", "session_continue", "session_window", "session_tools",
        "session_models", "session_model", "session_edit", "project_groups", "allow_limit", "run_workflow",
    ];

    private static JsonObject Checks(params (string Name, string Status, int? Run)[] jobs) => new()
    {
        ["sha"] = "s",
        ["url"] = "u",
        ["jobs"] = new JsonArray([.. jobs.Select(j => (JsonNode?)new JsonObject
        {
            ["name"] = j.Name,
            ["status"] = j.Status,
            ["run_id"] = j.Run,
            ["workflow"] = "ci.yml",
            ["event"] = "pull_request",
            ["note"] = string.Empty,
        })]),
    };

    [Fact]
    public void Every_action_of_the_registry_has_a_handler()
    {
        var handlers = PanelActions.Handlers(new PanelContext(Seams, new LocalProjects(() => [Root], Clock)));

        Assert.Equal(ActionRegistry.All.Select(a => a.Name).Order(), handlers.Keys.Order());
        Assert.Equal(Remote.Order(), ActionRegistry.All.Where(a => a.RemoteOk).Select(a => a.Name).Order());
    }

    [Fact]
    public void Get_task_review_reads_cached_snapshot_and_allows_remote()
    {
        Add("a", new JsonObject { ["state"] = "in_review", ["pr"] = 12 });
        AiflowJson.Write(Store.ReviewSnapshotPath("a"), new JsonObject
        {
            ["pr"] = 12,
            ["fetched_at"] = "2026-01-01T10:00:00Z",
            ["rounds"] = new JsonArray(new JsonObject
            {
                ["round"] = 1,
                ["status"] = "changes_requested",
                ["at"] = "2026-01-01T09:55:00Z",
                ["summary"] = "Check edge case",
                ["general_comments"] = new JsonArray(),
            }),
            ["threads"] = new JsonArray(),
        });

        var (status, body) = Run("get_task_review", new JsonObject { ["id"] = "a" }, "remote:alice");

        Assert.Equal(200, status);
        Assert.Equal(12L, JsonRead.Int(body["pr"]));
        var round = Assert.Single((JsonArray)body["rounds"]!)!.AsObject();
        Assert.Equal("Check edge case", JsonRead.AsString(round["summary"]));
        Assert.Equal(0, Wakes);
        Assert.Equal(400, Run("get_task_review", new JsonObject { ["id"] = "missing" }).Status);
    }

    [Fact]
    public void Local_only_actions_refuse_remote_calls()
    {
        foreach (var name in ActionRegistry.All.Where(a => !a.RemoteOk).Select(a => a.Name))
        {
            var (status, body) = Run(name, new JsonObject { ["id"] = "x" }, "remote:bob");
            Assert.Equal((403, "local_only"), (status, JsonRead.AsString(body["error"])));
        }
    }

    [Fact]
    public void Unknown_action_and_project_of_a_remote_call()
    {
        Assert.Equal("bad_command", JsonRead.AsString(Run("nope", origin: "remote:bob").Body["error"]));
        Assert.Equal(400, Actions().Run(Json("""{"action": ["pause"]}"""), "remote:bob").Status);
        Assert.Equal(400, Actions().Run(JsonNode.Parse("[1]"), "remote:bob").Status);
        foreach (var name in (string[])["pause", "tick"])
        {
            var (status, body) = Run(name, new JsonObject { ["project"] = "0123456789" }, "remote:bob");
            Assert.Equal((404, "unknown_project"), (status, JsonRead.AsString(body["error"])));
        }

        Assert.Equal(200, Run("tick", origin: "remote:bob").Status);
        Assert.Equal(1, Wakes);

        Store.SetConfig("remote", false);
        Assert.Equal(404, Run("pause", origin: "remote:bob").Status);
        Assert.Equal(404, Run("tick", origin: "remote:bob").Status);
        Assert.Equal(1, Wakes);
        Assert.Equal(200, Run("pause").Status); // the panel of this machine may
    }

    [Fact]
    public void Remote_pause_names_the_user_and_the_events_say_where_from()
    {
        Assert.Equal(200, Run("pause", origin: "remote:alice").Status);
        Assert.Equal("remote: alice", JsonRead.AsString(TakeCommands()[0]["reason"]));
        Run("set_description", new JsonObject { ["value"] = "магазин" });
        Run("set_description", new JsonObject { ["value"] = "витрина" }, "remote:alice");

        var texts = ConfigTexts();
        Assert.EndsWith("(из панели)", texts[^2], StringComparison.Ordinal);
        Assert.EndsWith("(remote: alice)", texts[^1], StringComparison.Ordinal);
        Assert.Equal("витрина", JsonRead.AsString(Store.Config()["description"]));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")] // node 17+ listens on ::1 only
    public void Serve_ready_when_the_port_of_the_process_answers(string address)
    {
        Add("a");
        TcpListener? listener = null;
        var port = 0;
        var other = address == "::1" ? IPAddress.Loopback : IPAddress.IPv6Loopback;
        for (var i = 0; i < 30; i++)
        {
            var candidate = new TcpListener(IPAddress.Parse(address), 0);
            candidate.Start();
            var p = ((IPEndPoint)candidate.LocalEndpoint).Port;
            try
            {
                using var probe = new TcpListener(other, p);
                probe.Start();
                probe.Stop();
            }
            catch (SocketException e) when (e.SocketErrorCode == SocketError.AddressAlreadyInUse)
            {
                candidate.Stop();
                continue;
            }
            catch (SocketException)
            {
                // the other address family is unavailable, so nothing can be listening on it
            }

            listener = candidate;
            port = p;
            break;
        }

        Assert.NotNull(listener);
        using var owned = listener;
        Serve(port);

        Assert.True(ServeReady("preview"));

        owned.Stop();
        Assert.False(ServeReady("preview"));
        Assert.Equal(0, Wakes); // the panel asks each second: no pass of the queue
    }

    [Fact]
    public void Serve_ready_asks_only_the_port_of_a_live_process_of_the_task()
    {
        Add("a");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        Assert.False(ServeReady("preview")); // the task has no process
        Serve(port, pid: 999_999_999);
        Assert.False(ServeReady("preview")); // the process is gone, another program took its port
        Serve(port: null);
        Assert.False(ServeReady("preview", port)); // the port of the request does not count
        Serve(port);
        Assert.False(ServeReady("web")); // no process with this name
        Assert.Equal(400, Run("serve_ready", new JsonObject { ["id"] = "b", ["name"] = "preview" }).Status);
        Assert.Equal(400, Run("serve_ready", new JsonObject { ["name"] = "preview" }).Status);
    }

    private void Serve(int? port, int? pid = null) => AiflowJson.Write(ServeFile.ServePath(Store, "a"), new JsonObject
    {
        ["preview"] = new JsonObject { ["pid"] = pid ?? Environment.ProcessId, ["at"] = Time.Iso(), ["port"] = port },
    });

    private bool ServeReady(string name, int? port = null)
    {
        var (status, body) = Run("serve_ready", new JsonObject { ["id"] = "a", ["name"] = name, ["port"] = port });
        Assert.Equal(200, status);
        return (bool)body["ready"]!;
    }

    [Fact]
    public void Approve_marks_the_plan_approved_at_once_without_waiting_for_the_queue_pass()
    {
        Gh.AddPr(7, "a");
        Add("a", new JsonObject { ["state"] = "plan_review", ["pr"] = 7 });

        var (status, _) = Run("approve", new JsonObject { ["id"] = "a" });

        Assert.Equal(200, status);
        Assert.True(JsonRead.Truthy(Store.Task("a")!["plan_approved"]));
        Assert.Equal("plan_review", JsonRead.AsString(Store.Task("a")!["state"]));
    }

    [Fact]
    public void Approve_for_later_leaves_the_task_unmarked_until_the_queue_pass()
    {
        Gh.AddPr(7, "a");
        Add("a", new JsonObject { ["state"] = "plan_review", ["pr"] = 7 });

        Assert.Equal(200, Run("approve", new JsonObject { ["id"] = "a", ["later"] = true }).Status);

        Assert.False(JsonRead.Truthy(Store.Task("a")!["plan_approved"]));
    }

    private void AddPlan(string planAt)
    {
        Gh.AddPr(7, "a");
        Add("a", new JsonObject { ["state"] = "plan_review", ["pr"] = 7, ["plan_at"] = planAt });
    }

    private void AssertNotApproved()
    {
        Assert.False(JsonRead.Truthy(Store.Task("a")!["plan_approved"]));
        Assert.DoesNotContain("plan-approved", Gh.Labels(7));
    }

    [Fact]
    public void Approve_of_a_given_plan_never_approves_another_one()
    {
        AddPlan("v2");

        var (status, body) = Run("approve", new JsonObject { ["id"] = "a", ["value"] = "v1" });
        Assert.NotEqual(200, status);
        Assert.Contains("план изменился", JsonRead.Str(body["error"]), StringComparison.Ordinal);
        AssertNotApproved();

        Assert.Equal(200, Run("approve", new JsonObject { ["id"] = "a", ["value"] = "v2" }).Status);
        Assert.True(JsonRead.Truthy(Store.Task("a")!["plan_approved"]));
        Assert.Contains("plan-approved", Gh.Labels(7));

        Add("a", new JsonObject { ["state"] = "in_progress", ["pr"] = 7, ["plan_at"] = "v2" });
        Assert.Contains("уже не ждёт", JsonRead.Str(Run("approve", new JsonObject { ["id"] = "a", ["value"] = "v2" }).Body["error"]), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Approve_of_a_plan_that_changes_while_a_pass_holds_the_lock_is_refused()
    {
        AddPlan("v1");
        var pass = new FileLock(Path.Combine(Store.Runs, "tick.lock"), staleMinutes: 15);
        Assert.True(pass.Acquire(1));
        var approve = Task.Run(() => Run("approve", new JsonObject { ["id"] = "a", ["value"] = "v1" }));
        await Task.Delay(500); // it waits for the lock now
        AssertNotApproved();
        Add("a", new JsonObject { ["state"] = "plan_review", ["pr"] = 7, ["plan_at"] = "v2" });
        pass.Release();

        Assert.NotEqual(200, (await approve).Status);
        AssertNotApproved();
    }

    [Fact]
    public void Approve_of_a_given_plan_during_a_long_pass_goes_to_the_queue_without_a_label()
    {
        AddPlan("v1");
        var pass = new FileLock(Path.Combine(Store.Runs, "tick.lock"), staleMinutes: 15);
        Assert.True(pass.Acquire(1));
        try
        {
            var (status, body) = Run("approve", new JsonObject { ["id"] = "a", ["value"] = "v1" });
            Assert.Equal((200, true), (status, JsonRead.Truthy(body["queued"])));
        }
        finally
        {
            pass.Release();
        }

        AssertNotApproved();
        Assert.Equal(1, Wakes);
        var cmd = TakeCommands().Single();
        Assert.Equal(("approve", "a", "v1"), (JsonRead.Str(cmd["cmd"]), JsonRead.Str(cmd["id"]), JsonRead.Str(cmd["plan_at"])));
    }

    [Fact]
    public void Retry_of_a_given_stop_never_retries_another_one()
    {
        Add("a", new JsonObject { ["state"] = "needs_human", ["state_at"] = "s2" });

        Assert.Contains("уже не ждёт", JsonRead.Str(Run("retry", new JsonObject { ["id"] = "a", ["value"] = "s1" }).Body["error"]), StringComparison.Ordinal);
        Assert.Empty(TakeCommands());

        Assert.Equal(200, Run("retry", new JsonObject { ["id"] = "a", ["value"] = "s2" }).Status);
        Assert.Equal("s2", JsonRead.Str(TakeCommands().Single()["stop_at"])); // the pass checks it again
    }

    [Fact]
    public void Description_is_one_line_and_its_event_is_in_the_language_of_the_interface()
    {
        Environment.SetEnvironmentVariable("AIFLOW_LANG", "en");
        Lang.Forget();

        var (status, body) = Run("set_description", new JsonObject { ["value"] = "shared\n  packages" });

        Assert.Equal((200, "shared packages"), (status, JsonRead.AsString(body["description"])));
        Assert.Equal("project description: shared packages (from the panel)", ConfigTexts()[^1]);
    }

    [Fact]
    public void Tick_of_the_panel_without_the_service_wakes_the_queue()
    {
        Assert.Equal(200, Actions().Run(Json("""{"action": "tick"}""")).Status);
        Assert.Equal(1, Wakes);
    }

    [Fact]
    public void Retry_can_be_taken_back_until_the_queue_takes_it()
    {
        Add("a");
        var (_, retry) = Run("retry", new JsonObject { ["id"] = "a" });
        var undo = JsonRead.Str(retry["undo"]);

        var (status, body) = Run("undo", new JsonObject { ["value"] = undo });
        Assert.Equal((200, "retry"), (status, JsonRead.AsString(body["cmd"])));
        Assert.Empty(TakeCommands());

        Assert.Equal(409, Run("undo", new JsonObject { ["value"] = undo }).Status);
        Assert.Equal(400, Run("retry").Status); // without a task id
    }

    [Fact]
    public void Red_base_actions_need_the_red_base_pause()
    {
        Assert.Equal(409, Run("accept_red").Status);
        var q = Store.Queue();
        ((JsonObject)q["pauses"]!)["integration_red"] = new JsonObject { ["at"] = Time.Iso(Clock), ["until"] = null };
        Store.SaveQueue(q);

        Assert.Equal(200, Run("fix_base").Status);
        Assert.Equal("fix_base", JsonRead.AsString(Assert.Single(TakeCommands())["cmd"]));
        Assert.Equal(1, Wakes);
    }

    [Fact]
    public void Server_texts_follow_the_language()
    {
        Environment.SetEnvironmentVariable("AIFLOW_LANG", "en");
        Lang.Forget();
        Add("a");
        Patch("a", new JsonObject { ["state"] = "merged" });

        Assert.Equal((400, "unknown action"), AsPair(Run("nope")));
        Assert.Equal(
            (400, "the task is already finished — give a new one"),
            AsPair(Run("amend", new JsonObject { ["id"] = "a", ["value"] = "x" })));

        Environment.SetEnvironmentVariable("AIFLOW_LANG", "ru");
        Lang.Forget();

        Assert.Equal((400, "неизвестное действие"), AsPair(Run("nope")));
    }

    private static (int Status, string Error) AsPair((int Status, JsonObject Body) reply) =>
        (reply.Status, JsonRead.Str(reply.Body["error"]));

    [Fact]
    public void Hold_and_unhold_queue_a_command()
    {
        Add("a");
        Assert.Equal(200, Run("hold", new JsonObject { ["id"] = "a" }).Status);
        Assert.Equal(200, Run("unhold", new JsonObject { ["id"] = "a" }, "remote:alice").Status);

        Assert.Equal(
            [("hold", "a", "из панели"), ("unhold", "a", string.Empty)],
            TakeCommands().Select(c => (JsonRead.Str(c["cmd"]), JsonRead.Str(c["id"]), JsonRead.Str(c["reason"]))));
        Patch("a", new JsonObject { ["state"] = "merged" });
        Assert.Equal(400, Run("hold", new JsonObject { ["id"] = "a" }).Status);
    }

    [Fact]
    public void Auto_approve_queues_a_command_with_its_author_and_names_why_a_task_cannot_have_it()
    {
        Add("a");
        Assert.Equal(200, Run("auto_approve", new JsonObject { ["id"] = "a", ["value"] = true }).Status);
        Assert.Equal(200, Run("auto_approve", new JsonObject { ["id"] = "a", ["value"] = false }, "remote:alice").Status);
        Assert.Equal(
            [("auto_approve", "a", true, "panel"), ("auto_approve", "a", false, "remote: alice")],
            TakeCommands().Select(c => (JsonRead.Str(c["cmd"]), JsonRead.Str(c["id"]), (bool)c["on"]!, JsonRead.Str(c["by"]))));

        Assert.Equal(400, Run("auto_approve", new JsonObject { ["id"] = "a", ["value"] = "yes" }).Status);
        Assert.Equal(400, Run("auto_approve", new JsonObject { ["id"] = "a" }).Status);
        Assert.Equal(400, Run("auto_approve", new JsonObject { ["id"] = "zz", ["value"] = true }).Status);
        Patch("a", new JsonObject { ["interactive"] = true });
        Assert.Equal((400, "автоодобрение недоступно: это интерактивная сессия: в ней решаете вы"),
            AsPair(Run("auto_approve", new JsonObject { ["id"] = "a", ["value"] = true })));
        Assert.Empty(TakeCommands());
    }

    [Fact]
    public void Task_action_of_the_service_panel_clears_the_notification_of_the_task()
    {
        var host = new ServiceHost(Seams);
        var actions = PanelHost.ActionsOf(new LocalProjects(() => [Root], Clock), host, null, Seams);
        Add("a");
        Add("b");
        host.Toasts.Add([
            new ToastItem("aiflow", "a: план готов", null, [], true, ("a", Key)),
            new ToastItem("aiflow", "b: план готов", null, [], true, ("b", Key)),
        ]);
        host.Toasts.Flush();

        Assert.Equal(200, Run("hold", new JsonObject { ["id"] = "a" }, actions: actions).Status);
        Assert.Equal(200, Run("get_settings", new JsonObject { ["id"] = "b" }, actions: actions).Status); // not a task action
        Patch("b", new JsonObject { ["state"] = "merged" });
        Assert.Equal(400, Run("hold", new JsonObject { ["id"] = "b" }, actions: actions).Status); // a refusal does not count

        Assert.Equal([("a", Key)], Cleared);
    }

    [Fact]
    public void Amend_of_a_remote_user_names_the_author()
    {
        Add("a");
        Assert.Equal(400, Run("amend", new JsonObject { ["id"] = "a", ["value"] = "  " }).Status);
        Assert.Equal(200, Run("amend", new JsonObject { ["id"] = "a", ["value"] = " more " }, "remote:alice").Status);

        var cmd = Assert.Single(TakeCommands());
        Assert.Equal(("amend", "more", "remote: alice"), (JsonRead.Str(cmd["cmd"]), JsonRead.Str(cmd["text"]), JsonRead.Str(cmd["author"])));
    }

    [Fact]
    public void Add_files_saves_them_and_amends_the_task_with_their_paths()
    {
        Add("a");
        var b64 = Convert.ToBase64String("log line"u8.ToArray());
        var files = new JsonArray(
            new JsonObject { ["name"] = "../build.log", ["data"] = b64 },
            new JsonObject { ["name"] = "build.log", ["data"] = b64 });

        var (status, body) = Run("add_files", new JsonObject
        {
            ["id"] = "a",
            ["value"] = new JsonObject { ["files"] = files.DeepClone(), ["note"] = "see the error" },
        });

        Assert.Equal(200, status);
        Assert.Equal(["build.log", "build (2).log"], ((JsonArray)body["files"]!).Select(x => JsonRead.Str(x)));
        var folder = Path.Combine(Store.Runs, "a", "files");
        Assert.Equal("log line", File.ReadAllText(Path.Combine(folder, "build.log")));
        var cmd = Assert.Single(TakeCommands());
        Assert.Equal(("amend", "a", "panel"), (JsonRead.Str(cmd["cmd"]), JsonRead.Str(cmd["id"]), JsonRead.Str(cmd["source"])));
        Assert.Contains(Path.Combine(folder, "build (2).log"), JsonRead.Str(cmd["text"]), StringComparison.Ordinal);
        Assert.Contains("see the error", JsonRead.Str(cmd["text"]), StringComparison.Ordinal);

        var bad = Run("add_files", new JsonObject
        {
            ["id"] = "a",
            ["value"] = new JsonObject { ["files"] = new JsonArray(new JsonObject { ["name"] = "x", ["data"] = "%%%" }) },
        });
        Assert.Equal((400, "файл повреждён при передаче"), (bad.Status, JsonRead.AsString(bad.Body["error"])));
        Patch("a", new JsonObject { ["state"] = "merged" });
        Assert.Equal(400, Run("add_files", new JsonObject { ["id"] = "a", ["value"] = new JsonObject { ["files"] = files } }).Status);
    }

    [Fact]
    public void Enqueue_makes_the_id_from_the_title()
    {
        string Enqueue(string title)
        {
            var (status, body) = Run("enqueue", new JsonObject { ["value"] = new JsonObject { ["title"] = title, ["text"] = "сделать" } },
                "remote:bob");
            Assert.Equal(200, status);
            return JsonRead.Str(body["id"]);
        }

        Assert.Equal("fix-the-cart-total", Enqueue("Fix the Cart total!"));
        Assert.Equal("fix-the-cart-total-2", Enqueue("Fix the cart total"));
        Assert.Matches("^task-[0-9a-f]{6}$", Enqueue("Починить корзину"));
        var longId = Enqueue(string.Concat(Enumerable.Repeat("word ", 30)));
        Assert.True(longId.Length <= 40);
        Assert.False(longId.EndsWith('-'));
        Assert.Equal("сделать", JsonRead.AsString(Store.Task("fix-the-cart-total")!["text"]));
        Assert.Contains("remote: bob", JsonRead.Str(LoggedEvents().Last(e => JsonRead.AsString(e["kind"]) == "enqueued")["text"]),
            StringComparison.Ordinal);
        Run("enqueue", Json("""{"value": {"title": "forged", "text": "x", "queued_by": {"plugin": "acme", "key": "1"}}}"""));
        Assert.False(Store.Task("forged")!.ContainsKey("queued_by")); // only the service says that a plugin queued it
        Assert.Equal(400, Run("enqueue", new JsonObject { ["value"] = new JsonObject { ["title"] = "x", ["text"] = " " } }).Status);
        Assert.Equal(400, Run("enqueue", new JsonObject { ["value"] = "text" }).Status);
    }

    [Fact]
    public void Enqueue_of_a_goal_takes_its_rounds()
    {
        (int Status, JsonObject Body) Enqueue(JsonObject value) => Run("enqueue", new JsonObject { ["value"] = value }, "remote:bob");

        var (status, body) = Enqueue(new JsonObject { ["title"] = "Notes app", ["text"] = "сделать", ["kind"] = "goal", ["goal_rounds"] = 5 });
        Assert.Equal(200, status);
        var goal = Store.Task(JsonRead.Str(body["id"]))!;
        Assert.Equal(("goal", 5), (JsonRead.Str(goal["kind"]), JsonRead.Int(goal["goal_max_rounds"])));

        var (_, task) = Enqueue(new JsonObject { ["title"] = "Plain", ["text"] = "сделать", ["kind"] = "task" });
        Assert.Equal("task", JsonRead.Str(Store.Task(JsonRead.Str(task["id"]))!["kind"]));
        Assert.Equal(400, Enqueue(new JsonObject { ["title"] = "x", ["text"] = "y", ["kind"] = "epic" }).Status);
        Assert.Equal(400, Enqueue(new JsonObject { ["title"] = "x", ["text"] = "y", ["kind"] = "goal", ["goal_rounds"] = 0 }).Status);
        // the rounds of a plain task mean nothing: it stays a task
        var (status2, plain) = Enqueue(new JsonObject { ["title"] = "Other", ["text"] = "y", ["goal_rounds"] = 5 });
        Assert.Equal(200, status2);
        var other = Store.Task(JsonRead.Str(plain["id"]))!;
        Assert.Equal(("task", null), (JsonRead.Str(other["kind"]), JsonRead.Int(other["goal_max_rounds"])));
    }

    [Fact]
    public void Enqueue_with_the_design_first_needs_the_ui_preview()
    {
        (int Status, JsonObject Body) Enqueue(string title, string kind = "task") => Run("enqueue", new JsonObject
        {
            ["value"] = new JsonObject { ["title"] = title, ["text"] = "сделать", ["kind"] = kind, ["design"] = true },
        });

        var (status, body) = Enqueue("No preview");
        Assert.Equal((400, DesignStage.NoPreviewText()), (status, JsonRead.AsString(body["error"])));
        Assert.Null(Store.Task("no-preview"));

        Store.SetConfig("ui_preview", new JsonObject { ["command"] = "npm run storybook" });
        Assert.Equal(200, Enqueue("With preview").Status);
        Assert.True(DesignStage.Pending(Store.Task("with-preview")!));

        // a goal has no design stage
        Assert.Equal(200, Enqueue("A goal", "goal").Status);
        Assert.False(Store.Task("a-goal")!.ContainsKey("design"));
    }

    [Fact]
    public void Goal_rounds_queue_a_command_for_an_unfinished_goal()
    {
        Add("g", new JsonObject { ["kind"] = "goal", ["state"] = "needs_human" });
        Add("a");

        Assert.Equal(200, Run("goal_rounds", new JsonObject { ["id"] = "g", ["value"] = 5 }, "remote:bob").Status);
        var cmd = Assert.Single(TakeCommands());
        Assert.Equal(("goal_rounds", "g", 5), (JsonRead.Str(cmd["cmd"]), JsonRead.Str(cmd["id"]), JsonRead.Int(cmd["n"])));
        Assert.Equal(1, Wakes);

        Assert.Equal(400, Run("goal_rounds", new JsonObject { ["id"] = "a", ["value"] = 5 }).Status);
        foreach (var bad in new JsonNode?[] { 0, 101, "five", true, null })
        {
            Assert.Equal(400, Run("goal_rounds", new JsonObject { ["id"] = "g", ["value"] = bad }).Status);
        }

        Patch("g", new JsonObject { ["state"] = "done" });
        Assert.Equal(400, Run("goal_rounds", new JsonObject { ["id"] = "g", ["value"] = 5 }).Status);
        Assert.Empty(TakeCommands());
    }

    [Fact]
    public void Task_id_of_a_title_cuts_and_numbers()
    {
        Assert.Matches("^task-[0-9a-f]{6}$", QueueIntake.TaskIdFor(Store, string.Empty));
        var forty = new string('a', 45);
        Assert.Equal(new string('a', 40), QueueIntake.TaskIdFor(Store, forty));
        Add(new string('a', 40));
        Assert.Equal(new string('a', 38) + "-2", QueueIntake.TaskIdFor(Store, forty));
        Directory.CreateDirectory(Path.Combine(Store.Runs, "taken"));
        Assert.Equal("taken-2", QueueIntake.TaskIdFor(Store, "Taken"));
    }

    [Fact]
    public void Get_settings_hides_the_test_command_and_the_node_from_remote()
    {
        Store.SetConfig("test_command", "pytest -q");

        var (status, remote) = Run("get_settings", origin: "remote:bob");
        Assert.Equal(200, status);
        Assert.False(remote.ContainsKey("test_command"));
        Assert.False(remote.ContainsKey("node"));
        Assert.Equal(["deepseek/deepseek-chat", "openai/gpt-5"], ((JsonArray)remote["models"]!).Select(x => JsonRead.Str(x)));

        var (_, local) = Run("get_settings");
        Assert.Equal("pytest -q", JsonRead.AsString(local["test_command"]));
        Assert.Equal("not_joined", JsonRead.AsString(local["node"]!["status"]));
        Assert.Equal("sonnet", JsonRead.AsString(local["coordinator_model"]));
    }

    [Fact]
    public void Model_list_is_kept_ten_minutes_and_refresh_reloads_it()
    {
        var actions = Actions();
        Run("get_settings", actions: actions);
        Run("get_settings", actions: actions);
        Assert.Equal(1, ModelRuns);

        Clock.Now += TimeSpan.FromSeconds(601);
        Run("get_settings", actions: actions);
        Assert.Equal(2, ModelRuns);

        Run("get_settings", new JsonObject { ["refresh"] = true }, actions: actions);
        Assert.Equal(3, ModelRuns);
    }

    [Fact]
    public void Model_list_without_opencode_plugin_is_empty()
    {
        Aiflow.Core.CliTools.CliRegistry.Current = Aiflow.Core.CliTools.CliRegistry.Empty;
        var (_, body) = Run("get_settings");

        Assert.Empty((JsonArray)body["models"]!);
    }

    [Fact]
    public void Reviewer_model_is_checked_as_provider_slash_model()
    {
        Assert.Equal(400, Run("set_reviewer_model", new JsonObject { ["value"] = "deepseek" }).Status);
        Assert.Equal(400, Run("set_reviewer_model", new JsonObject { ["value"] = "deepseek/deepseek-chta" }).Status);
        Assert.Equal(200, Run("set_reviewer_model", new JsonObject { ["value"] = "deepseek/deepseek-chat" }).Status);
        Assert.Equal("deepseek/deepseek-chat", JsonRead.AsString(Store.Config()["reviewer_model"]));

        OpencodeFound = false;
        Assert.Equal(200, Run("set_reviewer_model", new JsonObject { ["value"] = "acme/any-model" }).Status);
        Assert.Equal("acme/any-model", JsonRead.AsString(Store.Config()["reviewer_model"]));
        Assert.Equal(200, Run("set_reviewer_model", new JsonObject { ["value"] = string.Empty }).Status);
        Assert.Equal(string.Empty, JsonRead.AsString(Store.Config()["reviewer_model"]));
    }

    [Fact]
    public void Explorer_coordinator_and_test_command_settings()
    {
        Assert.Equal(400, Run("set_explorer", new JsonObject { ["value"] = "other" }).Status);
        Assert.Equal(200, Run("set_explorer", new JsonObject { ["value"] = "project" }).Status);
        Assert.Equal("project", JsonRead.AsString(Store.Config()["explorer"]));
        Assert.Equal(200, Run("set_explorer", new JsonObject { ["value"] = "takt" }).Status);
        Assert.Equal("takt", JsonRead.AsString(Store.Config()["explorer"]));
        Assert.Equal(200, Run("set_explorer", new JsonObject { ["value"] = "project" }).Status);
        Assert.Equal(200, Run("set_explorer", new JsonObject { ["value"] = "aiflow" }).Status);
        Assert.Equal("takt", JsonRead.AsString(Store.Config()["explorer"]));

        var (status, body) = Run("set_coordinator_model", new JsonObject { ["model"] = "opus", ["effort"] = "high" });
        Assert.Equal((200, "opus", "high"), (status, JsonRead.AsString(body["coordinator_model"]), JsonRead.AsString(body["coordinator_effort"])));

        Assert.Equal(200, Run("set_test_command", new JsonObject { ["value"] = "make  check" }).Status);
        Assert.Equal("make check", JsonRead.AsString(Store.Config()["test_command"]));
        Assert.Equal(1, Wakes);
    }

    [Fact]
    public void After_needs_a_task()
    {
        Add("a");
        Add("b");
        Assert.Equal(400, Run("after", new JsonObject { ["id"] = "a", ["value"] = " - " }).Status);
        Assert.Equal(200, Run("after", new JsonObject { ["id"] = "a", ["value"] = "b" }).Status);
        Assert.Equal(1, Wakes);
    }

    [Fact]
    public void Rerun_ci_reruns_each_failed_run_once()
    {
        Add("a", new JsonObject
        {
            ["ci_checks"] = Checks(("unit", "failure", 7), ("e2e", "timed_out", 7), ("build", "startup_failure", 8),
                ("lint", "success", 9), ("ext", "failure", null)),
        });

        var (status, body) = Run("rerun_ci", new JsonObject { ["id"] = "a" }, "remote:bob");

        Assert.Equal((200, "[7,8]"), (status, body["runs"]!.ToJsonString()));
        Assert.Equal([["run", "rerun", "7", "--failed"], ["run", "rerun", "8", "--failed"]], Gh.Calls.Select(c => c.ToList()));
    }

    [Fact]
    public void Rerun_ci_without_failed_jobs_is_a_conflict_and_a_gh_failure_is_502()
    {
        Add("a", new JsonObject { ["ci_checks"] = Checks(("unit", "success", 7), ("ext", "failure", null), ("x", "cancelled", 7)) });
        Add("b");
        Assert.Equal(409, Run("rerun_ci", new JsonObject { ["id"] = "a" }).Status);
        Assert.Equal(409, Run("rerun_ci", new JsonObject { ["id"] = "b" }).Status);
        Assert.Empty(Gh.Calls);

        Add("c", new JsonObject { ["ci_checks"] = Checks(("unit", "failure", 7)) });
        Gh.CallRc = 1;
        var (status, body) = Run("rerun_ci", new JsonObject { ["id"] = "c" });
        Assert.Equal((502, "gh failed"), (status, JsonRead.AsString(body["error"])));
    }

    [Fact]
    public void Rerun_ci_answers_with_the_message_of_gh()
    {
        Add("a", new JsonObject { ["ci_checks"] = Checks(("unit", "failure", 7)) });
        Gh.CallRc = 1;
        Gh.CallError = "run 7 cannot be rerun; it is still in progress";

        var (status, body) = Run("rerun_ci", new JsonObject { ["id"] = "a" });

        Assert.Equal((502, "run 7 cannot be rerun; it is still in progress"), (status, JsonRead.AsString(body["error"])));
    }

    private const string Deploy = ".github/workflows/deploy.yml";

    // the list that the queue keeps: one workflow with an input of each type
    private void ManualDeploy(string branch = "master")
    {
        var q = Store.Queue();
        q["manual_workflows"] = new JsonObject
        {
            ["branch"] = branch,
            ["list"] = JsonNode.Parse($$"""
                [{"id": 5, "path": "{{Deploy}}", "name": "deploy", "last": null, "inputs": [
                  {"name": "version", "type": "string", "required": true, "default": "", "options": []},
                  {"name": "note", "type": "string", "required": false, "default": "hello", "options": []},
                  {"name": "dry", "type": "boolean", "required": false, "default": "true", "options": []},
                  {"name": "target", "type": "choice", "required": false, "default": "", "options": ["staging", "production"]},
                  {"name": "count", "type": "number", "required": false, "default": "", "options": []},
                  {"name": "place", "type": "environment", "required": false, "default": "", "options": []}]}]
                """),
        };
        Store.SaveQueue(q);
    }

    private (int Status, JsonObject Body) Start(string inputs, string path = Deploy, string origin = "remote:bob") =>
        Run("run_workflow", new JsonObject
        {
            ["value"] = new JsonObject { ["path"] = path, ["branch"] = "other", ["ref"] = "other", ["inputs"] = JsonNode.Parse(inputs) },
        }, origin);

    [Fact]
    public void Run_workflow_starts_it_on_the_base_branch_with_the_inputs()
    {
        ManualDeploy();
        Gh.StartedUrl = "https://github.com/acme/webshop/actions/runs/12";

        var (status, body) = Start("""{"version": "@1.2", "note": "", "dry": "false", "target": "", "count": "", "place": ""}""");

        Assert.Equal((200, Gh.StartedUrl), (status, JsonRead.AsString(body["url"])));
        var (path, branch, inputs) = Assert.Single(Gh.Started);
        Assert.Equal((Deploy, "master"), (path, branch));
        // the cleared text goes as it is, the empty values of the other types are left out
        Assert.Equal(new Dictionary<string, string> { ["version"] = "@1.2", ["note"] = "", ["dry"] = "false" }, inputs);
        Assert.Contains(Store.PendingCommands(), c => JsonRead.AsString(c!["cmd"]) == "workflow_started");
    }

    [Fact]
    public void Run_workflow_answers_without_the_address_when_gh_does_not_tell_it()
    {
        ManualDeploy();

        var (status, body) = Start("""{"version": "1", "target": "production", "count": "-2.5e1", "place": "eu"}""", origin: LocalActions.Panel);

        Assert.Equal(200, status);
        Assert.True(body.ContainsKey("url"));
        Assert.Null(body["url"]);
        Assert.Equal("-2.5e1", Assert.Single(Gh.Started).Inputs["count"]);
    }

    [Theory]
    [InlineData("""{"version": "1", "extra": "x"}""")]
    [InlineData("""{"version": 1}""")]
    [InlineData("""{"version": null}""")]
    [InlineData("""{"version": " "}""")]
    [InlineData("""{}""")]
    [InlineData("""{"version": "1", "dry": "yes"}""")]
    [InlineData("""{"version": "1", "dry": ""}""")]
    [InlineData("""{"version": "1", "target": "moon"}""")]
    [InlineData("""{"version": "1", "count": "two"}""")]
    [InlineData("""{"version": "1", "count": "Infinity"}""")]
    [InlineData("""[]""")]
    public void Run_workflow_refuses_wrong_inputs(string inputs)
    {
        ManualDeploy();

        Assert.Equal(400, Start(inputs).Status);
        Assert.Empty(Gh.Started);
        Assert.Empty(Store.PendingCommands());
    }

    [Fact]
    public void Run_workflow_starts_only_what_the_queue_lists_for_the_base_branch()
    {
        const string Good = """{"version": "1"}""";
        Assert.Equal(409, Start(Good).Status);
        ManualDeploy();
        Assert.Equal(409, Start(Good, ".github/workflows/other.yml").Status);
        Assert.Equal(409, Run("run_workflow").Status);
        ManualDeploy("release"); // the base branch was changed, and no pass has read its list yet
        Assert.Equal(409, Start(Good).Status);
        Assert.Empty(Gh.Started);
    }

    [Fact]
    public void Run_workflow_answers_with_the_message_of_gh()
    {
        ManualDeploy();
        Gh.StartError = "HTTP 403: Resource not accessible by personal access token";

        var (status, body) = Start("""{"version": "1"}""");

        Assert.Equal((502, Gh.StartError), (status, JsonRead.AsString(body["error"])));
        Assert.Empty(Store.PendingCommands());
    }

    [Fact]
    public void Rerun_script_queues_a_command_and_checks_conditions()
    {
        Store.SetConfig("after_merge", new JsonArray("x", "y"));
        Add("a", new JsonObject
        {
            ["state"] = "merged",
            ["after_merge"] = new JsonObject { ["wanted"] = "w", ["status"] = "failed", ["scripts"] = new JsonArray() },
        });
        Add("b", new JsonObject { ["state"] = "in_review" });
        Add("c", new JsonObject { ["state"] = "merged", ["after_merge"] = new JsonObject { ["wanted"] = "w" } });

        (int, JsonObject) Rerun(string tid, int index) =>
            Run("rerun_script", new JsonObject { ["id"] = tid, ["hook"] = "after_merge", ["index"] = index });

        Assert.Equal(200, Rerun("a", 1).Item1);
        Assert.Equal(("rerun_script", "a", 1),
            TakeCommands().Select(c => (JsonRead.Str(c["cmd"]), JsonRead.Str(c["id"]), (int)c["index"]!)).Single());
        foreach (var (tid, index) in new[] { ("a", 2), ("a", -1), ("b", 0), ("c", 0) })
        {
            Assert.Equal(409, Rerun(tid, index).Item1);
        }

        Assert.Empty(TakeCommands());
    }

    [Fact]
    public void Cancel_of_a_task_without_a_session_finishes_it_and_does_not_wake_the_queue()
    {
        Add("a");

        var (status, body) = Run("cancel", new JsonObject { ["id"] = "a" });

        Assert.Equal(200, status);
        Assert.Empty((JsonArray)body["warnings"]!);
        Assert.Equal(["a"], ((JsonArray)body["cancelled"]!).Select(x => JsonRead.Str(x)));
        Assert.False(JsonRead.Truthy(body["queued"]));
        Assert.Equal("cancelled", JsonRead.Str(Store.Task("a")!["state"]));
        Assert.Equal(0, Wakes); // nothing was freed: no pass is needed
    }

    [Fact]
    public void Cancel_with_a_review_lock_wakes_the_queue()
    {
        Add("a", new JsonObject { ["state"] = "in_review" });
        var q = Store.Queue();
        q["review_locks"] = new JsonArray("a");
        Store.SaveQueue(q);

        Assert.Equal(200, Run("cancel", new JsonObject { ["id"] = "a" }).Status);

        Assert.Equal(1, Wakes);
        Assert.Empty((JsonArray)Store.Queue()["review_locks"]!);
    }

    [Fact]
    public void Cancel_while_a_pass_holds_the_lock_goes_to_the_queue_and_wakes_it()
    {
        Add("a");
        Add("b", new JsonObject { ["depends_on"] = new JsonArray("a") });
        // the real clock: a lock stamped by the fake clock would look like one of a reused pid and be taken over
        var pass = new FileLock(Path.Combine(Store.Runs, "tick.lock"), staleMinutes: 15);
        Assert.True(pass.Acquire(1));
        try
        {
            var value = """{"with_dependents": true, "confirmed": ["b"]}""";
            var (status, body) = Run("cancel", new JsonObject { ["id"] = "a", ["value"] = value });

            Assert.Equal(200, status);
            Assert.True(JsonRead.Truthy(body["queued"]));
            Assert.Empty((JsonArray)body["cancelled"]!);
        }
        finally
        {
            pass.Release();
        }

        Assert.Equal("new", JsonRead.Str(Store.Task("a")!["state"])); // nothing changed yet
        Assert.Equal(1, Wakes);
        var cmd = TakeCommands().Single();
        Assert.Equal(("cancel", "a", true, "panel"),
            (JsonRead.Str(cmd["cmd"]), JsonRead.Str(cmd["id"]), JsonRead.Truthy(cmd["with_dependents"]), JsonRead.Str(cmd["source"])));
        Assert.Equal(["b"], ((JsonArray)cmd["confirmed"]!).Select(x => JsonRead.Str(x)));
    }

    [Fact]
    public void Cancel_with_dependents_takes_the_confirmed_ones_and_refuses_an_unseen_one()
    {
        Add("a");
        Add("b", new JsonObject { ["depends_on"] = new JsonArray("a") });
        Add("c", new JsonObject { ["depends_on"] = new JsonArray("b") });

        var (refused, _) = Run("cancel", new JsonObject { ["id"] = "a", ["value"] = """{"with_dependents": true, "confirmed": ["b"]}""" });
        Assert.NotEqual(200, refused);
        Assert.Equal("new", JsonRead.Str(Store.Task("a")!["state"])); // the check comes before any change

        var (status, body) = Run("cancel", new JsonObject { ["id"] = "a", ["value"] = """{"with_dependents": true, "confirmed": ["b", "c"]}""" });

        Assert.Equal(200, status);
        Assert.Equal(["a", "b", "c"], ((JsonArray)body["cancelled"]!).Select(x => JsonRead.Str(x)).Order());
        Assert.All((string[])["a", "b", "c"], id => Assert.Equal("cancelled", JsonRead.Str(Store.Task(id)!["state"])));
    }

    [Fact]
    public void Cancel_preview_lists_the_open_dependents()
    {
        Add("a");
        Add("b", new JsonObject { ["depends_on"] = new JsonArray("a"), ["title"] = "Use the api", ["state"] = "in_progress" });
        Add("c", new JsonObject { ["depends_on"] = new JsonArray("a"), ["state"] = "merged" });

        var (status, body) = Run("cancel_preview", new JsonObject { ["id"] = "a" });

        Assert.Equal(200, status);
        var row = Assert.Single((JsonArray)body["dependents"]!)!;
        Assert.Equal((string.Empty, "b", "Use the api"), (JsonRead.Str(row["project"]), JsonRead.Str(row["id"]), JsonRead.Str(row["title"])));
        Assert.False(string.IsNullOrEmpty(JsonRead.Str(row["label"])));
        Assert.Equal("new", JsonRead.Str(Store.Task("a")!["state"]));
    }

    [Fact]
    public void Allow_paths_applies_at_once_and_hurries_the_queue()
    {
        Add("a", new JsonObject { ["state"] = "in_progress" });

        var (status, _) = Run("allow_paths", new JsonObject { ["id"] = "a", ["value"] = ".github/workflows/ci.yml,\n docs/**" });

        Assert.Equal(200, status);
        Assert.Equal([".github/workflows/ci.yml", "docs/**"],
            ((JsonArray)Store.Task("a")!["allowed_protected_paths"]!).Select(x => JsonRead.Str(x)));
        Assert.Equal("paths_allowed", JsonRead.AsString(Assert.Single(TakeCommands())["cmd"]));
        Assert.True(Wakes >= 1);
    }

    [Fact]
    public void Allow_paths_goes_through_the_queue_or_apply_seam_and_refuses_bad_paths()
    {
        Add("a", new JsonObject { ["state"] = "in_progress" });
        var queued = new List<JsonObject>();
        var actions = Actions(Seams with { QueueOrApply = (_, cmd) => queued.Add(cmd) });

        Assert.Equal(200, Run("allow_paths", new JsonObject { ["id"] = "a", ["value"] = new JsonArray("src/a.cs") }, actions: actions).Status);
        Assert.Equal("paths_allowed", JsonRead.AsString(Assert.Single(queued)["cmd"]));
        Assert.Empty(TakeCommands());

        Assert.Equal(400, Run("allow_paths", new JsonObject { ["id"] = "a", ["value"] = "**" }, actions: actions).Status);
        Assert.Equal(400, Run("allow_paths", new JsonObject { ["id"] = "a", ["value"] = "../x" }, actions: actions).Status);
    }

    [Fact]
    public void Open_url_takes_only_web_links()
    {
        Assert.Equal(200, Run("open_url", new JsonObject { ["value"] = "https://example.test/pr/1" }).Status);
        Assert.Equal(400, Run("open_url", new JsonObject { ["value"] = "file:///C:/Windows/notepad.exe" }).Status);
        Assert.Equal(400, Run("open_url", new JsonObject { ["value"] = "javascript:alert(1)" }).Status);
        Assert.Equal(400, Run("open_url", new JsonObject { ["value"] = "example.test" }).Status);
        Assert.Equal(["https://example.test/pr/1"], Opened);
    }

    [Fact]
    public void Open_url_lets_the_browser_take_the_foreground_before_it_opens_a_web_link_only()
    {
        var grantsAtOpen = new List<int>();
        var seams = Seams with
        {
            ShellOpen = url =>
            {
                grantsAtOpen.Add(Windows.Grants.Count);
                return true;
            },
        };

        Assert.Equal(400, Run("open_url", new JsonObject { ["value"] = "file:///C:/Windows/notepad.exe" }, actions: Actions(seams)).Status);
        Assert.Equal(400, Run("open_url", new JsonObject { ["value"] = "javascript:alert(1)" }, actions: Actions(seams)).Status);
        Assert.Empty(Windows.Grants);

        Assert.Equal(200, Run("open_url", new JsonObject { ["value"] = "https://example.test/pr/1" }, actions: Actions(seams)).Status);
        Assert.Equal(["any"], Windows.Grants);
        Assert.Equal([1], grantsAtOpen);
    }

    [Fact]
    public void Open_folder_opens_the_project_root_only()
    {
        Assert.Equal(200, Run("open_folder", new JsonObject { ["value"] = "/elsewhere" }).Status);
        Assert.Equal([Root], Opened);
        Assert.Equal([Root], Windows.Explorers);

        ShellOk = false;
        Assert.Equal(400, Run("open_folder").Status);
    }

    [Fact]
    public void Open_attached_folder_opens_only_a_configured_folder_on_disk()
    {
        var design = Path.Combine(Project.Tmp, "design");
        var gone = Path.Combine(Project.Tmp, "gone");
        Directory.CreateDirectory(design);
        Project.Store.UpdateConfig(new Dictionary<string, JsonNode?>
        {
            ["folders"] = new JsonArray(
                new JsonObject { ["path"] = design, ["label"] = "UI", ["roles"] = new JsonArray("worker") },
                new JsonObject { ["path"] = gone, ["label"] = "Old", ["roles"] = new JsonArray("worker") }),
        }, []);

        Assert.Equal(200, Run("open_attached_folder", new JsonObject { ["value"] = design + Path.DirectorySeparatorChar }).Status);
        Assert.Equal([design], Opened);

        var (status, body) = Run("open_attached_folder", new JsonObject { ["value"] = Path.Combine(Project.Tmp, "other") });
        Assert.Equal((400, Lang.L("папка не подключена к проекту", "the folder is not attached to the project")), (status, JsonRead.Str(body["error"])));
        Assert.Equal(400, Run("open_attached_folder", new JsonObject { ["value"] = "design" }).Status);
        Assert.Equal(400, Run("open_attached_folder").Status);
        (status, body) = Run("open_attached_folder", new JsonObject { ["value"] = gone });
        Assert.Equal((400, Lang.L("папки нет на диске", "the folder is not on disk")), (status, JsonRead.Str(body["error"])));
        Assert.Equal([design], Opened);
    }

    [Fact]
    public void Opener_OpenFile_opens_existing_file_with_foreground_grant_and_rejects_missing_or_directory()
    {
        var file = Path.Combine(Root, "notes.txt");
        File.WriteAllText(file, "hello");
        var missing = Path.Combine(Root, "missing.txt");
        var grantsAtOpen = new List<int>();
        var opened = new List<string>();
        var seams = Seams with
        {
            ShellOpen = p =>
            {
                grantsAtOpen.Add(Windows.Grants.Count);
                opened.Add(p);
                return true;
            },
        };
        var opener = new Desktop.Opener(seams);

        Assert.False(opener.OpenFile(missing));
        Assert.False(opener.OpenFile(Root));
        Assert.Empty(Windows.Grants);
        Assert.Empty(opened);

        Assert.True(opener.OpenFile(file));
        Assert.Equal(["any"], Windows.Grants);
        Assert.Equal([1], grantsAtOpen);
        Assert.Equal([file], opened);
    }

    [Fact]
    public void OpenFile_normalizes_drive_paths_and_resolves_relative_paths()
    {
        Assert.Equal("C:/foo/bar.cs", PanelActions.NormalizeWindowsDrivePath("/C:/foo/bar.cs"));
        Assert.Equal(@"c:\foo\bar.cs", PanelActions.NormalizeWindowsDrivePath(@"/c:\foo\bar.cs"));
        Assert.Equal("/etc/hosts", PanelActions.NormalizeWindowsDrivePath("/etc/hosts"));
        Assert.Equal(@"C:\foo\bar.cs", PanelActions.NormalizeWindowsDrivePath(@"C:\foo\bar.cs"));

        var rootFile = Path.Combine(Root, "root.txt");
        File.WriteAllText(rootFile, "root");
        var worktree = Path.Combine(Project.Tmp, "wt");
        Directory.CreateDirectory(worktree);
        var wtFile = Path.Combine(worktree, "wt.txt");
        File.WriteAllText(wtFile, "wt");

        Aiflow.Tools.Sessions.HostedSessions.Write(new JsonObject
        {
            ["sid"] = "claude-0000abcd",
            ["tool"] = "claude",
            ["root"] = Root,
            ["cwd"] = worktree,
            ["status"] = "idle",
        });

        Assert.Equal(200, Run("open_file", new JsonObject { ["value"] = "wt.txt", ["sid"] = "claude-0000abcd" }).Status);
        Assert.Equal(200, Run("open_file", new JsonObject { ["value"] = "root.txt" }).Status);
        var absoluteInput = OperatingSystem.IsWindows() ? "/" + rootFile.Replace('\\', '/') : rootFile;
        Assert.Equal(200, Run("open_file", new JsonObject { ["value"] = absoluteInput }).Status);
        Assert.Equal([wtFile, rootFile, rootFile], Opened);
    }

    [Fact]
    public void OpenFile_rejects_missing_directory_unresolvable_relative_executables_and_remote()
    {
        Assert.False(Aiflow.Server.Modes.ActionRegistry.IsRemote("open_file"));
        Assert.False(Aiflow.Server.Modes.NodeCommands.Accepts("open_file"));

        Assert.Equal(400, Run("open_file", new JsonObject { ["value"] = "" }).Status);
        Assert.Equal(400, Run("open_file", new JsonObject { ["value"] = Path.Combine(Root, "missing.txt") }).Status);
        Assert.Equal(400, Run("open_file", new JsonObject { ["value"] = Root }).Status);
        Assert.Equal(400, Run("open_file", new JsonObject { ["value"] = "relative.txt", ["project"] = string.Empty }).Status);

        var winActions = Actions(Seams with { Platform = "windows" });
        foreach (var ext in new[] { ".exe", ".bat", ".cmd", ".ps1", ".lnk", ".EXE" })
        {
            var script = Path.Combine(Root, "run" + ext);
            File.WriteAllText(script, "echo hi");
            var (status, body) = Run("open_file", new JsonObject { ["value"] = script }, actions: winActions);
            Assert.Equal(400, status);
            Assert.NotEmpty(JsonRead.Str(body["error"]));
        }

        Assert.Empty(Opened);
    }

    [Fact]
    public void Set_lang_changes_the_language_of_the_service()
    {
        Environment.SetEnvironmentVariable("AIFLOW_LANG", null); // the variable would win over the saved choice
        Lang.Forget();

        var (status, body) = Run("set_lang", new JsonObject { ["value"] = "en" });
        Assert.Equal((200, "en"), (status, JsonRead.AsString(body["lang"])));

        var bad = Run("set_lang", new JsonObject { ["value"] = "de" });
        Assert.Equal(400, bad.Status);
        Assert.Contains("de", JsonRead.Str(bad.Body["error"]), StringComparison.Ordinal);
    }

    [Fact]
    public void Forget_is_only_for_the_service_panel()
    {
        Assert.Equal(400, Run("forget").Status);

        var forgotten = new List<string>();
        var context = new PanelContext(Seams, new LocalProjects(() => [Root], Clock), wake: () => { }) { Forget = forgotten.Add };
        Assert.Equal(400, new LocalActions(PanelActions.Handlers(context), new LocalProjects(() => [Root], Clock))
            .Run(new JsonObject { ["action"] = "forget", ["project"] = Key }).Status);
        Assert.Empty(forgotten);
    }

    private static void Git(string cwd, params string[] args)
    {
        var p = ProcessRunner.Run(["git", .. args], cwd, 60);
        Assert.True(p.ExitCode == 0, $"git {string.Join(' ', args)}: {p.Stderr}");
    }

    // a fresh folder outside the project of the case; git init when asked
    private static string Folder(bool git)
    {
        var dir = Path.Combine(Path.GetTempPath(), "aiflow-add-" + Guid.NewGuid().ToString("N")[..8], "webshop");
        Directory.CreateDirectory(dir);
        if (git)
        {
            Git(dir, "init", "-q", "-b", "main");
        }

        return dir;
    }

    private static void Drop(string dir) => Aiflow.Testing.TempDirs.Delete(Path.GetDirectoryName(dir)!);

    private static (int Status, JsonObject Body) AddProject(LocalActions actions, string path, string baseBranch = "main", int concurrency = 2,
        int reviews = 2) =>
        actions.Run(new JsonObject
        {
            ["action"] = "add_project",
            ["value"] = new JsonObject
            {
                ["path"] = path,
                ["base"] = baseBranch,
                ["concurrency"] = concurrency,
                ["review_concurrency"] = reviews,
            }.ToJsonString(),
        });

    private LocalActions ServicePanel(List<string> registered, ServiceSeams? seams = null)
    {
        var projects = new LocalProjects(() => [Root, .. registered], Clock);
        var context = new PanelContext(seams ?? Seams, projects, wake: () => { })
        {
            Register = root =>
            {
                registered.Add(root);
                return true;
            },
        };
        return new LocalActions(PanelActions.Handlers(context), projects);
    }

    [Fact]
    public void Probe_tells_a_repository_from_a_plain_folder_and_a_missing_one()
    {
        var repo = Folder(git: true);
        var plain = Folder(git: false);
        try
        {
            Git(repo, "remote", "add", "origin", "https://github.com/acme/webshop.git");
            Directory.CreateDirectory(Path.Combine(repo, "src"));
            var (status, ok) = Run("probe_project", new JsonObject { ["value"] = Path.Combine(repo, "src") });
            Assert.Equal(200, status);
            Assert.Equal(PanelLinks.ProjectKey(repo), PanelLinks.ProjectKey(JsonRead.Str(ok["path"])));
            Assert.Equal((true, true, "main", "webshop", "main", false, false, true), (ok["exists"]!.GetValue<bool>(),
                ok["git"]!.GetValue<bool>(), JsonRead.Str(ok["branch"]), JsonRead.Str(ok["name"]), JsonRead.Str(ok["base"]),
                ok["initialized"]!.GetValue<bool>(), ok["registered"]!.GetValue<bool>(), ok["origin"]!.GetValue<bool>()));
            Assert.Equal("https://github.com/acme/webshop.git", JsonRead.Str(ok["origin_url"]));
            Assert.Contains("main", ((JsonArray)ok["branches"]!).Select(b => JsonRead.Str(b)));

            var bare = Run("probe_project", new JsonObject { ["value"] = plain }).Body;
            Assert.Equal((true, false), (bare["exists"]!.GetValue<bool>(), bare["git"]!.GetValue<bool>()));

            var missing = Run("probe_project", new JsonObject { ["value"] = Path.Combine(plain, "nope") }).Body;
            Assert.False(missing["exists"]!.GetValue<bool>());
        }
        finally
        {
            Drop(repo);
            Drop(plain);
        }
    }

    [Fact]
    public void Probe_marks_a_project_the_panel_already_serves()
    {
        Git(Root, "init", "-q", "-b", "main");

        var body = Run("probe_project", new JsonObject { ["value"] = Root }).Body;

        Assert.True(body["registered"]!.GetValue<bool>());
        Assert.True(body["initialized"]!.GetValue<bool>());
    }

    [Fact]
    public void Probe_of_a_new_repository_takes_the_number_of_reviewers_from_the_defaults_of_the_machine()
    {
        var repo = Folder(git: true);
        try
        {
            AiflowJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["review_concurrency"] = 6 });

            var body = Run("probe_project", new JsonObject { ["value"] = repo }).Body;

            Assert.False(body["initialized"]!.GetValue<bool>());
            Assert.Equal(6, body["review_concurrency"]!.GetValue<int>());
        }
        finally
        {
            Drop(repo);
        }
    }

    [Fact]
    public void Add_sets_up_a_new_repository_and_then_registers_it()
    {
        var repo = Folder(git: true);
        try
        {
            var registered = new List<string>();
            var (status, body) = AddProject(ServicePanel(registered), repo, "develop", 25, 4);

            Assert.Equal(200, status);
            Assert.Equal(PanelLinks.ProjectKey(repo), JsonRead.Str(body["key"]));
            Assert.Equal(PanelLinks.ProjectKey(repo), PanelLinks.ProjectKey(Assert.Single(registered)));
            var cfg = (JsonObject)AiflowJson.Read(Path.Combine(repo, ".takt", "config.json"))!;
            Assert.Equal(("develop", 25, 4), (JsonRead.Str(cfg["base_branch"]), cfg["concurrency"]!.GetValue<int>(),
                cfg["review_concurrency"]!.GetValue<int>()));
            var gitignore = File.ReadAllText(Path.Combine(repo, ".gitignore"));
            Assert.Contains(".takt/", gitignore, StringComparison.Ordinal);
            Assert.DoesNotContain(".claude/worktrees/", gitignore, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(repo, ".claude", "settings.json")));
            Assert.True(File.Exists(Path.Combine(repo, ".claude", "launch.json")));
            Assert.True(File.Exists(Path.Combine(repo, ".github", "workflows", "ci.yml")));
        }
        finally
        {
            Drop(repo);
        }
    }

    [Fact]
    public void Add_refuses_and_does_not_register_when_the_github_labels_are_not_created()
    {
        var repo = Folder(git: true);
        try
        {
            var registered = new List<string>();
            var gh = new Aiflow.Testing.FakeGh { CallRc = 1, CallError = "HTTP 403: Resource not accessible" };
            var seams = Seams with { Which = name => name is "gh" or "wt.exe" ? name : null, Gh = _ => gh };
            var (status, body) = AddProject(ServicePanel(registered, seams), repo);

            Assert.Equal(400, status);
            Assert.Contains("HTTP 403", JsonRead.Str(body["error"]), StringComparison.Ordinal);
            Assert.Empty(registered);

            // the same request again runs the setup again (the labels are tried again) and refuses again
            var calls = gh.Calls.Count;
            Assert.Equal(400, AddProject(ServicePanel(registered, seams), repo).Status);
            Assert.True(gh.Calls.Count > calls);
            Assert.Empty(registered);

            // once gh can create the labels, the add goes through
            gh.CallRc = 0;
            Assert.Equal(200, AddProject(ServicePanel(registered, seams), repo).Status);
            Assert.Single(registered);
        }
        finally
        {
            Drop(repo);
        }
    }

    [Fact]
    public void Add_of_a_set_up_repository_changes_only_what_differs()
    {
        var repo = Folder(git: true);
        try
        {
            var store = new Store(repo, Clock);
            Directory.CreateDirectory(store.Runs);
            var cfg = Settings.DefaultConfig();
            cfg["base_branch"] = "main";
            cfg["reviewer_model"] = "deepseek/deepseek-chat";
            AiflowJson.Write(Path.Combine(store.Runs, "config.json"), cfg);

            var registered = new List<string>();
            Assert.Equal(200, AddProject(ServicePanel(registered), repo, "main", 1, 5).Status);

            var after = store.Config();
            Assert.Equal(("main", 1, 5, "deepseek/deepseek-chat"),
                (JsonRead.Str(after["base_branch"]), after["concurrency"]!.GetValue<int>(),
                after["review_concurrency"]!.GetValue<int>(), JsonRead.Str(after["reviewer_model"])));
            Assert.Equal(5, Run("probe_project", new JsonObject { ["value"] = repo }).Body["review_concurrency"]!.GetValue<int>());
            Assert.False(File.Exists(Path.Combine(repo, ".claude", "launch.json")));  // no init steps
            Assert.Single(registered);
        }
        finally
        {
            Drop(repo);
        }
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-1, 1)]
    [InlineData(1, 0)]
    public void Add_refuses_less_than_one_session_or_reviewer(int sessions, int reviews)
    {
        var repo = Folder(git: true);
        try
        {
            var registered = new List<string>();

            Assert.Equal(400, AddProject(ServicePanel(registered), repo, "main", sessions, reviews).Status);

            Assert.False(Directory.Exists(Path.Combine(repo, ".aiflow")));
            Assert.Empty(registered);
        }
        finally
        {
            Drop(repo);
        }
    }

    [Theory]
    [InlineData("a..b")]
    [InlineData("-x")]
    [InlineData("main.lock")]
    [InlineData("a b")]
    public void Add_refuses_a_base_branch_that_git_does_not_accept(string branch)
    {
        var fresh = Folder(git: true);
        var ready = Folder(git: true);
        try
        {
            var store = new Store(ready, Clock);
            Directory.CreateDirectory(store.Runs);
            AiflowJson.Write(Path.Combine(store.Runs, "config.json"), Settings.DefaultConfig());
            var registered = new List<string>();

            Assert.Equal(400, AddProject(ServicePanel(registered), fresh, branch).Status);
            Assert.Equal(400, AddProject(ServicePanel(registered), ready, branch).Status);

            Assert.False(Directory.Exists(Path.Combine(fresh, ".aiflow")));
            Assert.Equal("master", JsonRead.Str(store.Config()["base_branch"]));
            Assert.Empty(registered);
        }
        finally
        {
            Drop(fresh);
            Drop(ready);
        }
    }

    [Fact]
    public void Setup_refuses_a_base_branch_that_git_does_not_accept_before_it_writes()
    {
        var repo = Folder(git: true);
        try
        {
            var tools = new SetupTools(Seams.Run, null, _ => null, Seams.Gh);

            Assert.Throws<AiflowError>(() => ProjectSetup.Init(repo, new Store(repo, Clock), tools, "a..b"));

            Assert.False(Directory.Exists(Path.Combine(repo, ".aiflow")));
        }
        finally
        {
            Drop(repo);
        }
    }

    [Fact]
    public void Add_refuses_a_folder_without_git_a_registered_project_and_the_one_project_panel()
    {
        var plain = Folder(git: false);
        try
        {
            var registered = new List<string>();
            var noGit = AddProject(ServicePanel(registered), plain);
            Assert.Equal(400, noGit.Status);
            Assert.Contains("git init", JsonRead.Str(noGit.Body["error"]), StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(plain, ".aiflow")));

            Git(Root, "init", "-q", "-b", "main");
            var twice = AddProject(ServicePanel(registered), Root);
            Assert.Equal((400, "проект уже есть в службе"), (twice.Status, JsonRead.Str(twice.Body["error"])));
            Assert.Empty(registered);

            Assert.Equal(400, AddProject(Actions(), plain).Status);  // aiflow ui: no registry to add to
        }
        finally
        {
            Drop(plain);
        }
    }

    [Fact]
    public void Version_can_be_updated_only_from_the_panel()
    {
        var info = new JsonObject
        {
            ["build"] = "1.0.57",
            ["release_url"] = "https://github.com/acme/webshop/releases/tag/app-v1.0.57",
            ["can_update"] = true,
            ["reason"] = string.Empty,
        };
        var check = AppUpdate.Compare("1.0.57", "1.0.57");
        var applied = 0;
        var actions = Actions(Seams with
        {
            VersionInfo = () => (JsonObject)info.DeepClone(),
            CheckUpdate = () => (JsonObject)check.DeepClone(),
            ApplyUpdate = _ =>
            {
                applied++;
                return "done";
            },
        });

        var version = Run("get_version", actions: actions).Body["version"]!;
        Assert.True((bool)version["can_update"]!);
        Assert.Equal("https://github.com/acme/webshop/releases/tag/app-v1.0.57", JsonRead.Str(version["release_url"]));
        Assert.False((bool)Run("get_settings", origin: "remote:bob", actions: actions).Body["version"]!["can_update"]!);
        Assert.False((bool)Run("check_update", actions: actions).Body["update"]!);

        check = AppUpdate.Compare("1.0.57", "1.0.60");
        var (status, body) = Run("check_update", actions: actions);
        Assert.Equal((200, true, "1.0.60"), (status, (bool)body["update"]!, JsonRead.Str(body["latest"])));

        Assert.Equal(403, Run("update_app", origin: "remote:bob", actions: actions).Status);
        Assert.Equal(0, applied);
        Assert.Equal("done", JsonRead.AsString(Run("update_app", actions: actions).Body["output"]));
        Assert.Equal(1, applied);

        info["can_update"] = false;
        info["reason"] = "a development build";
        Assert.Equal("a development build", JsonRead.Str(Run("get_version", actions: actions).Body["version"]!["reason"]));
    }

    [Fact]
    public async Task A_download_goes_on_after_the_answer_and_the_version_tells_its_progress()
    {
        var steps = new TaskCompletionSource<string>();
        var started = 0;
        Action<UpdateProgress>? report = null;
        var actions = Actions(Seams with
        {
            ApplyUpdate = r =>
            {
                started++;
                (report = r)(new UpdateProgress("1.0.60", 1000, 0));
                return steps.Task.GetAwaiter().GetResult();
            },
        });
        JsonNode? Updating() => Run("get_version", actions: actions).Body["version"]!["updating"];

        Assert.Null(Updating());
        Assert.Equal("1.0.60", JsonRead.Str(Run("update_app", actions: actions).Body["updating"]!["version"]));
        report!(new UpdateProgress("1.0.60", 1000, 40));
        Assert.Equal(40, (int)Updating()!["percent"]!);
        Assert.False((bool)Updating()!["preparing"]!);
        Assert.Null(Run("get_settings", origin: "remote:bob", actions: actions).Body["version"]!["updating"]);
        Assert.Equal(40, (int)Run("update_app", actions: actions).Body["updating"]!["percent"]!); // joins the one that runs
        Assert.Equal(1, started);
        report(new UpdateProgress("1.0.60", 1000, 20, Preparing: true));
        Assert.Equal((20, true), ((int)Updating()!["percent"]!, (bool)Updating()!["preparing"]!));

        steps.SetException(new AiflowError("no space"));
        await Aiflow.Testing.TestWait.WaitUntilAsync(() => Updating()!["error"] is not null, TimeSpan.FromSeconds(15), "Update error did not appear.");

        Assert.Equal("no space", JsonRead.Str(Updating()!["error"]));
    }

    [Fact]
    public void Check_update_failure_is_502_and_a_failed_update_is_400()
    {
        var actions = Actions(Seams with
        {
            CheckUpdate = () => throw new AiflowError("no network"),
            ApplyUpdate = _ => throw new AiflowError("not installed"),
        });

        var (status, body) = Run("check_update", actions: actions);
        Assert.Equal((502, "no network"), (status, JsonRead.AsString(body["error"])));
        var update = Run("update_app", actions: actions);
        Assert.Equal((400, "not installed"), (update.Status, JsonRead.AsString(update.Body["error"])));
    }

    [Fact]
    public void Remote_state_has_no_paths_tokens_or_commands()
    {
        var home = Path.Combine(Project.Tmp, "home");
        var data = new JsonObject
        {
            ["root"] = Root,
            ["name"] = "repo",
            ["env"] = new JsonObject { ["A"] = "1" },
            ["tasks"] = new JsonArray(new JsonObject
            {
                ["id"] = "a",
                ["worktree"] = $"{Root}/wt",
                ["log"] = $"{home}/x.log",
                ["token"] = "t",
                ["open_url"] = "http://127.0.0.1:8765/#open=a&project=p",
                ["step_scripts"] = new JsonArray(),
                ["scripts_pending"] = true,
            }),
            ["events"] = new JsonArray(
                new JsonObject { ["kind"] = "config", ["text"] = "команда тестов: pytest --secret (из панели)" },
                new JsonObject { ["kind"] = "config", ["text"] = "test command: make check (remote: bob)" },
                new JsonObject { ["kind"] = "config", ["text"] = "описание проекта: магазин (из панели)" }),
            ["folders"] = new JsonArray(new JsonObject
            {
                ["path"] = Path.Combine(Project.Tmp, "design"),
                ["label"] = "UI",
                ["access"] = "read",
                ["status"] = "ok",
                ["files"] = 3,
            }),
        };

        var output = (JsonObject)RemoteState.Sanitize(data, Root, home)!;

        Assert.False(output.ContainsKey("root"));
        Assert.False(output.ContainsKey("env"));
        var task = (JsonObject)output["tasks"]![0]!;
        Assert.Equal(["id", "worktree", "log"], task.Select(p => p.Key));
        Assert.Equal(("<project>/wt", "~/x.log"), (JsonRead.Str(task["worktree"]), JsonRead.Str(task["log"])));
        Assert.Equal(["команда тестов", "test command", "описание проекта: магазин (из панели)"],
            ((JsonArray)output["events"]!).Select(e => JsonRead.Str(e!["text"])));
        // an attached folder leaves without its path, with its label and status
        Assert.Equal(["label", "access", "status", "files"], output["folders"]![0]!.AsObject().Select(p => p.Key));
    }

    [Fact]
    public void Remote_snapshot_leaves_out_the_closed_projects()
    {
        var stores = new[] { new KeyValuePair<string, Store>(Key, Store) };
        JsonObject State(string key, Store store) => new() { ["key"] = key, ["root"] = store.Root };

        var open = RemoteState.State(stores, State, 5, Clock);
        Assert.Equal(("2026-03-01T10:00:00Z", 5L), (JsonRead.Str(open["now"]), (long)open["seq"]!));
        Assert.Equal($$"""[{"key":"{{Key}}","chats":true,"chat_files":true}]""", open["projects"]!.ToJsonString());

        // the server offers no chats of a machine where they are switched off
        Assert.Null(GlobalSettings.Set(GlobalSettings.RemoteChatsKey, false));
        Assert.Equal($$"""[{"key":"{{Key}}"}]""", RemoteState.State(stores, State, 5, Clock)["projects"]!.ToJsonString());

        Store.SetConfig("remote", false);
        Assert.Empty((JsonArray)RemoteState.State(stores, State, 6, Clock)["projects"]!);
    }

    [Fact]
    public void Retry_without_later_hurries_immediately_and_notifies_feed()
    {
        Add("a", new JsonObject { ["state"] = "needs_human" });
        var host = new ServiceHost(Seams);
        var actions = PanelHost.ActionsOf(new LocalProjects(() => [Root], Clock), host, null, Seams);
        var gen = host.Feed.Current;

        var (status, _) = Run("retry", new JsonObject { ["id"] = "a" }, actions: actions);

        Assert.Equal(200, status);
        Assert.Equal([Key], host.TakeUrgent());
        Assert.True(host.Feed.Current > gen);
    }

    [Fact]
    public void Retry_and_approve_with_later_schedule_delayed_hurry_not_immediate()
    {
        Gh.AddPr(7, "p");
        Add("a", new JsonObject { ["state"] = "needs_human" });
        Add("p", new JsonObject { ["state"] = "plan_review", ["pr"] = 7 });
        var host = new ServiceHost(Seams);
        var actions = PanelHost.ActionsOf(new LocalProjects(() => [Root], Clock), host, null, Seams);

        Assert.Equal(200, Run("retry", new JsonObject { ["id"] = "a", ["later"] = true }, actions: actions).Status);
        Assert.Empty(host.TakeUrgent());

        Assert.Equal(200, Run("approve", new JsonObject { ["id"] = "p", ["later"] = true }, actions: actions).Status);
        Assert.Empty(host.TakeUrgent());

        Clock.Now += TimeSpan.FromSeconds(16);
        Assert.Equal([Key], host.TakeUrgent());
    }

    [Fact]
    public void Approve_when_tick_lock_busy_queues_command_even_when_planAt_empty()
    {
        Gh.AddPr(7, "a");
        Add("a", new JsonObject { ["state"] = "plan_review", ["pr"] = 7 });
        var pass = new FileLock(Path.Combine(Store.Runs, "tick.lock"), staleMinutes: 15);
        Assert.True(pass.Acquire(1));
        try
        {
            var (status, body) = Run("approve", new JsonObject { ["id"] = "a" });
            Assert.Equal((200, true), (status, JsonRead.Truthy(body["queued"])));
        }
        finally
        {
            pass.Release();
        }

        Assert.Equal(1, Wakes);
        var cmd = Assert.Single(TakeCommands());
        Assert.Equal(("approve", "a"), (JsonRead.Str(cmd["cmd"]), JsonRead.Str(cmd["id"])));
        Assert.False(cmd.ContainsKey("plan_at"));
    }

    [Fact]
    public void Fix_base_hurries_immediately_and_notifies_feed()
    {
        var q = Store.Queue();
        q["pauses"] = new JsonObject { ["integration_red"] = new JsonObject { ["at"] = Time.Iso(Clock) } };
        Store.SaveQueue(q);
        var host = new ServiceHost(Seams);
        var actions = PanelHost.ActionsOf(new LocalProjects(() => [Root], Clock), host, null, Seams);
        var gen = host.Feed.Current;

        var (status, _) = Run("fix_base", actions: actions);

        Assert.Equal(200, status);
        Assert.Equal([Key], host.TakeUrgent());
        Assert.True(host.Feed.Current > gen);
    }
}
