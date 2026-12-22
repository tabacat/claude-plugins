using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Queue.Dispatch;
using Aiflow.Tools.Sessions;
using Aiflow.View;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>No running service: the panel state of a test reads nothing of this machine.</summary>
public sealed class NoPanel : IPanelLinks
{
    public static readonly NoPanel Instance = new();

    public string PanelUrl() => string.Empty;

    public bool ProtocolRegistered() => false;
}

/// <summary>
/// <c>ProjectCase</c> of <c>tests/helpers.py</c> for the Dispatcher: a temporary project, <see cref="FakeClaude"/> and
/// <see cref="FakeGh"/> in place of claude and gh, and the background processes recorded in lists. Each
/// <see cref="Tick"/> is a new Dispatcher, as a pass of the service.
/// </summary>
public abstract class ProjectCase : PromptTests
{
    private static readonly HashSet<string> Normalized = ["depends_on", "kind", "complexity"];

    /// <summary>The base branch is on origin: a pass runs no <c>git ls-remote</c> (the <c>_BASE_SEEN</c> seed of Python).</summary>
    protected ProjectCase() => Dispatcher.SeeBase(Store.Root, "master", true, DateTimeOffset.UtcNow);

    protected FakeClaude Claude { get; } = new();

    protected FakeGh Gh { get; } = new();

    /// <summary>The session CLIs of the project: the fake Claude Code alone.</summary>
    protected virtual SessionClis Clis => new([Claude]);

    /// <summary><c>setups</c>: the <c>aiflow setup-worktree</c> runs: task and worktree folder.</summary>
    protected List<(string Task, string Cwd)> Setups { get; } = [];

    /// <summary><c>drops</c>: the <c>aiflow drop-worktree</c> runs: task and worktree folder.</summary>
    protected List<(string Task, string Dir)> Drops { get; } = [];

    /// <summary><c>after_merges</c>: the <c>aiflow after-merge</c> runs: task ids.</summary>
    protected List<string> AfterMerges { get; } = [];

    /// <summary><c>plan_checks</c>: the <c>aiflow review-plan</c> runs: task, PR and folder.</summary>
    protected List<(string Task, long? Pr, string Cwd)> PlanChecks { get; } = [];

    /// <summary><c>spawned</c>: the <c>aiflow review</c> runs that aiflow started itself: task, PR and folder.</summary>
    protected List<(string Task, long? Pr, string Cwd)> Spawned { get; } = [];

    /// <summary>
    /// <c>spawn_pid</c>: the pid the review and the plan check get; a dead pid or null tests a reviewer that died or
    /// never started.
    /// </summary>
    protected long? SpawnPid { get; set; } = Environment.ProcessId;

    protected DispatchSpawners Spawners => new()
    {
        SpawnSetup = (_, t, cwd) =>
        {
            Setups.Add((JsonRead.Str(t["id"]), cwd));
            return SpawnPid;
        },
        SpawnReview = (_, t, cwd) =>
        {
            Spawned.Add((JsonRead.Str(t["id"]), JsonRead.Int(t["pr"]), cwd));
            return SpawnPid;
        },
        SpawnPlanCheck = (_, t, cwd) =>
        {
            PlanChecks.Add((JsonRead.Str(t["id"]), JsonRead.Int(t["pr"]), cwd));
            return SpawnPid;
        },
        SpawnDrop = (_, t, dir) =>
        {
            Drops.Add((JsonRead.Str(t["id"]), dir));
            return SpawnPid;
        },
        SpawnAfterMerge = (_, t) =>
        {
            AfterMerges.Add(JsonRead.Str(t["id"]));
            return SpawnPid;
        },
    };

    /// <summary><c>ago</c>: the time <paramref name="minutes"/> minutes ago.</summary>
    protected static string Ago(double minutes) => Time.Iso(DateTimeOffset.UtcNow - TimeSpan.FromMinutes(minutes));

