using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;

namespace Aiflow.View.Tests;

/// <summary>
/// The long-lived cache of the panel state: the state built with it is the state built without it, and a finished task's
/// row is built again exactly when one of its inputs changed.
/// </summary>
[Collection(ProcessStateCollection.Name)]
public sealed class StateCacheTests : ViewCase, IDisposable
{
    private const string Usage1 = """{"uuid-m": {"role": "worker", "model": "claude-sonnet-5-5", "models": {"claude-sonnet-5-5": {"input": 1000, "output": 500, "cache_read": 0, "cache_write": 0, "cache_write_1h": 0}}}}""";

    private readonly StateCache _cache = new();

    public StateCacheTests()
        : base("en") => SessionMeter.Forget();

    public new void Dispose()
    {
        SessionMeter.Forget();
        base.Dispose();
    }

    private string Key => PanelLinks.ProjectKey(Store.Root);

    private StateBuildInfo Info => _cache.LastBuild(Key)!;

    private JsonObject Cached(JsonObject? sessions = null, string repoUrl = "", IPanelLinks? links = null) =>
        ViewState.BuildState(Store, sessions, repoUrl, clock: Clock, links: links ?? NoPanel.Instance, version: "test", cache: _cache);

    private JsonObject Plain(JsonObject? sessions = null, string repoUrl = "", IPanelLinks? links = null) =>
        ViewState.BuildState(Store, sessions, repoUrl, clock: Clock, links: links ?? NoPanel.Instance, version: "test");

    private static JsonObject RowOf(JsonObject state, string id) =>
        (JsonObject)((JsonArray)state["tasks"]!).First(r => (string?)r!["id"] == id)!;

    /// <summary>
    /// A merged task with a PR, a worker session, usage, a review, reviewer runs, an amendment, a history and its
    /// after-merge script (configured, passed).
    /// </summary>
    private void Merged(string id = "m")
    {
        var cfg = Store.Config();
        cfg["after_merge"] = new JsonArray("make deploy");
        AiflowJson.Write(Path.Combine(Project.Root, ".aiflow", "config.json"), cfg);
        AddNew(id, new JsonObject
        {
            ["state"] = "merged",
            ["pr"] = 7,
            ["created_at"] = Ago(300),
            ["state_at"] = Ago(30),
            ["history"] = History((300, "new", "planning", null, null), (200, "planning", "in_progress", null, null),
                (100, "in_progress", "in_review", null, null), (30, "in_review", "merged", null, null)),
            ["sessions"] = J("""{"worker": [{"id": "w1", "session_id": "uuid-m"}]}"""),
            ["usage"] = J(Usage1),
            ["amendments"] = new JsonArray(new JsonObject { ["at"] = Ago(150), ["text"] = "one more field" }),
            ["after_merge"] = J($$"""{"status": "done", "at": "{{Ago(25)}}", "scripts": [{"cmd": "make deploy", "status": "ok", "code": 0, "at": "{{Ago(25)}}", "started": "{{Ago(26)}}"}]}"""),
        });
        AiflowJson.Write(Path.Combine(Store.Runs, id, "review.json"), J("""{"round": 2, "status": "approved"}"""));
        Runs(id, J("""{"session": "ses_1", "round": 1, "model": "opencode-go/deepseek", "input": 1000, "output": 200, "cache_read": 0, "cache_write": 0, "cost": 0.02}"""));
    }

    private void Runs(string id, params JsonObject[] runs) =>
        AiflowJson.Write(Path.Combine(Store.Runs, id, "reviewer.json"), new JsonObject { ["runs"] = new JsonArray([.. runs]) });

