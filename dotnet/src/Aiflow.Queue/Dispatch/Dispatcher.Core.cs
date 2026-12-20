using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Queue.Dispatch;

/// <summary>
/// The queue dispatcher (<c>Dispatcher</c> of <c>aiflow_dispatcher.py</c>): one pass (<see cref="Tick"/>) moves each
/// task through its stages: it starts and wakes sessions, reads their reports, puts PRs into the review queue and
/// calls a human. Tasks, the queue and the config stay <see cref="JsonObject"/>, as the dictionaries of Python.
/// </summary>
/// <remarks>
/// The partial files split the dispatcher by subject: the pass, the sessions, the reports and the scheduling; the
/// review queue, the review and the merge; the worktrees and after_merge; the base branch and its repair
/// (<c>Dispatcher.Base.cs</c>, <c>Dispatcher.BaseFix.cs</c>).
/// </remarks>
public partial class Dispatcher
{
    /// <summary>
    /// <c>PLAN_CALLS</c>: the plan events that call a human to approve. The plan of a goal task is approved by the
    /// queue, and at night these would only wake the human.
    /// </summary>
    public static readonly IReadOnlySet<string> PlanCalls =
        new HashSet<string> { "plan_ready", "plan_updated", "plan_questions", "approve_hold", "plan_wait" };

    // _CRASHED: (project, task) → the error in the aiflow code that is already in the task log
    private static readonly ConcurrentDictionary<(string Root, string Task), string> Crashed = new();

    private readonly TimeProvider _clock;

    private readonly Func<string, JsonObject, (string State, string Note)> _mergeWorkflows;

    private readonly Func<string, JsonObject, MergeCheck> _mergeInspect;

    /// <summary>
    /// <paramref name="claude"/>, <paramref name="gh"/> and the background processes can be replaced (tests); by
    /// default they are the real ones. A tool that the machine does not have is a <see cref="MissingTool"/>.
    /// <paramref name="mergeWorkflows"/> checks the workflows on the merge commit of a task of a neighbour project
    /// (root of that project, the task → status and note); by default <see cref="MergeWorkflows.Check"/>.
    /// </summary>
    /// <remarks>
    /// <paramref name="mergeInspect"/> reads the workflows of the merge commit of this project's last merged task for the
    /// CD label (<see cref="CheckCd"/>); by default <see cref="MergeWorkflows.Inspect"/>. <paramref name="hosted"/> are the
    /// session CLIs beside Claude Code (by default Codex in the aiflow host).
    /// </remarks>
    public Dispatcher(Store store, IClaude? claude = null, IGh? gh = null, DispatchSpawners? spawners = null,
        TimeProvider? clock = null, Func<string, JsonObject, (string State, string Note)>? mergeWorkflows = null,
        Func<string, JsonObject, MergeCheck>? mergeInspect = null, IEnumerable<IAgentCli>? hosted = null)
    {
        Store = store;
        Root = store.Root;
        _clock = clock ?? TimeProvider.System;
        _mergeWorkflows = mergeWorkflows ?? ((root, task) => MergeWorkflows.Check(root, task, clock: _clock));
        _mergeInspect = mergeInspect ?? ((root, task) => MergeWorkflows.Inspect(root, task, clock: _clock));
        Spawners = spawners ?? new DispatchSpawners();
        Claude = claude ?? Tool(() => Aiflow.Tools.Claude.Create(Root));
        Gh = gh ?? Tool(() => GH.Create(Root));
        Clis = new SessionClis(Claude, hosted ?? SessionClis.HostedOf(Root));
    }

    public Store Store { get; }

    public string Root { get; }

    public IClaude Claude { get; }

    /// <summary>The session CLIs: Claude Code and the hosted ones; a session goes to the CLI that owns it.</summary>
    public SessionClis Clis { get; }

    public IGh Gh { get; }

    public DispatchSpawners Spawners { get; }

    /// <summary>The events of the current pass.</summary>
    public List<JsonObject> Events { get; private set; } = [];

