using System.Globalization;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;
using Aiflow.Tools;
using Aiflow.Tools.Sessions;
using static Aiflow.View.ViewNodes;

namespace Aiflow.View;

/// <summary>The sessions of a task in the panel state: by board step, the current one, the reviewer ones and why each was woken.</summary>
internal static class BoardSessions
{
    /// <summary>
    /// The state of a task when its session was woken → why it was woken; records of versions before 0.2.210 have no
    /// <c>why</c>.
    /// </summary>
    public static IReadOnlyDictionary<string, string> WhyByState { get; } = new Dictionary<string, string>
    {
        ["in_review"] = "review_fix",
        ["ready"] = "review",
        ["plan_check"] = "plan_check",
        ["plan_review"] = "plan_comments",
    };

    /// <summary>
    /// The reviewer session the "Reviewer" link opens: <c>{session, dir, hosted_sid}</c> (<c>hosted_sid</c>: its holder
    /// session, null for a run of the old <c>opencode run</c>). While a review runs, the current one (from
    /// <c>phase.json</c>): a run gets into <c>reviewer.json</c> only when it ends.
    /// </summary>
    public static JsonObject? ReviewerSession(Store store, string tid)
    {
        var ph = Phase(store, tid);
        if ((JsonRead.Truthy(ph["session"]) || JsonRead.Truthy(ph["hosted_sid"])) && ProcessInfo.OwnerAlive(ph) != 0)
        {
            var wt = Path.Combine(store.Root, ".claude", "worktrees", tid); // the reviewer works in the task's worktree
            return new JsonObject
            {
                ["session"] = C(ph["session"]),
                ["dir"] = Directory.Exists(wt) ? wt : store.Root,
                ["hosted_sid"] = C(ph["hosted_sid"]),
            };
        }

        var run = Usage.ReviewerRuns(store, tid).LastOrDefault(r => JsonRead.Truthy(r["session"]) || JsonRead.Truthy(r["hosted_sid"]));
        return run is null
            ? null
            : new JsonObject { ["session"] = C(run["session"]), ["dir"] = C(run["dir"]), ["hosted_sid"] = C(run["hosted_sid"]) };
    }

    /// <summary>Why the queue woke a session (<c>why</c> of the session record), for the session list.</summary>
    public static Dictionary<string, string> WakeReasons() => new()
    {
        ["review"] = Lang.L("ревью", "review"),
        ["review_fix"] = Lang.L("правки по ревью", "review fixes"),
        ["ci"] = Lang.L("чинит CI", "CI fix"),
        ["conflict"] = Lang.L("конфликт с базовой веткой", "merge conflict"),
        ["plan_check"] = Lang.L("ответ на ревью плана", "answers the plan review"),
        ["plan_comments"] = Lang.L("правки плана по комментариям", "plan comments"),
        ["amend"] = Lang.L("дополнение", "amendment"),
        ["resume"] = Lang.L("возобновление", "resumed"),
        ["nudge"] = Lang.L("напоминание об отчёте", "report reminder"),
        ["report"] = Lang.L("отчёт не принят", "report rejected"),
        ["paths"] = Lang.L("разрешены пути", "paths allowed"),
    };

    /// <summary>The label of a session in the list: why it was woken. The first session of a role has none.</summary>
    public static string? SessionPurpose(JsonObject t, int n, JsonObject e)
    {
        var why = WakeWhy(t, n, e);
        return why is not null && WakeReasons().TryGetValue(why, out var text) ? text : null;
    }

    // why a session was woken: its "why", else (not the first of its role) by the state it was woken in
    private static string? WakeWhy(JsonObject t, int n, JsonObject e)
    {
        var why = JsonRead.Truthy(e["why"]) ? JsonRead.Str(e["why"]) : null;
        if (why is null && n > 1)
        {
            why = WhyByState.GetValueOrDefault(WakeState(t, Text(e["started_at"])) ?? string.Empty);
        }

        return why;
    }

    // the state of the task when a session started: the last transition up to 5 s after the start (the transition is
    // written after the wake); null without a start time or a transition before it
    private static string? WakeState(JsonObject t, string? startedAt)
    {
        var at = Time.ParseIso(startedAt);
        string? state = null;
        foreach (var h in Items(t["history"]).OfType<JsonObject>())
        {
            var ha = Time.ParseIso(Text(h["at"]));
            if (at is not null && ha is not null && ha <= at.Value.AddSeconds(5) && JsonRead.Truthy(h["to"]))
            {
                state = JsonRead.Str(h["to"]);
            }
        }

        return state;
    }