    /// <summary>
    /// <c>add</c>: <c>depends_on</c>, <c>kind</c> and <c>complexity</c> go through the normalization of the task, the
    /// other fields are set as they are.
    /// </summary>
    protected new JsonObject Add(string tid, JsonObject? fields = null)
    {
        var raw = new JsonObject { ["id"] = tid, ["text"] = $"сделать {tid}" };
        foreach (var (key, value) in fields ?? [])
        {
            if (Normalized.Contains(key))
            {
                raw[key] = value?.DeepClone();
            }
        }

        var t = TaskIntake.NormalizeTask(raw);
        foreach (var (key, value) in fields ?? [])
        {
            if (!Normalized.Contains(key))
            {
                t[key] = value?.DeepClone();
            }
        }

        Store.SaveTask(t);
        return t;
    }

    /// <summary><c>set_config</c>: changes the given settings and keeps the others.</summary>
    protected void SetConfig(JsonObject values)
    {
        var path = Path.Combine(Project.Root, ".aiflow", "config.json");
        var cfg = AiflowJson.Read(path) as JsonObject ?? [];
        foreach (var (key, value) in values)
        {
            cfg[key] = value?.DeepClone();
        }

        AiflowJson.Write(path, cfg);
    }

    // the CD label reads gh of the machine by default: a test that does not look at it gets "could not read"
    protected virtual Dispatcher NewDispatcher() => new(Store, Clis, Gh, Spawners,
        mergeInspect: (_, _) => new MergeCheck("wait", string.Empty, 0, true));

    protected List<JsonObject> Tick() => NewDispatcher().Tick();

    protected void Report(string tid, string role, string status, long? pr = null, string summary = "",
        string details = "", string? complexity = null) =>
        Reports.WriteReport(Project.Root, tid, role, status, pr, summary, details, complexity);

    protected JsonObject Task(string tid) => Store.Task(tid) ?? throw new InvalidOperationException(tid);

    protected string State(string tid) => JsonRead.Str(Task(tid)["state"]);

    protected void Patch(string tid, JsonObject fields)
    {
        var t = Task(tid);
        foreach (var (key, value) in fields)
        {
            t[key] = value?.DeepClone();
        }

        Store.SaveTask(t);
    }

    /// <summary>The short id of the worker session that <see cref="ToReady"/> gives the task.</summary>
    protected static string WorkerSid(string tid) =>
        "claude-" + Convert.ToHexStringLower(Encoding.UTF8.GetBytes(tid)).PadLeft(8, '0')[^8..];

    /// <summary>The conversation id of the role's last session, by which its transcript and its inbox are named.</summary>
    protected string Conversation(string tid, string role) => Clis.Of(Sid(tid, role)).SessionId(Sid(tid, role))!;

    protected string Sid(string tid, string role) => JsonRead.Str(((JsonArray)Task(tid)["sessions"]![role]!)[^1]!["id"]);

    /// <summary>
    /// <c>age</c>: the task (and the last session of the role) gets older: the "ended the turn" and "just woken" counts.
    /// </summary>
    protected void Age(string tid, double minutes, string? role = null)
    {
        var t = Task(tid);
        t["state_at"] = Ago(minutes);
        foreach (var (_, list) in t["sessions"] as JsonObject ?? [])
        {
            foreach (var e in list as JsonArray ?? [])
            {
                if (e is JsonObject entry && JsonRead.Truthy(entry["resumed_at"]))
                {
                    entry["resumed_at"] = Ago(minutes);
                }
            }
        }

        Store.SaveTask(t);
        if (role is not null)
        {
            Claude.Sessions[Sid(tid, role)]["updatedAt"] = Ago(minutes);
        }
    }

    /// <summary>The sessions of the fake claude as the live sessions <c>build_state</c> takes.</summary>
    protected JsonObject Live()
    {
        var sessions = new JsonObject();
        foreach (var (sid, s) in Clis.Sessions())
        {
            sessions[sid] = s.DeepClone();
        }

        return sessions;
    }

    /// <summary>The panel state (<c>build_state</c>) with the given live sessions (default: none).</summary>
    protected JsonObject PanelState(JsonObject? sessions = null) =>
        ViewState.BuildState(Store, sessions, links: NoPanel.Instance, version: "test");

    /// <summary>The row of a task in <c>build_state</c>, with the given live sessions (default: none).</summary>
    protected JsonObject Row(string tid = "a", JsonObject? sessions = null) =>
        (JsonObject)((JsonArray)PanelState(sessions)["tasks"]!).First(r => (string?)r!["id"] == tid)!;