    /// <summary>The project config of the current pass.</summary>
    public JsonObject Cfg { get; private set; } = [];

    /// <summary>The queue (<c>queue.json</c>) of the current pass.</summary>
    public JsonObject Q { get; private set; } = [];

    /// <summary>The sessions of the project by their short id (<c>claude agents</c>).</summary>
    public Dictionary<string, JsonObject> Sessions { get; private set; } = [];

    public Dictionary<string, JsonObject> ById { get; private set; } = [];

    public List<JsonObject> Tasks { get; private set; } = [];

    /// <summary>The after-merge commands already run in this project: one task at a time.</summary>
    public bool AfterMerging { get; set; }

    /// <summary>A worktree of this project is already being removed: one at a time.</summary>
    public bool Dropping { get; set; }

    private static IClaude Tool(Func<IClaude> make)
    {
        try
        {
            return make();
        }
        catch (AiflowError e)
        {
            return new MissingTool(e);
        }
    }

    private static IGh Tool(Func<IGh> make)
    {
        try
        {
            return make();
        }
        catch (AiflowError e)
        {
            return new MissingTool(e);
        }
    }

    // -- helpers

    /// <summary><c>auto_approves</c>: the plan of this task is approved by the queue (a goal task with goal_auto_approve).</summary>
    public bool AutoApproves(JsonObject t) =>
        Py.Truthy(t["goal"]) && (!Cfg.ContainsKey("goal_auto_approve") || Py.Truthy(Cfg["goal_auto_approve"]));

    /// <summary><c>emit</c>: an event of the pass; a <paramref name="key"/> already in <c>notified</c> is not sent again.</summary>
    public void Emit(JsonObject? t, string kind, string text, string? key = null)
    {
        if (t is not null && PlanCalls.Contains(kind) && AutoApproves(t))
        {
            kind = "goal_plan"; // in the event feed, without a system notification
        }

        if (t is not null && !string.IsNullOrEmpty(key))
        {
            var sent = SetDefaultArray(t, "notified");
            if (sent.Any(x => Py.AsString(x) == key))
            {
                return;
            }

            sent.Add(key);
            while (sent.Count > 100)
            {
                sent.RemoveAt(0);
            }
        }

        Events.Add(Store.Event(kind, t is null ? null : Py.Str(t["id"]), text));
    }

    /// <summary>
    /// <c>set_state</c>: <paramref name="code"/> is the reason code of the move (a key of <see cref="HumanCodes.Codes"/>):
    /// the statistics count by it; <paramref name="note"/> is the text for a human.
    /// </summary>
    public void SetState(JsonObject t, string state, string note = "", string code = "")
    {
        var old = t["state"];
        if (Py.AsString(old) == state && old is not null)
        {
            return;
        }

        var history = SetDefaultArray(t, "history");
        var entry = new JsonObject { ["at"] = Iso(), ["from"] = old?.DeepClone(), ["to"] = state, ["note"] = note };
        if (code.Length > 0)
        {
            entry["code"] = code;
        }

        history.Add(entry);
        var seen = TaskStates.VisitedStations(t);
        foreach (var s in new[] { Py.AsString(old), state })
        {
            if (s is not null && s != "done" && TaskStates.Station.TryGetValue(s, out var station))
            {
                seen.Add(station);
            }
        }

        t["stations"] = new JsonArray([.. seen.Order().Select(x => (JsonNode)x)]);
        while (history.Count > TaskStates.HistoryKeep)
        {
            history.RemoveAt(0);
        }

        t["state"] = state;
        t["state_at"] = Iso();
    }

    /// <summary><c>cur</c>: the last session of the role.</summary>
    public static JsonObject? Cur(JsonObject t, string role) =>
        Py.Or((t["sessions"] as JsonObject)?[role], null) is JsonArray { Count: > 0 } list ? list[^1] as JsonObject : null;

    /// <summary><c>sess</c>: the state of the session in <c>claude agents</c>.</summary>
    public JsonObject? Sess(JsonObject? entry) =>
        entry is not null && Py.Truthy(entry["id"]) ? Sessions.GetValueOrDefault(Py.Str(entry["id"])) : null;