    private static readonly (string Ru, string En)[] StationNames =
    [
        ("В очереди", "Queued"), ("План", "Plan"), ("Обсуждение", "Discussion"), ("Реализация", "Implementation"),
        ("Ждёт ревью", "Awaiting review"), ("Ревью", "Review"), ("Мерж", "Merge"), ("Готово", "Done"),
    ];

    private static string StationName(int i) =>
        i >= 0 && i < StationNames.Length ? Lang.L(StationNames[i].Ru, StationNames[i].En) : i.ToString(CultureInfo.InvariantCulture);

    // one session of the task on the board: a Claude session or one opencode reviewer item (a code-review round or the
    // plan reviews of one opencode session)
    private sealed class StepItem
    {
        public required string Key { get; init; }

        public required string Kind { get; init; }

        public required string Sid { get; init; }

        public required string Role { get; init; }

        public int Step { get; set; }

        public long? Round { get; set; }

        public string? Half { get; set; }

        public string? StartedAt { get; set; }

        public string State { get; set; } = "ended";

        public string? Purpose { get; init; }

        public string? Why { get; init; }

        // the Claude session this one continues (a wake resumed it as a new session)
        public string? Continues { get; init; }

        // a session in the holder: the console of the panel shows it as a chat
        public bool Chat { get; init; }

        // the holder session of a reviewer item, whose Sid is the CLI's own id
        public string? Hosted { get; set; }

        // the CLI of a task session; that of a reviewer item comes from its holder session
        public string? Tool { get; init; }

        // the model it was started with
        public string? Model { get; set; }

        // the effort it was started with; the runs of a reviewer do not tell it
        public string? Effort { get; init; }

        public DateTimeOffset? At => Time.ParseIso(StartedAt);
    }

