using System.Text.Json.Nodes;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>
/// The cancel of a task together with the tasks that depend on it (also in another project of the service), and the
/// <c>cancel</c> command a queue pass applies when the panel could not wait for the lock.
/// </summary>
public sealed class CancelDependentsTests : ProjectCase
{
    private readonly string _lib;

    public CancelDependentsTests()
    {
        _lib = Path.Combine(Project.Tmp, "lib");
        AiflowJson.Write(Path.Combine(_lib, ".aiflow", "config.json"), new JsonObject { ["description"] = "shared packages" });
        AiflowJson.Write(Path.Combine(Env.AiflowHome, "projects.json"), new JsonObject
        {
            ["projects"] = new JsonArray(new JsonObject { ["root"] = Project.Root }, new JsonObject { ["root"] = _lib }),
        });
        Other = new Store(_lib);
    }

    private Store Other { get; }

    private void LibTask(string tid, string state = "new", params string[] dependsOn)
    {
        var t = TaskIntake.NormalizeTask(new JsonObject
        {
            ["id"] = tid,
            ["text"] = "x",
            ["title"] = "Lib " + tid,
            ["depends_on"] = new JsonArray([.. dependsOn.Select(d => (JsonNode?)d)]),
        });
        t["state"] = state;
        Other.SaveTask(t);
    }

    private static JsonObject Deps(params string[] ids) => new() { ["depends_on"] = new JsonArray([.. ids.Select(d => (JsonNode?)d)]) };

    private CancelResult Cancel(bool withDependents, IReadOnlyCollection<string>? confirmed = null, string tid = "a") =>
        TaskControl.CancelTasks(Store, [tid], () => Clis, () => Gh, closePr: false, withDependents: withDependents,
            confirmed: confirmed, clisAt: _ => Clis, ghAt: _ => Gh);

    [Fact]
    public void Dependents_are_direct_and_transitive_without_terminal_ones()
    {
        Add("a");
        Add("b", Deps("a"));
        Add("c", Deps("b"));
        Add("d", Deps("a"));
        Patch("d", new JsonObject { ["state"] = "merged" });

        Assert.Equal(["b", "c"], TaskControl.Dependents(Store, "a").Select(d => d.Id).Order());
        Assert.All(TaskControl.Dependents(Store, "a"), d => Assert.Equal(string.Empty, d.Project));
    }

    [Fact]
    public void Dependents_survive_a_cycle()
    {
        Add("a", Deps("c"));
        Add("b", Deps("a"));
        Add("c", Deps("b"));

        Assert.Equal(["b", "c"], TaskControl.Dependents(Store, "a").Select(d => d.Id).Order());
    }

    [Fact]
    public void Dependents_follow_a_chain_through_the_other_project()
    {
        Add("a");
        LibTask("x", "in_progress", "repo/a");
        Add("b", Deps("lib/x")); // depends on a through the task of the other project

        var found = TaskControl.Dependents(Store, "a");

        Assert.Equal([("lib", "x"), (string.Empty, "b")], found.Select(d => (d.Project, d.Id)));
        Assert.Equal("Lib x", found[0].Title);
    }

    [Fact]
    public void Cancel_without_the_flag_refuses_a_task_with_dependents()
    {
        Add("a");
        LibTask("x", "new", "repo/a");

        var e = Assert.Throws<AiflowError>(() => Cancel(withDependents: false));

        Assert.Contains("lib/x", e.Message, StringComparison.Ordinal);
        Assert.Equal("new", State("a"));
    }

    [Fact]
    public void Cancel_with_dependents_cancels_them_here_and_in_the_other_project()
    {
        Add("a");
        Add("b", Deps("a"));
        LibTask("x", "new", "repo/b");

        var r = Cancel(withDependents: true, confirmed: ["b", "lib/x"]);

        Assert.Equal(["a", "b", "lib/x"], r.Cancelled);
        Assert.Empty(r.Warnings);
        Assert.False(r.FreedSlot); // no session, no review place
        Assert.Equal(("cancelled", "cancelled"), (State("a"), State("b")));
        Assert.Equal("cancelled", JsonRead.Str(Other.Task("x")!["state"]));
        Assert.Contains("вместе с a", JsonRead.Str(((JsonArray)Task("b")["history"]!).Last()!["note"]), StringComparison.Ordinal);
        Assert.Contains("вместе с repo/a", JsonRead.Str(((JsonArray)Other.Task("x")!["history"]!).Last()!["note"]), StringComparison.Ordinal);
    }

    [Fact]
    public void A_busy_neighbour_queue_is_a_warning_and_the_task_here_is_still_cancelled()
    {
        Add("a");
        LibTask("x", "new", "repo/a");
        var pass = new FileLock(Path.Combine(Other.Runs, "tick.lock"), staleMinutes: 15);
        Assert.True(pass.Acquire(1));
        CancelResult r;
        try
        {
            r = Cancel(withDependents: true, confirmed: ["lib/x"]);
        }
        finally
        {
            pass.Release();
        }

        Assert.Equal(["a"], r.Cancelled);
        Assert.Contains(r.Warnings, w => w.StartsWith("lib:", StringComparison.Ordinal) && w.Contains('x'));
        Assert.Equal("cancelled", State("a"));
        Assert.Equal("new", JsonRead.Str(Other.Task("x")!["state"]));
    }