    /// <summary>Tasks in every kind of state: open, finished, answered, a goal and its child.</summary>
    private void Broad()
    {
        Merged();
        AddNew("n", new JsonObject { ["created_at"] = Ago(10) });
        AddNew("p", new JsonObject
        {
            ["state"] = "in_progress",
            ["pr"] = 8,
            ["created_at"] = Ago(90),
            ["history"] = History((90, "new", "in_progress", null, null)),
            ["sessions"] = J("""{"worker": [{"id": "w2", "session_id": "uuid-p"}]}"""),
        });
        AddNew("r", new JsonObject { ["state"] = "in_review", ["pr"] = 9, ["created_at"] = Ago(80) });
        AiflowJson.Write(Path.Combine(Store.Runs, "r", "review.json"), J("""{"round": 1, "status": "changes_requested"}"""));
        AddNew("c", new JsonObject { ["state"] = "cancelled", ["created_at"] = Ago(70), ["history"] = History((60, "new", "cancelled", "dropped", null)) });
        AddNew("d", new JsonObject { ["state"] = "done", ["created_at"] = Ago(65), ["history"] = History((50, "new", "done", null, null)) });
        AddNew("q", new JsonObject
        {
            ["kind"] = "ask",
            ["state"] = "answered",
            ["created_at"] = Ago(40),
            ["history"] = History((40, "new", "answered", null, null)),
            ["sessions"] = J("""{"planner": [{"id": "s9", "session_id": "uuid-q"}]}"""),
        });
        AddNew("g", new JsonObject
        {
            ["kind"] = "goal",
            ["state"] = "done",
            ["goal_round"] = 1,
            ["created_at"] = Ago(500),
            ["goal_log"] = A("""[{"round": 1, "tasks": ["gc"], "summary": "first"}]"""),
        });
        AddNew("gc", new JsonObject { ["state"] = "in_progress", ["goal"] = "g", ["goal_round"] = 1, ["created_at"] = Ago(20) });
        AddNew("dq", new JsonObject
        {
            ["kind"] = "discuss",
            ["state"] = "answered",
            ["created_at"] = Ago(38),
            ["history"] = History((38, "new", "answered", null, null)),
            ["sessions"] = J("""{"planner": [{"id": "s8", "session_id": "uuid-dq"}]}"""),
        });
        AddNew("ss", new JsonObject
        {
            ["kind"] = "session",
            ["state"] = "done",
            ["created_at"] = Ago(36),
            ["history"] = History((36, "new", "done", null, null)),
            ["sessions"] = J("""{"worker": [{"id": "w7", "session_id": "uuid-ss"}]}"""),
        });
        var split = History((34, "new", "planning", null, null));
        split.Add(new JsonObject { ["at"] = Ago(33), ["event"] = "split", ["into"] = new JsonArray("sp1") });
        split.Add(new JsonObject { ["at"] = Ago(32), ["from"] = "planning", ["to"] = "done", ["note"] = "split" });
        AddNew("sp", new JsonObject { ["state"] = "done", ["created_at"] = Ago(34), ["history"] = split, ["split_into"] = new JsonArray("sp1") });
        AddNew("sp1", new JsonObject { ["state"] = "merged", ["pr"] = 11, ["created_at"] = Ago(32), ["split_of"] = "sp" });
        var logs = Path.Combine(Store.Runs, "m", "after_merge");
        Directory.CreateDirectory(logs);
        File.WriteAllText(Path.Combine(logs, "0.log"), "deployed\n");
        Env.Transcript("uuid-m.jsonl", """{"type": "assistant", "message": {"model": "claude-sonnet-5-5", "usage": {"input_tokens": 10, "output_tokens": 5}}}""" + "\n");
    }

    private void Twice()
    {
        Cached();
        Cached();
    }

    private void AssertRebuilt(string id, Func<JsonObject> build)
    {
        var state = build();
        Assert.True(Info.RowsBuilt >= 1, $"no row was built for {id}");
        Assert.Equal(Compact(RowOf(state, id)), Compact(RowOf(Plain(), id)));
    }

    // -- the same state

    [Fact]
    public void Cached_state_is_the_state_without_the_cache()
    {
        Broad();
        var first = Cached();
        var second = Cached();
        // m, c, d, q, dq, ss, sp, sp1: the goal and the open tasks are built every time
        Assert.Equal(8, Info.RowsReused);
        Assert.Equal(Compact(Plain()), Compact(first));
        Assert.Equal(Compact(Plain()), Compact(second));
        Assert.NotNull(second["stats"]);
        Assert.True((bool)RowOf(second, "m")["step_scripts"]![0]!["scripts"]![0]!["log"]!);
    }

