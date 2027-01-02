using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;
using Aiflow.Tools.Sessions;
using static Aiflow.View.ViewNodes;

namespace Aiflow.View;

/// <summary>
/// The queue state for the panel and <c>aiflow status</c>. The data is a <see cref="JsonObject"/> with the keys in a
/// fixed order; an integer stays an integer, a float a float.
/// </summary>
public static partial class ViewState
{
    /// <summary>
    /// The state of the queue and of each task. <paramref name="sessions"/>: the live sessions of Claude Code by id
    /// (<c>{state, waitingFor}</c>); <paramref name="links"/>: the panel of the running service (default: read on
    /// this machine); <paramref name="version"/>: the build shown (default <see cref="BuildInfo.Current"/>).
    /// <paramref name="cache"/>: the long-lived cache of the panel (<see cref="StateCache"/>); null: every file is read.
    /// The result is the same with and without it.
    /// </summary>
    public static JsonObject BuildState(Store store, JsonObject? sessions = null, string repoUrl = "", TimeProvider? clock = null,
        IPanelLinks? links = null, string? version = null, StateCache? cache = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        if (cache is null)
        {
            return Build(store, sessions, repoUrl, clock, links, version, null, null);
        }

        var memo = cache.For(PanelLinks.ProjectKey(store.Root));
        lock (memo.Gate)
        {
            var info = new StateBuildInfo();
            var state = Build(store, sessions, repoUrl, clock, links, version, memo, info);
            memo.Last = info;
            return state;
        }
    }