    [Fact]
    public void Cancel_refuses_a_dependent_the_person_did_not_see()
    {
        Add("a");
        Add("b", Deps("a"));
        Add("c", Deps("b"));

        var e = Assert.Throws<AiflowError>(() => Cancel(withDependents: true, confirmed: ["b"]));

        Assert.Contains("c", e.Message, StringComparison.Ordinal);
        Assert.Equal(("new", "new", "new"), (State("a"), State("b"), State("c")));
    }

    [Fact]
    public void Cancel_throws_queue_busy_when_the_lock_stays_held()
    {
        Add("a");
        var pass = new FileLock(Path.Combine(Store.Runs, "tick.lock"), staleMinutes: 15);
        Assert.True(pass.Acquire(1));
        try
        {
            Assert.Throws<QueueBusyError>(() => TaskControl.CancelTasks(Store, ["a"], () => Clis, () => Gh, closePr: false,
                lockWaitSeconds: 1));
        }
        finally
        {
            pass.Release();
        }

        Assert.Equal("new", State("a"));
    }

    [Fact]
    public void Cancel_of_a_task_in_review_frees_the_slot()
    {
        Add("a", new JsonObject { ["state"] = "in_review" });
        var q = Store.Queue();
        q["review_locks"] = new JsonArray("a");
        Store.SaveQueue(q);

        Assert.True(Cancel(withDependents: false).FreedSlot);
        Assert.Empty((JsonArray)Store.Queue()["review_locks"]!);
    }

    [Fact]
    public void Cancel_stops_an_idle_live_session_and_leaves_an_exited_one()
    {
        Add("a", new JsonObject
        {
            ["state"] = "planning",
            ["sessions"] = new JsonObject
            {
                ["planner"] = new JsonArray(new JsonObject { ["id"] = FakeClaude.Sid(1) }, new JsonObject { ["id"] = FakeClaude.Sid(2) }),
            },
        });
        Claude.Sessions[FakeClaude.Sid(1)] = new JsonObject { ["id"] = FakeClaude.Sid(1), ["state"] = "done", ["sessionId"] = FakeClaude.Uuid(1), ["pid"] = 4242 };
        Claude.Sessions[FakeClaude.Sid(2)] = new JsonObject { ["id"] = FakeClaude.Sid(2), ["state"] = "done", ["sessionId"] = FakeClaude.Uuid(2) };

        var r = Cancel(withDependents: false);

        Assert.Equal([FakeClaude.Sid(1)], Claude.Stopped);
        Assert.False(r.FreedSlot); // an idle session held no slot
        Assert.Equal("cancelled", State("a"));
    }

    [Fact]
    public void Queued_cancel_is_applied_by_the_pass_and_kept_after_it()
    {
        Add("a");
        Add("b", Deps("a"));
        Store.Command(new JsonObject
        {
            ["cmd"] = "cancel",
            ["id"] = "a",
            ["with_dependents"] = true,
            ["confirmed"] = new JsonArray("b"),
            ["note"] = "panel",
            ["source"] = "panel",
        });

        Tick();

        Assert.Equal(("cancelled", "cancelled"), (State("a"), State("b")));
        Assert.Empty(Claude.Launched); // the pass did not start a planner for the cancelled task
    }

    [Fact]
    public void Queued_cancel_of_a_finished_task_is_skipped_quietly()
    {
        Add("a", new JsonObject { ["state"] = "merged" });
        Store.Command(new JsonObject { ["cmd"] = "cancel", ["id"] = "a", ["source"] = "panel" });

        var events = Tick();

        Assert.Equal("merged", State("a"));
        Assert.DoesNotContain("error", Kinds(events));
    }

    [Fact]
    public void Queued_cancel_with_an_unseen_dependent_is_an_event_and_the_next_command_still_runs()
    {
        Add("a");
        Add("b", Deps("a"));
        Add("c", Deps("b"));
        Add("h");
        Store.Command(new JsonObject
        {
            ["cmd"] = "cancel",
            ["id"] = "a",
            ["with_dependents"] = true,
            ["confirmed"] = new JsonArray("b"),
            ["source"] = "panel",
        });
        Store.Command(new JsonObject { ["cmd"] = "hold", ["id"] = "h" });

        var events = Tick();

        Assert.NotEqual("cancelled", State("a"));
        Assert.Contains(events, e => JsonRead.Str(e["text"]).Contains("не снята", StringComparison.Ordinal));
        Assert.True(JsonRead.Truthy(Task("h")["hold"]));
    }
}