    [Fact]
    public void Kept_rows_follow_the_clock_in_their_steps()
    {
        Broad();
        Twice();
        Clock.Now += TimeSpan.FromMinutes(3);
        var state = Cached();
        Assert.Equal(8, Info.RowsReused);
        Assert.Equal(Compact(Plain()), Compact(state));
    }

    [Fact]
    public void Second_build_parses_nothing_for_unchanged_finished_tasks()
    {
        Merged("m");
        Merged("m2");
        Env.Transcript("uuid-m.jsonl", "{}\n");
        Cached();
        Assert.Equal(2, Info.TaskParses);
        Cached();
        Assert.Equal(0, Info.TaskParses);
        Assert.Equal(0, Info.ReviewParses);
        Assert.Equal(0, Info.MeterReads);
        Assert.Equal(0, Info.RowsBuilt);
        Assert.Equal(2, Info.RowsReused);
    }

    // -- what builds a kept row again

    [Fact]
    public void A_changed_task_file_builds_the_row_again()
    {
        Merged();
        Twice();
        Patch("m", new JsonObject { ["text"] = "a longer text of the task" });
        AssertRebuilt("m", () => Cached());
        Assert.Equal(1, Info.TaskParses);
    }

    [Fact]
    public void A_changed_review_builds_the_row_again()
    {
        Merged();
        Twice();
        AiflowJson.Write(Path.Combine(Store.Runs, "m", "review.json"), J("""{"round": 3, "status": "approved", "extra": true}"""));
        AssertRebuilt("m", () => Cached());
        Assert.Equal(1, Info.ReviewParses);
    }

    [Fact]
    public void A_new_reviewer_run_builds_the_row_again()
    {
        Merged();
        Twice();
        Runs("m",
            J("""{"session": "ses_1", "round": 1, "model": "opencode-go/deepseek", "input": 1000, "output": 200, "cache_read": 0, "cache_write": 0, "cost": 0.02}"""),
            J("""{"session": "ses_2", "round": 2, "model": "opencode-go/deepseek", "input": 500, "output": 100, "cache_read": 0, "cache_write": 0, "cost": 0.01}"""));
        AssertRebuilt("m", () => Cached());
    }

    [Fact]
    public void A_live_session_state_builds_the_row_again()
    {
        Merged();
        var idle = J("""{"w1": {"state": "idle"}}""");
        Cached(idle);
        Cached(idle);
        Assert.Equal(0, Info.RowsBuilt);
        var state = Cached(J("""{"w1": {"state": "done", "waitingFor": "x"}}"""));
        Assert.Equal(1, Info.RowsBuilt);
        Assert.Equal(Compact(Plain(J("""{"w1": {"state": "done", "waitingFor": "x"}}"""))), Compact(state));
    }

    [Fact]
    public void A_meter_compute_during_the_build_does_not_build_the_row_again()
    {
        Merged();
        Env.Transcript("uuid-m.jsonl", "{}\n");
        Cached(); // computes the meter of uuid-m
        Cached();
        Assert.Equal(0, Info.RowsBuilt);
    }

    [Fact]
    public void A_new_meter_value_builds_the_row_again()
    {
        Merged();
        var log = Env.Transcript("uuid-m.jsonl", "{}\n");
        Twice();

        // a compute by another reader
        File.AppendAllText(log, """{"type": "assistant", "message": {"model": "claude-sonnet-5-5", "usage": {"input_tokens": 10, "output_tokens": 5}}}""" + "\n");
        SessionMeter.Measure("uuid-m", null, 0, Prices.Table(), Prices.Windows());
        AssertRebuilt("m", () => Cached());

        // the background refresh
        File.AppendAllText(log, "{}\n");
        Assert.NotNull(SessionMeter.Refresh("uuid-m"));
        AssertRebuilt("m", () => Cached());

        // a value of the persistent store
        Cached();
        SessionMeter.Forget();
        SessionMeter.Seed("uuid-m", "some-key", null);
        Cached();
        Assert.Equal(1, Info.RowsBuilt);
    }