    /// <summary>
    /// Every session of the task by board step, for the console icons on the step bricks, the halves of the review
    /// rounds and the session strip of the console tab. <c>items</c>: the sessions in the order of
    /// start, <c>{key, kind, sid, role, step, round, half, label, started_at, state, tool, model, effort}</c>; <c>rounds</c>: per review round
    /// <c>{n, review, fix, approved}</c>, a half <c>{key, state}</c> with the brick state <c>run|wait|fail|done</c>.
    /// The step of a session is the board step of the state it started in; a worker session woken for review fixes
    /// after the reviewer run of round N is the "fixes" half of round N. <paramref name="reviews"/>: <c>review.json</c> by
    /// task id (default: read from <paramref name="store"/>).
    /// </summary>
    public static JsonObject SessionSteps(Store store, JsonObject t, JsonObject? sessions, Func<string, JsonNode?>? reviews = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        reviews ??= store.Review;
        var station = TaskStates.Station;
        var tid = JsonRead.Str(t["id"]);
        var all = new List<StepItem>();
        var byId = new Dictionary<string, StepItem>(StringComparer.Ordinal);
        var self = JsonRead.AsString(t["route"]) == "self";
        foreach (var role in TaskStates.SessionRoles)
        {
            var n = 0;
            foreach (var x in Items(Obj(t["sessions"])?[role]))
            {
                n++;
                if (x is not JsonObject e || !JsonRead.Truthy(e["id"]))
                {
                    continue;
                }

                var sid = JsonRead.Str(e["id"]);
                if (byId.TryGetValue(sid, out var shared))
                {
                    // a self-executed task copies the planner entry into the workers: one session, on the work step
                    if (role == "worker")
                    {
                        shared.Step = station["in_progress"];
                    }

                    continue;
                }

                var started = Text(e["started_at"]);
                var woken = WakeState(t, started);
                var step = woken is not null && station.TryGetValue(woken, out var s) ? s : -1;
                if (role == DesignStage.Role)
                {
                    step = station[DesignStage.State]; // also when an amendment woke it at another state
                }
                else if (role == "planner")
                {
                    step = step < station["planning"] ? station["planning"] : step;
                    if (self && step == station["planning"])
                    {
                        step = station["in_progress"]; // the planner does the task itself: the step is the work
                    }
                }
                else if (step < station["in_progress"])
                {
                    step = station["in_progress"];
                }

                var item = new StepItem
                {
                    Key = sid,
                    Kind = "claude",
                    Sid = sid,
                    Role = role,
                    Step = step,
                    StartedAt = started,
                    State = LiveState(sessions, sid),
                    Purpose = SessionPurpose(t, n, e),
                    Why = WakeWhy(t, n, e),
                    Continues = Text(e["continues"]),
                    Chat = HostedSessions.Chat(sid),
                    Tool = SessionClis.EntryTool(e),
                    Model = Text(e["model"]),
                    Effort = Text(e["effort"]),
                };
                byId[sid] = item;
                all.Add(item);
            }
        }

        // the opencode reviewer: plan reviews by session, code reviews one item per round (the latest run of the round)
        var plans = new OrderedDictionary<string, StepItem>(StringComparer.Ordinal);
        var rounds = new SortedDictionary<long, StepItem>();
        StepItem PlanItem(string sid, string? at) => new()
        {
            Key = sid + "#plan",
            Kind = "reviewer",
            Sid = sid,
            Role = "reviewer",
            Step = station["plan_check"],
            StartedAt = at,
            Purpose = Lang.L("ревью плана", "plan review"),
        };
        StepItem RoundItem(string sid, long round, string? at) => new()
        {
            Key = $"{sid}#r{round}",
            Kind = "reviewer",
            Sid = sid,
            Role = "reviewer",
            Step = station["in_review"],
            Round = round,
            Half = "review",
            StartedAt = at,
        };
        foreach (var run in Usage.ReviewerRuns(store, tid))
        {
            if (!JsonRead.Truthy(run["session"]))
            {
                continue;
            }

            var sid = JsonRead.Str(run["session"]);
            var hosted = Text(run["hosted_sid"]);
            if (JsonRead.AsString(run["kind"]) == "plan")
            {
                if (!plans.TryGetValue(sid, out var plan))
                {
                    plans[sid] = plan = PlanItem(sid, Text(run["at"]));
                }

                plan.Hosted = hosted ?? plan.Hosted;
                plan.Model = Text(run["model"]) ?? plan.Model;
                continue;
            }

            if ((JsonRead.Int(run["round"]) ?? 0) is var r && r >= 1)
            {
                rounds[r] = RoundItem(sid, r, Text(run["at"]));
                rounds[r].Hosted = hosted;
                rounds[r].Model = Text(run["model"]);
            }
        }

        var ph = Phase(store, tid);
        if (JsonRead.Truthy(ph["session"]) && ProcessInfo.OwnerAlive(ph) != 0)
        {
            // the running reviewer: in reviewer.json only when its run ends
            var sid = JsonRead.Str(ph["session"]);
            var at = Text(JsonRead.Or(ph["since"], ph["at"]));
            var working = JsonRead.AsString(ph["phase"]) is "reviewer" or "plan_reviewer";
            StepItem? live = null;
            if (JsonRead.AsString(ph["kind"]) == "plan" || JsonRead.AsString(ph["phase"]) == "plan_reviewer")
            {
                if (!plans.TryGetValue(sid, out live))
                {
                    plans[sid] = live = PlanItem(sid, at);
                }
            }
            else if (JsonRead.Int(ph["round"]) is { } r && r >= 1)
            {
                if (!rounds.TryGetValue(r, out live) || live.Sid != sid)
                {
                    rounds[r] = live = RoundItem(sid, r, at);
                }
            }

            if (live is not null)
            {
                live.Hosted = Text(ph["hosted_sid"]) ?? live.Hosted;
                if (working)
                {
                    live.State = "working";
                }
            }
        }

        all.AddRange(plans.Values);
        all.AddRange(rounds.Values);

        // a worker woken for review fixes after the reviewer run of round N: the "fixes" half of round N
        var fixes = new Dictionary<long, StepItem>();
        foreach (var item in all.Where(i => i.Kind == "claude" && i.Why == "review_fix").OrderBy(i => i.At ?? DateTimeOffset.MaxValue))
        {
            var at = item.At;
            var round = at is null ? null : rounds.Values.LastOrDefault(r => r.At is { } ra && ra <= at)?.Round;
            if (round is { } n)
            {
                item.Round = n;
                item.Half = "fix";
                item.Step = station["in_review"];
                fixes[n] = item;
            }
        }

        var ordered = all.OrderBy(i => i.At ?? DateTimeOffset.MaxValue).ToList();
        if (State(t) is "needs_human" or "failed" && ordered.LastOrDefault() is { State: "ended" or "idle" } stopped)
        {
            stopped.State = "failed"; // the task stopped while this session was the latest
        }

        var terminal = IsIn(t["state"], TaskStates.Terminal);
        var perStep = new Dictionary<int, int>();
        var items = new JsonArray();
        foreach (var i in ordered)
        {
            string label;
            if (i.Half is not null)
            {
                label = i.Half == "review"
                    ? Lang.L($"р{i.Round} · ревью", $"r{i.Round} · review")
                    : Lang.L($"р{i.Round} · правки", $"r{i.Round} · fixes");
            }
            else
            {
                // the designer shares the step with the planner, and its sessions are counted apart
                var design = i.Role == DesignStage.Role;
                var place = design ? -1 : i.Step;
                var k = perStep[place] = perStep.GetValueOrDefault(place) + 1;
                label = design ? Lang.L("Дизайн", "Design") : StationName(i.Step);
                // a second session of a step, a plan review and a worker woken during the review (CI, conflict) say why
                if (i.Purpose is not null && (k > 1 || i.Kind == "reviewer" || i.Step == station["in_review"]))
                {
                    label += " · " + i.Purpose;
                }
                else if (k > 1)
                {
                    label += " " + k.ToString(CultureInfo.InvariantCulture);
                }
            }

            // a reviewer chat goes by its holder session: the panel matches its tab to the item by this id
            var hostedChat = HostedSessions.Chat(i.Hosted);
            // a reviewer run without a holder session is one of the old `opencode run`
            var tool = i.Tool ?? HostedSessions.ToolOf(i.Hosted) ?? CliCatalog.Opencode;
            // the user can change the model and the effort of a holder session: its record has the present ones. Not read
            // for a finished task: its kept row does not see a change of the record
            var record = terminal ? null : HostedSessions.Read(i.Hosted ?? i.Sid);
            var model = record is null ? i.Model : Text(record["model"]);
            var effort = record is null ? i.Effort : Text(record["effort"]);
            var row = new JsonObject
            {
                ["key"] = i.Key,
                ["kind"] = i.Kind,
                ["sid"] = hostedChat ? i.Hosted : i.Sid,
                ["role"] = i.Role,
                ["step"] = i.Step,
                ["round"] = i.Round,
                ["half"] = i.Half,
                ["label"] = label,
                ["started_at"] = i.StartedAt,
                ["state"] = i.State,
                ["tool"] = tool,
                // without the provider of opencode; a reviewer run on the default model has the CLI in place of the model
                ["model"] = string.IsNullOrEmpty(model) || model == tool ? null : model.Split('/')[^1],
                ["effort"] = string.IsNullOrEmpty(effort) ? null : effort,
            };
            if (i.Continues is not null)
            {
                row["continues"] = i.Continues; // the panel opens the continuation of a stopped session by this
            }

            if (i.Chat || hostedChat)
            {
                row["chat"] = true; // the panel opens it as a chat, an ended one too (nothing is started)
            }

            items.Add(row);
        }

        var review = Obj(reviews(tid)) ?? [];
        var last = rounds.Count > 0 ? rounds.Keys.Max() : 0;
        var roundRows = new JsonArray();
        foreach (var (n, r) in rounds)
        {
            var approved = n == last && JsonRead.AsString(review["status"]) == "approved";
            roundRows.Add(new JsonObject
            {
                ["n"] = n,
                ["review"] = Half(r),
                ["fix"] = !approved && fixes.TryGetValue(n, out var f) ? Half(f) : null,
                ["approved"] = approved,
            });
        }

        return new JsonObject { ["items"] = items, ["rounds"] = roundRows };
    }