    private static JsonObject Build(Store store, JsonObject? sessions, string repoUrl, TimeProvider? clock, IPanelLinks? links,
        string? version, StateCache.ProjectCache? memo, StateBuildInfo? info)
    {
        links ??= new PanelLinksProvider();
        var cfg = store.Config();
        var q = store.Queue();
        var tasks = memo is null ? store.Tasks() : memo.Tasks(store, info!);
        Func<string, JsonNode?> reviews = memo is null ? store.Review : id => memo.Review(store, id, info!);
        var panel = links.PanelUrl();
        var project = PanelLinks.ProjectKey(store.Root);
        var prices = Prices.Table();
        var windows = Prices.Windows();
        var pricesKey = string.Join(";", prices.Select(p => $"{p.Key}={p.Value}"))
            + "|" + string.Join(";", windows.OrderBy(w => w.Key, StringComparer.Ordinal).Select(w => $"{w.Key}={w.Value}"));
        var projectUsage = new JsonObject();
        var output = new JsonArray();
        var byId = new Dictionary<string, JsonObject>();
        foreach (var t in tasks)
        {
            byId[JsonRead.Str(t["id"])] = t;
        }

        // commands of the panel and the CLI the queue has not run yet: the buttons of the task stay off after a reload
        var waitingCmds = new Dictionary<string, JsonArray>();
        foreach (var c in memo is null ? store.PendingCommands() : memo.PendingCommands(store))
        {
            if (c is JsonObject cmd && JsonRead.Truthy(cmd["id"]))
            {
                var kind = Text(cmd["cmd"]) ?? string.Empty;
                var keys = new List<string> { JsonRead.Str(cmd["id"]) };
                if (kind == "cancel" && JsonRead.Truthy(cmd["with_dependents"]))
                {
                    // the dependents of this project that the queued cancel takes with it are busy too
                    keys.AddRange((JsonRead.Or(cmd["confirmed"], null) as JsonArray ?? []).Select(x => JsonRead.Str(x)).Where(x => !x.Contains('/')));
                }

                foreach (var key in keys)
                {
                    if (!waitingCmds.TryGetValue(key, out var list))
                    {
                        waitingCmds[key] = list = [];
                    }

                    list.Add(kind);
                }
            }
        }

        var maxRounds = JsonRead.Int(cfg["max_rounds"]) ?? 0;
        // the inputs every row shares: a change rebuilds every kept row
        var shared = memo is null ? string.Empty
            : string.Join("\n", Lang.Current, repoUrl, panel, project, pricesKey, cfg.ToJsonString());
        var now = Time.Now(clock);
        foreach (var t in tasks)
        {
            JsonObject Fresh() => TaskRow(store, t, tasks, byId, cfg, q, sessions, repoUrl, clock, prices, windows, projectUsage,
                waitingCmds, maxRounds, project, panel, reviews, info);
            var id = JsonRead.Str(t["id"]);
            if (memo is null)
            {
                output.Add(Fresh());
                continue;
            }

            if (!Keepable(store, t, sessions))
            {
                memo.Drop(id);
                info!.RowsBuilt++;
                output.Add(Fresh());
                continue;
            }

            var inputs = RowInputs(store, t, sessions, q, waitingCmds, shared, memo.TaskKey(id));
            if (memo.Row(id, inputs, MeterKey(t), now) is { } kept)
            {
                info!.RowsReused++;
                Usage.Add(projectUsage, Usage.TaskUsage(t)); // TaskRow adds it for a built row
                var copy = (JsonObject)kept.DeepClone();
                copy["steps"] = new JsonArray([.. Usage.TaskSteps(t, clock)]); // the only field that follows the clock
                output.Add(copy);
                continue;
            }

            info!.RowsBuilt++;
            var row = Fresh();
            // the meter generations after the build: a compute during the build is in the row already
            memo.Keep(id, inputs, MeterKey(t), row, now);
            output.Add(row.DeepClone());
        }

        memo?.Prune(tasks);
        var coordinator = memo is null ? Usage.CoordinatorState(store, prices) : memo.Coordinator(store, prices, pricesKey);
        var raw = coordinator["raw"] as JsonObject ?? [];
        coordinator.Remove("raw");
        Usage.Add(projectUsage, raw);
        var (totalUsage, totalCost, unpriced) = Prices.Priced(projectUsage, prices);
        var state = new JsonObject
        {
            ["version"] = version ?? BuildInfo.Current,
            ["lang"] = Lang.Current,
            ["repo"] = Path.GetFileName(RealPath.Pure(store.Root)),
            ["repo_url"] = repoUrl,
            ["base"] = C(cfg["base_branch"]),
        };
        if (JsonRead.Truthy(q["base_ci"]))
        {
            state["base_ci"] = C(q["base_ci"]); // CI/CD of the base branch: no data, no field
        }

        // what the user can start by hand; the list of another base branch is an old one
        if (q["manual_workflows"] is JsonObject manual && manual["list"] is JsonArray { Count: > 0 } workflows
            && JsonRead.AsString(manual["branch"]) == JsonRead.AsString(cfg["base_branch"]))
        {
            state["manual_workflows"] = C(workflows);
        }

        // CD of the last merge: the dispatcher reads it, the state only passes it on (ok | fail | running, else null)
        var cdState = JsonRead.AsString((JsonRead.Or(q["cd"], null) as JsonObject)?["state"]);
        state["cd"] = cdState is "ok" or "fail" or "running" ? cdState : null;
        state["paused"] = PausedState(q);
        state["review_hold"] = ReviewHoldState(q, cfg, byId, clock);
        state["review_lock"] = C(q["review_lock"]);
        state["concurrency"] = C(cfg["concurrency"]);
        state["can_design"] = DesignStage.Available(cfg); // the command itself stays on the machine
        state["monitor_pid"] = new FileLock(Path.Combine(store.Runs, "monitor.lock")).Owner();
        state["tick_error"] = C(AiflowJson.Read(Path.Combine(store.Runs, "tick_error.json"))); // the queue pass fails: the service writes it
        state["usage"] = totalUsage;
        state["cost"] = ExactNumbers.Round(totalCost, 4);
        state["unpriced"] = new JsonArray([.. unpriced.Select(u => (JsonNode?)u)]);
        state["coordinator"] = coordinator; // the "Give a task" chats: in the project total, of no task
        state["tasks"] = output;
        var events = memo is null ? store.Events(40) : memo.Events(store, 40);
        events.Reverse();
        var lines = new JsonArray([.. events.Select(C)]);
        foreach (var line in lines.OfType<JsonObject>())
        {
            line.Remove("changes"); // the values of changed settings stay in the journal: the text of the line says them
        }

        state["events"] = lines;
        state["now"] = Time.Iso(clock);
        state["stats"] = Stats.Build(store, Stats.DefaultDays, tasks, clock, memo is null ? null : reviews);
        return state;
    }

    /// <summary>
    /// The row of the task can be kept between builds: a finished task (<see cref="StateCache.Final"/>) whose row depends on
    /// nothing that cannot be keyed cheaply. Not kept: a goal (its <c>goal_info</c> follows every child task); a task with
    /// a <c>phase.json</c> (a live review process); and for an answered task, which is not terminal, also a
    /// <c>serve.json</c> (live processes), a stop at the usage limit (the line follows the queue pauses and the clock) and a
    /// working current session (<c>active_at</c> follows its transcript).
    /// </summary>
    private static bool Keepable(Store store, JsonObject t, JsonObject? sessions)
    {
        if (State(t) is not { } st || !StateCache.Final(st) || JsonRead.AsString(t["kind"]) == "goal")
        {
            return false;
        }

        var id = JsonRead.Str(t["id"]);
        if (File.Exists(Path.Combine(store.Runs, id, "phase.json")))
        {
            return false;
        }

        if (TaskStates.Terminal.Contains(st))
        {
            return true;
        }

        return !File.Exists(ServeFile.ServePath(store, id)) && !JsonRead.Truthy(t["limit_stopped"])
            && !JsonRead.Truthy(t[TaskKeys.NetworkStopped])
            && JsonRead.AsString(CurrentSession(t, sessions)["state"]) != "working";
    }