    [Fact]
    public void Language_builds_the_rows_again()
    {
        Merged();
        Twice();
        UseLanguage("ru");
        AssertRebuilt("m", () => Cached());
    }

    [Fact]
    public void Repository_address_builds_the_rows_again()
    {
        Merged();
        Twice();
        var state = Cached(repoUrl: "https://example.com/acme/webshop");
        Assert.Equal(1, Info.RowsBuilt);
        Assert.Equal(Compact(Plain(repoUrl: "https://example.com/acme/webshop")), Compact(state));
    }

    [Fact]
    public void Config_builds_the_rows_again()
    {
        Merged();
        Twice();
        var cfg = Store.Config();
        cfg["max_rounds"] = 9;
        AiflowJson.Write(Path.Combine(Project.Root, ".aiflow", "config.json"), cfg);
        AssertRebuilt("m", () => Cached());
    }

    [Fact]
    public void Panel_address_builds_the_rows_again()
    {
        Merged();
        Twice();
        var panel = new Panel("http://127.0.0.1:8765/");
        var state = Cached(links: panel);
        Assert.Equal(1, Info.RowsBuilt);
        Assert.Equal(Compact(Plain(links: panel)), Compact(state));
    }

    [Fact]
    public void Review_lock_builds_the_row_again()
    {
        Merged();
        Twice();
        var q = Store.Queue();
        q["review_locks"] = new JsonArray("m");
        Store.SaveQueue(q);
        AssertRebuilt("m", () => Cached());
    }