    private static JsonObject Half(StepItem i) => new()
    {
        ["key"] = i.Key,
        ["state"] = i.State switch
        {
            "working" => "run",
            "waiting" => "wait",
            "failed" => "fail",
            "idle" => "idle",
            _ => "done",
        },
    };

    // the state of a task session for the panel: working, waiting (a question, blocked), idle (it finished its turn and
    // takes the next one) or ended (gone, stopped). The list of the sessions keeps a session after its turn ends, so
    // being listed is not being at work.
    private static string LiveState(JsonObject? sessions, string sid)
    {
        var live = Obj(sessions?[sid]);
        var state = JsonRead.AsString(live?["state"]);
        return live is null ? "ended"
            : state == "working" ? "working"
            : JsonRead.Truthy(live["waitingFor"]) || state == "blocked" ? "waiting"
            : state == "done" ? "idle" : "ended";
    }

    /// <summary>
    /// Who works on the task now, the caption by the task id: the running opencode reviewer, else the role of the
    /// current session (<paramref name="cur"/>, <c>{role, id}</c>) while it works or waits. Null for a finished
    /// task, without a session, and when the current session is neither working nor waiting.
    /// </summary>
    public static JsonObject? SessionNow(Store store, JsonObject t, JsonObject cur, JsonObject? sessions)
    {
        if (IsIn(t["state"], TaskStates.Terminal))
        {
            return null;
        }

        var ph = Phase(store, JsonRead.Str(t["id"]));
        // the reviewer phase is live before opencode reports its session id: the phase and its owner are enough
        if (JsonRead.AsString(ph["phase"]) is "reviewer" or "plan_reviewer" && ProcessInfo.OwnerAlive(ph) != 0)
        {
            return new JsonObject { ["role"] = "reviewer", ["label"] = Lang.L("ревьюер opencode", "opencode reviewer") };
        }

        var role = JsonRead.AsString(cur["role"]);
        if (role is null || !JsonRead.Truthy(cur["id"]))
        {
            return null;
        }

        if (LiveState(sessions, JsonRead.Str(cur["id"])) is "ended" or "idle")
        {
            return null;
        }

        return new JsonObject
        {
            ["role"] = role,
            ["label"] = CliCatalog.RoleName(role),
        };
    }