    /// <summary>
    /// The inputs of a kept row, read before it is built (a change during the build shows on the next request). Rule for
    /// <see cref="TaskRow"/>: every input it reads for a finished task is a part of this key (or of
    /// <see cref="Keepable"/>, or recomputed as <c>steps</c>), else a kept row shows a stale value.
    /// </summary>
    private static string RowInputs(Store store, JsonObject t, JsonObject? sessions, JsonObject q,
        Dictionary<string, JsonArray> waitingCmds, string shared, string taskKey)
    {
        var id = JsonRead.Str(t["id"]);
        var dir = Path.Combine(store.Runs, id);
        var parts = new List<string>
        {
            shared,
            taskKey,
            StateCache.FileKey(Path.Combine(dir, "review.json")),
            StateCache.FileKey(Path.Combine(dir, "reviewer.json")),
            StateCache.FileKey(Path.Combine(dir, "report.json")), // Reported: a new report hides "waiting for your answer"
            Items(q["review_locks"]).Any(x => JsonRead.AsString(x) == id) ? "locked" : "free",
            waitingCmds.TryGetValue(id, out var cmds) ? cmds.ToJsonString() : "[]",
        };
        var afterMerge = Path.Combine(dir, "after_merge");
        parts.Add(Directory.Exists(afterMerge)
            ? string.Join(",", Directory.GetFiles(afterMerge).Select(Path.GetFileName).Order(StringComparer.Ordinal))
            : "-");
        foreach (var role in TaskStates.SessionRoles)
        {
            foreach (var x in Items(Obj(t["sessions"])?[role]))
            {
                var sid = JsonRead.Str((x as JsonObject)?["id"]);
                parts.Add(sid + "=" + (sessions?[sid]?.ToJsonString() ?? string.Empty));
            }
        }

        return string.Join("\n", parts);
    }