    /// <summary><c>sstate</c>.</summary>
    public string? SState(JsonObject? entry) => Py.AsString(Sess(entry)?["state"]);

    /// <summary><c>session_uuid</c>: the full session id of the entry.</summary>
    public string? SessionUuid(JsonObject? e) =>
        Py.AsString(Py.Or(e?["session_id"], Sess(e)?["sessionId"]));

    /// <summary><c>release_lock</c>: the task no longer holds a review lock.</summary>
    public void ReleaseLock(JsonObject t)
    {
        var id = Py.Str(t["id"]);
        var locks = Py.Or(Q["review_locks"], null) as JsonArray ?? [];
        Q["review_locks"] = new JsonArray([.. locks.Where(x => Py.AsString(x) != id).Select(x => x?.DeepClone())]);
    }

    /// <summary><c>pause</c>: adds a reason to pause. The reasons are independent: one does not overwrite another.</summary>
    public void Pause(string reason, double? minutes, string text, string note = "")
    {
        var pauses = SetDefaultObject(Q, "pauses");
        if (pauses.ContainsKey(reason))
        {
            return;
        }

        string? until = minutes is { } m && m != 0 ? Time.Iso(Now() + TimeSpan.FromMinutes(m)) : null;
        pauses[reason] = new JsonObject { ["at"] = Iso(), ["until"] = until, ["note"] = note };
        Store.SyncQueue(Q);
        Emit(null, "paused", text);
    }

    /// <summary><c>role_of</c>: the role whose session list has the entry; <c>worker</c> otherwise.</summary>
    public static string RoleOf(JsonObject t, JsonObject entry)
    {
        foreach (var (role, list) in t["sessions"] as JsonObject ?? [])
        {
            if ((list as JsonArray ?? []).Any(e => JsonNode.DeepEquals(e?["id"], entry["id"])))
            {
                return role;
            }
        }

        return "worker";
    }

    private DateTimeOffset Now() => Time.Now(_clock);

    private string Iso() => Time.Iso(_clock);

    private double AgeMinutes(JsonNode? s) => Time.AgeMinutes(Py.AsString(s), _clock);

    private string BaseBranch => Py.Str(Cfg["base_branch"]);

    internal static JsonObject SetDefaultObject(JsonObject o, string key)
    {
        if (o.TryGetPropertyValue(key, out var v) && v is JsonObject existing)
        {
            return existing;
        }

        var created = new JsonObject();
        o[key] = created;
        return created;
    }

    internal static JsonArray SetDefaultArray(JsonObject o, string key)
    {
        if (o.TryGetPropertyValue(key, out var v) && v is JsonArray existing)
        {
            return existing;
        }

        var created = new JsonArray();
        o[key] = created;
        return created;
    }

    /// <summary><c>int(x or 0)</c> of a counter in a dictionary.</summary>
    internal static long Count(JsonObject? o, string key) => Py.Int(Py.Or(o?[key], null)) ?? 0;

    /// <summary><c>s[:n]</c>: the first <paramref name="n"/> code points.</summary>
    internal static string Head(string s, int n)
    {
        var sb = new StringBuilder();
        var i = 0;
        foreach (var r in s.EnumerateRunes())
        {
            if (i++ >= n)
            {
                break;
            }

            sb.Append(r.ToString());
        }

        return sb.ToString();
    }

    /// <summary><c>s[-n:]</c>: the last <paramref name="n"/> code points.</summary>
    internal static string Tail(string s, int n)
    {
        var runes = s.EnumerateRunes().ToList();
        return runes.Count <= n ? s : string.Concat(runes.Skip(runes.Count - n).Select(r => r.ToString()));
    }

    /// <summary><c>int(x)</c> of a float, as Python prints it in a text.</summary>
    internal static string IntText(double x) => ((long)Math.Truncate(x)).ToString(CultureInfo.InvariantCulture);
}