    /// <summary>
    /// The reviewer sessions in the task's session list. One session runs several rounds, so runs are gathered by
    /// session (the CLI's own id, else the holder session); the running one (<c>phase.json</c>) is not in
    /// <c>reviewer.json</c> yet. <c>hosted_sid</c>: the holder session, null for a run of the old <c>opencode run</c>.
    /// </summary>
    public static List<JsonObject> ReviewerSessions(Store store, string tid)
    {
        static string? Key(JsonNode? session, JsonNode? hosted) =>
            JsonRead.Truthy(session) ? JsonRead.Str(session) : JsonRead.Truthy(hosted) ? JsonRead.Str(hosted) : null;

        var output = new OrderedDictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var run in Usage.ReviewerRuns(store, tid))
        {
            if (Key(run["session"], run["hosted_sid"]) is not { } sid)
            {
                continue;
            }

            if (!output.TryGetValue(sid, out var s))
            {
                var model = (Text(run["model"]) ?? string.Empty).Split('/')[^1];
                s = new JsonObject
                {
                    ["role"] = "reviewer",
                    ["id"] = sid,
                    ["started_at"] = C(run["at"]),
                    ["model"] = model.Length > 0 ? model : null,
                    ["purpose"] = PlanOrCode(run["kind"]),
                    ["rounds"] = 0,
                    ["hosted_sid"] = C(run["hosted_sid"]),
                };
                output[sid] = s;
            }

            s["rounds"] = (JsonRead.Int(s["rounds"]) ?? 0) + 1;
        }

        var ph = Phase(store, tid);
        if (Key(ph["session"], ph["hosted_sid"]) is { } current && ProcessInfo.OwnerAlive(ph) != 0)
        {
            if (!output.TryGetValue(current, out var s))
            {
                s = new JsonObject
                {
                    ["role"] = "reviewer",
                    ["id"] = current,
                    ["started_at"] = C(ph["at"]),
                    ["model"] = null,
                    ["rounds"] = 0,
                    ["purpose"] = PlanOrCode(ph["kind"]),
                    ["hosted_sid"] = C(ph["hosted_sid"]),
                };
                output[current] = s;
            }

            s["state"] = "working";
        }

        var n = 0;
        foreach (var (_, s) in output)
        {
            s["n"] = ++n;
        }

        return [.. output.Values];
    }

    private static string PlanOrCode(JsonNode? kind) =>
        JsonRead.AsString(kind) == "plan" ? Lang.L("план", "plan") : Lang.L("код", "code");
}