    // the meter generations of the task's sessions (SessionMeter.Generation): a recorded value rebuilds the row
    private static string MeterKey(JsonObject t)
    {
        var parts = new List<string>();
        foreach (var role in TaskStates.SessionRoles)
        {
            foreach (var x in Items(Obj(t["sessions"])?[role]))
            {
                if (x is JsonObject e && JsonRead.Truthy(e["session_id"]))
                {
                    parts.Add(SessionMeter.Generation(JsonRead.Str(e["session_id"])).ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
            }
        }

        return string.Join(",", parts);
    }

    // Every input of a finished task's row must be in RowInputs, Keepable or recomputed (steps): see RowInputs
    private static JsonObject TaskRow(Store store, JsonObject t, List<JsonObject> tasks, Dictionary<string, JsonObject> byId,
        JsonObject cfg, JsonObject q, JsonObject? sessions, string repoUrl, TimeProvider? clock,
        IReadOnlyDictionary<string, Price> prices, IReadOnlyDictionary<string, long> windows, JsonObject projectUsage,
        Dictionary<string, JsonArray> waitingCmds,
        long cfgRounds, string project, string panel, Func<string, JsonNode?> reviews, StateBuildInfo? info)
    {
        var id = JsonRead.Str(t["id"]);
        var st = State(t);
        var terminal = st is not null && TaskStates.Terminal.Contains(st);
        var waitsFor = st is "new" or "approved" ? Deps.WaitingDeps(store, t, byId) : [];
        var (usage, cost, _) = Prices.Priced(Usage.TaskUsage(t), prices);
        Usage.Add(projectUsage, Usage.TaskUsage(t));
        var cur = CurrentSession(t, sessions);
        var curState = JsonRead.AsString(cur["state"]);
        var listed = SessionList(store, t, sessions, prices, windows, terminal, info);
        var review = Obj(reviews(id)) ?? [];
        var pr = t["pr"];
        var unplanned = Amendments.Unplanned(t);
        var reworking = st == "plan_review" && JsonRead.AsString(cur["role"]) == "planner" && curState == "working"
            && unplanned.Count == 0 && !IsFinishingPlanTurn(t, cur, sessions);
        // read report.json only when it matters: a blocked session of an open task
        var reported = curState == "blocked" && !terminal && Reported(store, t, cur);
        var needs = Needs(t, st, cur, unplanned, reworking, clock, reported);
        var doingSelf = st == "planning" && JsonRead.AsString(t["route"]) == "self";
        var goal = JsonRead.AsString(t["kind"]) == "goal" ? GoalView(t, tasks, cfg, needs) : null;
        var pending = ScriptsPending(t, cfg);
        var (stage, skipped) = BoardPosition(t, JsonRead.Truthy(pr), pending, IsMerging(store, t) || ApprovalPending(store, t));
        var maxRounds = cfgRounds + Count(t["extra_rounds"]);
        var wanted = ProtectedPaths.WantedPaths(t, review, cfg);
        var activity = Activity(store, t, st, terminal, doingSelf, waitsFor, reworking, unplanned, q, curState, maxRounds, clock, reviews);
        var row = new JsonObject
        {
            ["id"] = id,
            ["title"] = t.TryGetPropertyValue("title", out var title) ? C(title) : (JsonNode)string.Empty,
            ["state"] = st,
            ["label"] = Label(t, st, doingSelf),
            ["kind"] = C(JsonRead.Or(t["kind"], "task")),
            ["interactive"] = TaskStates.IsInteractive(t),
            ["answer"] = st == "answered" ? C(Obj(t["answer"])?["summary"]) : st == "done" ? (JsonNode?)Usage.DoneNote(t) : null,
            ["stage"] = stage,
            ["skipped"] = new JsonArray([.. skipped.Select(i => (JsonNode?)i)]),
            ["complexity"] = C(t["complexity"]),
            ["pr"] = C(pr),
            ["pr_state"] = JsonRead.Truthy(pr) ? C(JsonRead.Or(st == "merged" ? JsonValue.Create("merged") : t["pr_state"], null)) : null,
            ["pr_url"] = JsonRead.Truthy(pr) && repoUrl.Length > 0 ? $"{repoUrl}/pull/{JsonRead.Str(pr)}" : null,
            ["rounds"] = C(review["round"]),
            ["max_rounds"] = maxRounds,
            // allowed by a person, then by aiflow itself (a task of a goal)
            ["allowed_paths"] = new JsonArray([.. Items(t["allowed_protected_paths"]).Concat(Items(t["goal_allowed_paths"]))
                .Select(JsonRead.Str).Distinct(StringComparer.Ordinal).Select(p => (JsonNode?)p)]),
            ["tokens"] = Usage.TaskTokens(t),
            ["cycles"] = Usage.TaskCycles(t),
            ["steps"] = new JsonArray([.. Usage.TaskSteps(t, clock)]),
            ["usage"] = usage,
            ["cost"] = ExactNumbers.Round(cost, 4),
            ["session"] = cur,
            ["session_error"] = SessionError(t, cur, sessions, terminal),
            ["sessions"] = new JsonArray([.. listed]),
            ["session_steps"] = SessionSteps(store, t, sessions, reviews),
            ["session_now"] = SessionNow(store, t, cur, sessions),
            ["pending"] = waitingCmds.TryGetValue(id, out var cmds) ? cmds : new JsonArray(),
            ["needs"] = needs,
            ["action"] = st == "needs_human" ? C(t["human_action"]) : null,
            ["hold"] = terminal ? null : C(t["hold"]),
            ["limit_hold"] = TaskStates.HeldBy(t) is null ? null : C(t[TaskKeys.LimitHold]),
            ["activity"] = activity,
            ["waits_for"] = new JsonArray([.. waitsFor.Select(w => (JsonNode?)w)]),
            ["serve"] = terminal ? new JsonArray() : new JsonArray([.. ServeFile.View(store, id)]),
            ["ci"] = st is "ready" or "in_review" ? C(t["ci"]) : null,
            ["ci_checks"] = C(JsonRead.Or(t["ci_checks"], null)),
            ["step_scripts"] = new JsonArray([.. StepScripts(t, cfg, store.Runs)]),
            ["scripts_pending"] = pending,
            ["models"] = Models(t),
            ["reviewer_session"] = C(ReviewerSession(store, id)?["session"]),
            ["depends_on"] = C(JsonRead.Or(t["depends_on"], new JsonArray())),
            ["state_at"] = C(t["state_at"]),
            ["split_of"] = C(t["split_of"]),
            ["split_into"] = C(JsonRead.Or(t["split_into"], new JsonArray())),
            ["goal"] = C(t["goal"]),
            ["goal_round"] = JsonRead.Truthy(t["goal"]) ? C(t["goal_round"]) : null,
            ["goal_info"] = goal,
            ["created_at"] = C(t["created_at"]),
            ["updated_at"] = TaskUpdatedAt(t),
            ["active_at"] = LastActivity(store, t, curState, clock),
            ["open_url"] = panel.Length > 0 ? PanelLinks.TaskOpenUrl(project, id, panel, app: false) : null,
            ["launching"] = JsonRead.Truthy(t["launching"]),
            ["review_lock"] = Items(q["review_locks"]).Any(x => JsonRead.AsString(x) == id),
            ["amendments"] = Items(t["amendments"]).Count(),
            ["amend_pending"] = Amendments.Active(t).Count(a => !JsonRead.Truthy(a["delivered_at"])),
            // protected paths the task needs and has not got: the "Allow paths…" button stays until they are allowed
            ["wants_paths"] = new JsonArray([.. wanted.Select(w => (JsonNode?)w)]),
            // the planner's open questions from the plan: the panel shows them instead of the "Approve plan" button
            ["questions"] = st == "plan_review" ? C(JsonRead.Or(t["plan_questions"], new JsonArray())) : new JsonArray(),
            // the plan is approved, the queue pass has not moved the task on yet: the panel hides "Approve plan"
            ["plan_approved"] = st == "plan_review" && TaskApproval.Of(t).Plan,
            // what the button of a notification is about: approve and retry take it as `value` (NotifiedVersion)
            ["plan_at"] = st == "plan_review" ? C(t["plan_at"]) : null,
            ["stop_at"] = st == "needs_human" ? C(t["state_at"]) : null,
            ["asks_paths"] = wanted.Count > 0,
            // the plugin that queued the task; its key for the task is a name of its own work and stays here
            ["queued_by"] = C((t[TaskKeys.QueuedBy] as JsonObject)?["plugin"]),
        };
        // only for a task that can have it: the panel shows the menu item by the presence of the key
        if (TaskStates.WhyNoAutoApprove(t) is null)
        {
            row["auto_approve"] = TaskStates.IsAutoApproved(t);
        }

        if (goal is not null && !JsonRead.Truthy(row["activity"]) && st is not null && TaskStates.GoalStates.Contains(st))
        {
            row["activity"] = C(goal["text"]);
        }

        // The task waits for the user and its row on the board is empty: it looks stuck. The "Waiting for you" block says
        // it, but people look at the row too.
        if (needs is not null && !JsonRead.Truthy(row["activity"]))
        {
            row["activity"] = Lang.L("ждёт вас: ", "waiting for you: ") + needs;
        }

        return row;
    }

    // the last session of the role that works now (DesignStage.CurrentRoles): {role, id, state, waiting}; {} without one
    private static JsonObject CurrentSession(JsonObject t, JsonObject? sessions)
    {
        foreach (var role in DesignStage.CurrentRoles(t))
        {
            var list = Items(Obj(t["sessions"])?[role]).ToList();
            if (list.Count > 0)
            {
                var e = list[^1] as JsonObject ?? [];
                var live = Obj(sessions?[JsonRead.Str(e["id"])]) ?? [];
                return new JsonObject
                {
                    ["role"] = role,
                    ["id"] = C(e["id"]),
                    ["state"] = C(live["state"]),
                    ["waiting"] = C(live["waitingFor"]),
                };
            }
        }

        return [];
    }

    // the planner just reported plan_ready and is still finishing that same turn (not revising, no newer turn started)
    private static bool IsFinishingPlanTurn(JsonObject t, JsonObject cur, JsonObject? sessions) =>
        !JsonRead.Truthy(t[TaskKeys.Revising])
        && JsonRead.AsString(cur["id"]) is { } curId
        && Time.ParseIso(Text(t["plan_at"])) is { } planAt
        && Time.ParseIso(Text(Obj(sessions?[curId])?["turnAt"])) is { } turnAt
        && turnAt <= planAt;

    // {text, at} of the error that stopped the current session: the session map has one only while the record is failed. A
    // stop at the usage limit has its own text
    private static JsonObject? SessionError(JsonObject t, JsonObject cur, JsonObject? sessions, bool terminal)
    {
        if (terminal || JsonRead.Truthy(t["limit_stopped"]) || JsonRead.Truthy(t[TaskKeys.NetworkStopped])
            || JsonRead.AsString(cur["id"]) is not { } id
            || Obj(sessions?[id]) is not { } live || Text(live["error"]) is not { Length: > 0 } text)
        {
            return null;
        }

        return new JsonObject { ["text"] = text, ["at"] = C(live["updatedAt"]) };
    }

    // every session of the task in the order of start: the panel shows any of them for reading
    private static List<JsonNode?> SessionList(Store store, JsonObject t, JsonObject? sessions,
        IReadOnlyDictionary<string, Price> prices, IReadOnlyDictionary<string, long> windows, bool terminal, StateBuildInfo? info)
    {
        var every = new List<(string Role, int N, JsonObject E)>();
        foreach (var role in TaskStates.SessionRoles)
        {
            var n = 0;
            foreach (var x in Items(Obj(t["sessions"])?[role]))
            {
                n++;
                if (x is JsonObject e && JsonRead.Truthy(e["id"]) && JsonRead.Truthy(e["session_id"]))
                {
                    every.Add((role, n, e));
                }
            }
        }

        var listed = every
            .OrderBy(x => Text(x.E["started_at"]) ?? string.Empty, StringComparer.Ordinal)
            .Select(x =>
            {
                var s = new JsonObject
                {
                    ["role"] = x.Role,
                    ["n"] = x.N,
                    ["id"] = C(x.E["id"]),
                    ["started_at"] = C(x.E["started_at"]),
                    ["model"] = C(x.E["model"]),
                    ["purpose"] = SessionPurpose(t, x.N, x.E),
                    ["state"] = C(Obj(sessions?[JsonRead.Str(x.E["id"])])?["state"]),
                };
                if (Text(x.E["continues"]) is { } continues)
                {
                    s["continues"] = continues; // the session this one continues (a wake resumed it as a new one)
                }

                if (HostedSessions.Chat(JsonRead.Str(x.E["id"])))
                {
                    s["chat"] = true; // a session in the holder: the console shows it as a chat
                }

                // context share, cost and tokens from the transcript; absent while the session has no answer yet. In the
                // service the value comes from the cache and a stale one is computed in the background, sessions of
                // open tasks first
                var sessionId = JsonRead.Str(x.E["session_id"]);
                if (info is not null)
                {
                    info.MeterReads++;
                }

                var (meta, stale) = SessionMeter.Read(sessionId, Text(x.E["model"]), JsonRead.Int(x.E["window"]) ?? 0, prices, windows);
                if (stale)
                {
                    SessionMeter.Queue?.Enqueue(sessionId, active: !terminal);
                }

                if (meta.Context is { } context)
                {
                    s["context"] = context;
                }

                if (meta.Cost is { } sessionCost)
                {
                    s["cost"] = ExactNumbers.Round(sessionCost, 4);
                }

                if (meta.Tokens is { } sessionTokens)
                {
                    s["tokens"] = sessionTokens;
                }

                return s;
            })
            .Concat(ReviewerSessions(store, JsonRead.Str(t["id"])));
        return [.. listed.OrderBy(s => Text(s["started_at"]) ?? string.Empty, StringComparer.Ordinal).Cast<JsonNode?>()];
    }

    // the role of the current session wrote a report that the queue has not applied yet: the session ended its turn with
    // the report, it does not wait for an answer. The next pass moves the task on (plan_ready: to the plan review)
    private static bool Reported(Store store, JsonObject t, JsonObject cur) =>
        store.Report(JsonRead.Str(t["id"])) is JsonObject rep && rep.Count > 0
        && JsonRead.AsString(rep["role"]) == JsonRead.AsString(cur["role"]) && !JsonNode.DeepEquals(rep["rid"], t["report_seen"]);

    // what the task waits from the user, or null
    private static string? Needs(JsonObject t, string? st, JsonObject cur, List<JsonObject> unplanned, bool reworking, TimeProvider? clock,
        bool reported)
    {
        var curState = JsonRead.AsString(cur["state"]);
        var approval = TaskApproval.Of(t);
        if (st == "plan_review" && approval.PlanHeldSince is not null)
        {
            return null; // approved: waits until the planner finishes the rework
        }

        // a question in the card of the chat waits for the user at every stage, also after the plan report
        if (curState == "blocked" && st != "needs_human" && !(st is not null && TaskStates.Terminal.Contains(st))
            && Obj(t["waits"]) is { } asked && JsonRead.Truthy(asked["ask"]) && JsonNode.DeepEquals(asked["sid"], cur["id"]))
        {
            return Lang.L($"сессия ждёт ответа: {Text(asked["text"])}", $"the session is waiting for your answer: {Text(asked["text"])}");
        }

        if (reworking)
        {
            return null;
        }

        if (st == "plan_review" && !approval.Plan && unplanned.Count > 0)
        {
            // the user's amendment is not in the plan yet: nothing to approve. The user waits here only when the planner
            // does not work and the amendment does not reach it
            var oldest = unplanned.Select(a => Text(a["at"]) ?? string.Empty).Min(StringComparer.Ordinal);
            if (curState != "working" && Time.AgeMinutes(oldest, clock) > 10)
            {
                var nums = Amendments.Numbers(unplanned);
                return Lang.L($"дополнение {nums} не попало в план: планировщик не работает — откройте его сессию",
                    $"addition {nums} is not in the plan: the planner is not working — open its session");
            }

            return null;
        }

        if (st == "plan_review" && !approval.Plan)
        {
            var needs = Lang.L("обсудить и одобрить план", "discuss and approve the plan");
            if (JsonRead.Truthy(t["plan_questions"]))
            {
                var n = Items(t["plan_questions"]).Count();
                needs = Lang.L($"ответить на вопросы планировщика ({n}): пока они открыты, план не одобрить",
                    $"answer the planner's questions ({n}): the plan cannot be approved while they are open");
            }

            if (JsonRead.Truthy(t["split_into"]))
            {
                // the task was split: only the plan of its first part is approved
                var into = Items(t["split_into"]).Select(JsonRead.Str).ToList();
                var parts = into.Count + 1;
                var rest = string.Join(", ", into);
                needs += Lang.L($" первой части (всего частей: {parts}; остальные: {rest})",
                    $" of the first part (parts in all: {parts}; the others: {rest})");
            }
            else if (JsonRead.Truthy(t["split_of"]))
            {
                var of = JsonRead.Str(t["split_of"]);
                needs += Lang.L($" этой части задачи {of}", $" of this part of task {of}");
            }

            return needs;
        }

        if (StopText(t, st) is not null)
        {
            return null; // aiflow handles the stop itself
        }

        if (st == "needs_human")
        {
            var reason = HumanCodes.ShortReason(Text(t["human_reason"]));
            return reason.Length > 0 ? reason : Lang.L("нужен человек", "needs you");
        }

        if (st == "in_progress" && TaskStates.IsInteractive(t) && curState is "done" or "blocked")
        {
            return Lang.L("интерактивная сессия ждёт вас — откройте её", "the interactive session needs you — open it");
        }

        if (st == DesignStage.State && curState is "done" or "blocked")
        {
            return Lang.L("дизайнер ждёт вас — посмотрите интерфейс и ответьте в его сессии",
                "the designer is waiting for you — look at the interface and answer in its session");
        }

        if (st == "discussing" && curState is "done" or "blocked")
        {
            return JsonRead.AsString(t["kind"]) == "ask"
                ? Lang.L("вопрос ждёт вас — откройте сессию", "the question is waiting for you — open the session")
                : Lang.L("обсуждение ждёт вас — откройте сессию", "the discussion is waiting for you — open the session");
        }

        if (curState == "blocked" && !reported && !(st is not null && TaskStates.Terminal.Contains(st)) && st != "new")
        {
            // "blocked" is a real question and also the end of a turn: the session waits for a person only when Claude
            // Code named what it waits for, the queue recorded its question (waits), or the planner answers the plan review.
            // The queue answers the questions of a plugin agent itself: only what it recorded asks for the user
            var waits = t["waits"];
            var recorded = JsonNode.DeepEquals(Obj(waits)?["sid"], cur["id"]) ? waits : null;
            var said = Text(Obj(recorded)?["text"]) ?? string.Empty;
            var answering = st == "plan_check" && JsonRead.AsString(Obj(t["plan_check"])?["phase"]) == "answering";
            if (recorded is not null || (!TaskStates.IsAgent(t) && (JsonRead.Truthy(cur["waiting"]) || answering)))
            {
                if (said.Length > 0)
                {
                    return Lang.L($"сессия ждёт ответа: {said}", $"the session is waiting for your answer: {said}");
                }

                var what = JsonRead.Truthy(cur["waiting"]) ? JsonRead.Str(cur["waiting"]) : Lang.L("вопрос", "question");
                return Lang.L($"сессия ждёт ответа ({what})", $"the session is waiting for your answer ({what})");
            }
        }

        return null;
    }

    // a stop of a goal or of its task that aiflow handles without the user; null for any other
    private static string? StopText(JsonObject t, string? st)
    {
        if (st != "needs_human" || JsonRead.Truthy(t["hold"]) || Obj(t["goal_stop"]) is not { } stop)
        {
            return null;
        }

        var why = HumanCodes.ShortReason(Text(t["human_reason"]));
        var next = JsonRead.Truthy(t["retry_requested"]) ? Lang.L("Takt продолжает задачу", "Takt sends the task on")
            : JsonRead.AsString(stop["by"]) == "queue" ? Lang.L("Takt скоро повторит сам", "Takt retries it soon")
            : Lang.L("решает сессия цели", "the goal session decides");
        return why.Length > 0 ? $"{next}: {why}" : next;
    }

    // the line under the task title on the board
    private static string? Activity(Store store, JsonObject t, string? st, bool terminal, bool doingSelf, List<string> waitsFor,
        bool reworking, List<JsonObject> unplanned, JsonObject q, string? curState, long maxRounds, TimeProvider? clock,
        Func<string, JsonNode?> reviews)
    {
        if (JsonRead.Truthy(t["hold"]) && !terminal)
        {
            return HoldText(t);
        }

        if (TaskStates.HeldBy(t) is { } provider)
        {
            return QueueHolds.LimitHoldText(provider);
        }

        if (doingSelf)
        {
            var note = JsonRead.Truthy(t["route_note"]) ? JsonRead.Str(t["route_note"]) : null;
            return Lang.L("планировщик делает сам, PR появится по готовности", "the planner does it, the PR appears when it is ready")
                + (note is not null ? Lang.L($". Что делает: {note}", $". Doing: {note}") : string.Empty);
        }

        if (JsonRead.Truthy(t["limit_stopped"]) && !terminal)
        {
            return LimitText(q, clock);
        }

        if (JsonRead.Truthy(t[TaskKeys.NetworkStopped]) && !terminal)
        {
            return Lang.L("нет сети — перезапустится автоматически при появлении связи",
                "no network — will restart automatically when online");
        }

        if (StopText(t, st) is { } stopped)
        {
            return stopped;
        }

        if (waitsFor.Count > 0)
        {
            return Lang.L("ждёт задачу: ", "waits for task: ") + string.Join(", ", waitsFor);
        }

        if (st == TaskStates.AgentChecking)
        {
            return AgentCheckActivity(store, t, q);
        }

        if (st == "plan_check")
        {
            return PlanCheckActivity(t, store, clock);
        }

        if (reworking)
        {
            return JsonRead.Truthy(t["plan_questions"])
                ? Lang.L("планировщик вносит ваши ответы в план: одобрить или ответить снова можно после этого",
                    "the planner is putting your answers into the plan: approve or answer again after that")
                : Lang.L("планировщик дорабатывает план: одобрить можно после этого",
                    "the planner is reworking the plan: approve it after that");
        }

        if (st == "plan_review" && unplanned.Count > 0)
        {
            var nums = Amendments.Numbers(unplanned);
            return Lang.L($"планировщик вносит в план дополнение {nums}: план будет готов после этого",
                $"the planner is adding addition {nums} to the plan: the plan is ready after that");
        }

        if (st == "ready" && JsonRead.Truthy(q["review_hold"]) && !JsonRead.Truthy(q["paused"])
            && TaskStates.BlockingPauses(Obj(q["pauses"]), t) is { Count: > 0 } blocking)
        {
            if (blocking.Contains("integration_red"))
            {
                return Lang.L("ревью начнётся, когда базовая ветка позеленеет", "the review starts when the base branch turns green");
            }

            var why = string.Join(", ", blocking.Select(r => TaskStates.PauseNames.TryGetValue(r, out var name) ? name : r));
            return Lang.L($"ревью ждёт: {why}", $"the review waits: {why}");
        }

        return ReviewActivity(store, t, curState, maxRounds, clock, reviews);
    }

    // what a task in agent_checking waits for; a passed check before the work and a paused queue stand in for "runs"
    private static string AgentCheckActivity(Store store, JsonObject t, JsonObject q)
    {
        if (new FileLock(Path.Combine(store.Runs, "monitor.lock")).Owner() == 0)
        {
            return Lang.L("проверка плагина ждёт службу Takt", "the plugin check waits for the Takt service");
        }

        var run = Obj(t[TaskKeys.AgentRun]);
        var check = Obj(run?["check"]);
        var name = Text(run?["plugin"]) ?? string.Empty;
        var before = JsonRead.AsString(check?["phase"]) == AgentCheckOutcome.Before;
        if (before && AgentRunFiles.Of(store, JsonRead.Str(t["id"])).Check(JsonRead.Int(check?["n"]) ?? 0)?.Outcome
            == AgentCheckOutcome.Passed)
        {
            return Lang.L($"проверка плагина {name} пройдена, агент ждёт запуска",
                $"the check of the plugin {name} passed, the agent waits for its start");
        }

        if (TaskStates.QueuePauses(Obj(q["pauses"])).Count > 0)
        {
            return Lang.L($"проверка плагина {name}: очередь на паузе", $"the check of the plugin {name}: the queue is paused");
        }

        return before
            ? Lang.L($"идёт проверка плагина {name}, до работы", $"the check of the plugin {name} runs, before the work")
            : Lang.L($"идёт проверка плагина {name}, результата", $"the check of the plugin {name} runs, of the result");
    }

    private static string? Label(JsonObject t, string? st, bool doingSelf)
    {
        if (doingSelf)
        {
            return Lang.L("планировщик делает сам", "the planner does it");
        }

        if (st == "discussing" && JsonRead.AsString(t["kind"]) == "ask")
        {
            return Lang.L("вопрос", "question");
        }

        if (st == "in_progress" && TaskStates.IsInteractive(t))
        {
            return Lang.L("интерактивная сессия", "interactive session");
        }

        return st is not null && TaskStates.StageLabel.TryGetValue(st, out var label) ? label : st;
    }

    // the model fields that are set in the task
    private static JsonObject Models(JsonObject t)
    {
        var output = new JsonObject();
        foreach (var f in Aiflow.Core.Models.ModelFields)
        {
            if (JsonRead.Truthy(t[f]))
            {
                output[f] = C(t[f]);
            }
        }

        return output;
    }
}