    /// <summary>The row of a task with the live sessions of the fake claude.</summary>
    protected JsonObject LiveRow(string tid = "a") => Row(tid, Live());

    protected static List<string> Kinds(IEnumerable<JsonObject> events) => [.. events.Select(e => JsonRead.Str(e["kind"]))];

    protected string LastResumed => JsonRead.Str(Claude.Resumed[^1]["prompt"]);

    protected JsonObject LastLaunched => Claude.Launched[^1];

    /// <summary><c>to_plan_review</c>: a task whose plan waits for approval.</summary>
    protected void ToPlanReview(string tid, int pr)
    {
        Add(tid);
        Tick();
        Gh.AddPr(pr, tid);
        Report(tid, "planner", "plan_ready", pr, complexity: "complex");
        Claude.FinishTurn(Sid(tid, "planner"));
        Tick();
    }

    /// <summary><c>to_ready</c>: a task whose PR waits for the review queue (the worker ended its turn).</summary>
    protected void ToReady(string tid, int pr, IEnumerable<string>? files = null, double readyMinutesAgo = 0)
    {
        var t = Add(tid);
        Gh.AddPr(pr, tid, files: files);
        Claude.Sessions[WorkerSid(tid)] = new JsonObject
        {
            ["id"] = WorkerSid(tid),
            ["name"] = $"worker: {tid}",
            ["state"] = "done",
            ["sessionId"] = $"uuid-w-{tid}",
            ["updatedAt"] = Ago(0),
        };
        t["state"] = "ready";
        t["pr"] = pr;
        t["plan_approved"] = true;
        t["ready_at"] = Ago(readyMinutesAgo);
        t["comments_seen_at"] = Ago(0);
        t["comments_floor"] = Ago(0);
        t["sessions"] = new JsonObject
        {
            ["planner"] = new JsonArray(),
            ["worker"] = new JsonArray(new JsonObject
            {
                ["id"] = WorkerSid(tid),
                ["name"] = $"worker: {tid}",
                ["session_id"] = $"uuid-w-{tid}",
                ["started_at"] = Ago(30),
            }),
        };
        Store.SaveTask(t);
    }

    /// <summary>The worker entry of the task's last session (<c>t["sessions"]["worker"][-1]</c>).</summary>
    protected static JsonObject LastWorker(JsonObject t) => (JsonObject)((JsonArray)t["sessions"]!["worker"]!)[^1]!;

    /// <summary>The events of the kind, their texts.</summary>
    protected static List<string> Texts(IEnumerable<JsonObject> events, string kind) =>
        [.. events.Where(e => JsonRead.Str(e["kind"]) == kind).Select(e => JsonRead.Str(e["text"]))];

    /// <summary>Writes <c>review.json</c> of the task, as <c>aiflow review</c> does.</summary>
    protected void WriteReview(string tid, JsonObject review) =>
        AiflowJson.Write(Path.Combine(Project.Root, ".aiflow", tid, "review.json"), review);

    /// <summary>The review lock list of the queue.</summary>
    protected List<string> ReviewLocks =>
        [.. (Store.Queue()["review_locks"] as JsonArray ?? []).Select(x => JsonRead.Str(x))];

    /// <summary>A worker at work on a task without a plan: the planner delegated it.</summary>
    protected void ToDelegated(string tid)
    {
        Add(tid);
        Tick();
        Report(tid, "planner", "delegate", summary: "поручаю");
        Tick();
        Assert.Equal("in_progress", State(tid));
    }

    /// <summary>A review round approved the commit <paramref name="head"/>: the record <c>approved.json</c> and the report.</summary>
    protected void Approve(string tid, int pr, string? head = null)
    {
        WriteApproval(tid, head ?? $"sha{pr}");
        Report(tid, "worker", "approved", pr);
    }

    /// <summary>Writes <c>approved.json</c> of the task, as <c>aiflow review</c> does.</summary>
    protected void WriteApproval(string tid, string head) => AiflowJson.Write(Store.ApprovedPath(tid), new JsonObject
    {
        ["patch_id"] = "abc",
        ["round"] = 1,
        ["head"] = head,
        ["at"] = Ago(0),
        ["amendments"] = 0,
    });
}