    [Fact]
    public void After_merge_log_builds_the_row_again()
    {
        Merged();
        Twice();
        var dir = Path.Combine(Store.Runs, "m", "after_merge");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "0.log"), "ok\n");
        AssertRebuilt("m", () => Cached());
        Assert.True((bool)RowOf(Cached(), "m")["step_scripts"]![0]!["scripts"]![0]!["log"]!);
    }

    [Fact]
    public void Goal_row_follows_its_child()
    {
        Broad();
        Twice();
        Patch("gc", new JsonObject { ["state"] = "merged" });
        var state = Cached();
        Assert.Equal(Compact(RowOf(Plain(), "g")), Compact(RowOf(state, "g")));
        Assert.Equal(Compact(RowOf(Plain(), "gc")), Compact(RowOf(state, "gc")));
    }

    [Fact]
    public void Answered_rows_are_kept_and_goal_rows_are_not()
    {
        AddNew("q", new JsonObject { ["kind"] = "discuss", ["state"] = "answered", ["created_at"] = Ago(40) });
        AddNew("g", new JsonObject { ["kind"] = "goal", ["state"] = "done", ["created_at"] = Ago(50) });
        Twice();
        Assert.Equal(1, Info.RowsReused);
        Assert.Equal(1, Info.RowsBuilt);
    }

    [Fact]
    public void A_new_report_builds_the_row_again()
    {
        // an answered task whose planner session waits for an answer: its new report means it does not wait any more
        AddNew("q", new JsonObject
        {
            ["kind"] = "discuss",
            ["state"] = "answered",
            ["created_at"] = Ago(40),
            ["sessions"] = J("""{"planner": [{"id": "s9", "session_id": "uuid-q"}]}"""),
            ["waits"] = J("""{"sid": "s9", "text": "Which layout?"}"""),
        });
        var blocked = J("""{"s9": {"state": "blocked"}}""");
        Cached(blocked);
        Assert.NotNull(RowOf(Cached(blocked), "q")["needs"]);
        Assert.Equal(1, Info.RowsReused);
        AiflowJson.Write(Path.Combine(Store.Runs, "q", "report.json"), J("""{"rid": "r1", "role": "planner", "status": "done"}"""));
        var state = Cached(blocked);
        Assert.Equal(1, Info.RowsBuilt);
        Assert.Null(RowOf(state, "q")["needs"]);
        Assert.Equal(Compact(RowOf(Plain(blocked), "q")), Compact(RowOf(state, "q")));
    }

    [Fact]
    public void Answered_task_with_a_working_session_is_built_every_time()
    {
        AddNew("q", new JsonObject
        {
            ["kind"] = "ask",
            ["state"] = "answered",
            ["created_at"] = Ago(40),
            ["sessions"] = J("""{"planner": [{"id": "s9", "session_id": "uuid-q"}]}"""),
        });
        var working = J("""{"s9": {"state": "working"}}""");
        Cached(working);
        Cached(working);
        Assert.Equal(0, Info.RowsReused);
    }

    // -- open and finished

    [Fact]
    public void Task_that_finishes_and_opens_again()
    {
        AddNew("a", new JsonObject { ["state"] = "in_progress", ["created_at"] = Ago(30) });
        Twice();
        Assert.Equal(1, Info.RowsBuilt);
        Patch("a", new JsonObject { ["state"] = "merged" });
        Twice();
        Assert.Equal(1, Info.RowsReused);
        Patch("a", new JsonObject { ["state"] = "in_progress", ["reopened"] = true });
        var state = Cached();
        Assert.Equal(1, Info.RowsBuilt);
        Assert.Equal("in_progress", (string?)RowOf(state, "a")["state"]);
        Assert.Equal(Compact(Plain()), Compact(state));
    }

    [Fact]
    public void Deleted_and_new_tasks()
    {
        Merged("m");
        Merged("m2");
        Twice();
        Directory.Delete(Path.Combine(Store.Runs, "m2"), recursive: true);
        AddNew("n", new JsonObject { ["created_at"] = Ago(1) });
        var state = Cached();
        Assert.Equal(["m", "n"], ((JsonArray)state["tasks"]!).Select(r => (string?)r!["id"]));
        Assert.Equal(Compact(Plain()), Compact(state));
    }

    [Fact]
    public void Kept_row_expires()
    {
        Merged();
        Twice();
        Clock.Now += StateCache.MaxAge * 0.4;
        Cached();
        Assert.Equal(1, Info.RowsReused); // the earliest expiry is half of the max age
        Clock.Now += StateCache.MaxAge * 0.7;
        AssertRebuilt("m", () => Cached());
    }

    // -- one build at a time

    [Fact]
    public async Task Calls_during_a_build_wait_and_get_a_copy()
    {
        using var started = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var builds = 0;
        JsonObject Build()
        {
            Interlocked.Increment(ref builds);
            started.Set();
            release.Wait(TimeSpan.FromSeconds(10));
            return new JsonObject { ["n"] = 1 };
        }

        var first = Task.Run(() => _cache.Run("p", Build));
        Assert.True(started.Wait(TimeSpan.FromSeconds(10)));
        var second = Task.Run(() => _cache.Run("p", Build));
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (_cache.Waiting("p") == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(5);
        }

        Assert.Equal(1, _cache.Waiting("p"));
        release.Set();
        var a = await first;
        var b = await second;
        Assert.Equal(1, builds);
        Assert.NotSame(a, b);
        a["n"] = 2;
        Assert.Equal(1, (int)b["n"]!);
    }

    [Fact]
    public void Failed_build_is_not_kept()
    {
        Assert.Throws<IOException>(() => _cache.Run("p", () => throw new IOException("disk gone")));
        Assert.Equal(1, (int)_cache.Run("p", () => new JsonObject { ["n"] = 1 })["n"]!);
    }

    [Fact]
    public void Removed_projects_are_dropped()
    {
        _cache.Run("a", () => []);
        _cache.Run("b", () => []);
        _cache.Retain(["b"]);
        Assert.Equal(["b"], _cache.Keys());
    }

    private sealed class Panel(string url) : IPanelLinks
    {
        public string PanelUrl() => url;

        public bool ProtocolRegistered() => true;
    }
}
