using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Aiflow.Core;

/// <summary>A stretch of time a task spent on one board step.</summary>
public readonly record struct StepSpan(DateTimeOffset Start, DateTimeOffset End, int Station, bool Human);

/// <summary>Task states, kinds, board steps and queue pauses.</summary>
public static partial class TaskStates
{
    /// <summary>The main path of a task.</summary>
    public static readonly IReadOnlyList<string> Stages =
        ["new", "planning", "plan_review", "in_progress", "ready", "in_review", "merged", "done"];

    /// <summary>The board step of each state; done is the last step, where every finished task stands.</summary>
    public static readonly IReadOnlyDictionary<string, int> Station = new Dictionary<string, int>
    {
        ["new"] = 0,
        ["planning"] = 1,
        ["designing"] = 1,
        ["plan_check"] = 1,
        ["discussing"] = 1,
        ["answered"] = 1,
        ["goal_working"] = 1,
        ["goal_waiting"] = 3,
        ["plan_review"] = 2,
        ["approved"] = 2,
        ["in_progress"] = 3,
        ["ready"] = 4,
        ["in_review"] = 5,
        ["merged"] = 6,
        ["done"] = 7,
    };

    /// <summary>How many last transitions a task keeps.</summary>
    public const int HistoryKeep = 60;

    /// <summary>The states beside the main path.</summary>
    public static readonly IReadOnlyList<string> SideStates = ["needs_human", "cancelled", "designing", "discussing", "answered", "approved"];

    /// <summary>The roles that have sessions in a task, in the order of the work.</summary>
    public static readonly IReadOnlyList<string> SessionRoles = ["planner", DesignStage.Role, "worker"];

    /// <summary>A talk in the planner session; a PR only by agreement.</summary>
    public static readonly IReadOnlyList<string> TalkKinds = ["discuss", "ask"];

    /// <summary>The states of a goal at work.</summary>
    public static readonly IReadOnlySet<string> GoalStates = new HashSet<string> { "goal_working", "goal_waiting" };

    /// <summary>The kinds of a task.</summary>
    public static readonly IReadOnlyList<string> Kinds = ["task", "discuss", "ask", "session", "goal"];

    /// <summary>The planner or the worker works on the task.</summary>
    public static readonly IReadOnlySet<string> Implementing = new HashSet<string> { "planning", "in_progress" };

    /// <summary>The task is over: finished or cancelled.</summary>
    public static readonly IReadOnlySet<string> Terminal = new HashSet<string> { "merged", "done", "cancelled" };

    /// <summary>The task is done, the tasks after it may start.</summary>
    public static readonly IReadOnlySet<string> Finished = new HashSet<string> { "merged", "done" };

    /// <summary>
    /// The task is in review or finished: its code can be read, so the planners of the tasks after it may start (the
    /// planning gate). Their work still waits for <see cref="Finished"/>.
    /// </summary>
    public static readonly IReadOnlySet<string> ReviewedOrFinished =
        new HashSet<string> { "ready", "in_review", "merged", "done" };

    /// <summary>The complexities of a task.</summary>
    public static readonly IReadOnlyList<string> Complexities = ["trivial", "simple", "complex"];

    /// <summary>The states from the start of the worker to the merge.</summary>
    public static readonly IReadOnlySet<string> WorkerStages = new HashSet<string> { "in_progress", "ready", "in_review" };

    /// <summary>Pause reasons a person lifts with <c>aiflow resume</c>.</summary>
    public static readonly IReadOnlyList<string> ManualPauses = ["manual", "rate_limit", "trust"];

    /// <summary>Reasons that hold only review and merge.</summary>
    public static readonly IReadOnlyList<string> ReviewPauses = ["integration_red", "runners_offline", "github_outage"];

    /// <summary>What lifts a pause that <c>aiflow resume</c> does not lift.</summary>
    public static readonly LDict<string> PauseLifts = new()
    {
        { "integration_red", "ревью и мерж продолжатся сами, когда сборка базовой ветки позеленеет",
            "review and merge resume on their own when the base branch build turns green" },
        { "runners_offline", "ревью и мерж продолжатся сами, когда хоть один раннер CI будет онлайн: поднимите раннеры",
            "review and merge resume on their own when a CI runner is online: bring the runners back" },
        { "github_outage", "ревью и мерж продолжатся сами, когда GitHub устранит сбой (githubstatus.com)",
            "review and merge resume on their own when GitHub ends the outage (githubstatus.com)" },
        { "base_missing", "пауза снимется сама, когда базовая ветка появится на origin: создайте её или поправьте "
            + "base_branch в .aiflow/config.json",
            "the pause lifts on its own when the base branch appears on origin: create it or fix "
            + "base_branch in .aiflow/config.json" },
    };

    /// <summary>The names of those pauses for a person.</summary>
    public static readonly LDict<string> PauseNames = new()
    {
        { "integration_red", "базовая ветка красная", "base branch is red" },
        { "runners_offline", "все раннеры CI офлайн", "all CI runners are offline" },
        { "github_outage", "сбой GitHub Actions", "GitHub Actions outage" },
        { "base_missing", "нет базовой ветки", "no base branch" },
    };

    /// <summary>The name of each state for a person.</summary>
    public static readonly LDict<string> StageLabel = new()
    {
        { "new", "в очереди", "queued" },
        { "discussing", "обсуждение идеи", "discussing the idea" },
        { "goal_working", "цель: решает, что дальше", "goal: deciding what is next" },
        { "goal_waiting", "цель: идёт круг задач", "goal: a round of tasks runs" },
        { "answered", "ответ дан", "answered" },
        { "designing", "дизайн интерфейса", "interface design" },
        { "planning", "планирование", "planning" },
        { "plan_check", "ревью плана", "plan review" },
        { "plan_review", "обсуждение плана", "discussing the plan" },
        { "approved", "ждёт исполнителя", "waiting for a worker" },
        { "in_progress", "реализация", "in progress" },
        { "ready", "ждёт ревью", "waiting for review" },
        { "in_review", "ревью", "in review" },
        { "merged", "смержено", "merged" },
        { "done", "выполнено", "done" },
        { "needs_human", "нужен человек", "needs you" },
        { "cancelled", "снята", "cancelled" },
    };

    /// <summary>The id of a new task: Latin letters, digits and hyphens, up to 48 characters.</summary>
    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,47}\z")]
    public static partial Regex TaskIdRegex();

    /// <summary>
    /// The id names one folder of <c>.aiflow</c>: one path segment, on every system. Wider than <see cref="TaskIdRegex"/>:
    /// the folders of older tasks stay readable.
    /// </summary>
    public static bool IsTaskFolder(string? id) =>
        !string.IsNullOrEmpty(id) && id is not ("." or "..") && !id.Any(c => c is '/' or '\\' or ':' || char.IsControl(c));

    /// <summary>
    /// What to do with a red base branch: <c>ask</c>, <c>auto</c> or <c>off</c>. An unknown value is <c>ask</c>: asking
    /// is safer.
    /// </summary>
    public static string BaseFixMode(JsonObject? cfg)
    {
        var v = JsonRead.Str(JsonRead.Or(cfg?["base_fix"], JsonValue.Create("off"))).ToLowerInvariant();
        return v is "auto" or "off" ? v : "ask";
    }

    /// <summary>Reasons that stop the whole queue.</summary>
    public static List<string> QueuePauses(JsonObject? pauses) =>
        TextTools.Sorted(Keys(pauses).Where(r => !ReviewPauses.Contains(r)));

    /// <summary>Reasons that "resume" does not lift.</summary>
    public static List<string> KeptPauses(JsonObject? pauses) =>
        TextTools.Sorted(Keys(pauses).Where(r => !ManualPauses.Contains(r)));

    /// <summary>
    /// Why review and merge of this task wait. A red base branch does not hold the task that fixes it
    /// (<c>base_fix</c>).
    /// </summary>
    public static List<string> BlockingPauses(JsonObject? pauses, JsonObject? task = null)
    {
        var reasons = TextTools.Sorted(Keys(pauses));
        if (task is not null && JsonRead.Truthy(task["base_fix"]))
        {
            reasons.Remove("integration_red");
        }

        return reasons;
    }

    /// <summary>Why the queue still stands and what to do, in one line.</summary>
    public static string KeptPauseText(IEnumerable<string> reasons)
    {
        var lifts = Lang.L("пауза снимется сама", "the pause lifts on its own");
        return string.Join("; ", reasons.Select(r =>
            (PauseNames.TryGetValue(r, out var name) ? name : r) + " — "
            + (PauseLifts.TryGetValue(r, out var lift) ? lift : lifts)));
    }

    /// <summary>
    /// The board steps the task went through. Kept in the task (<c>stations</c>); a task of an earlier version counts
    /// them by its history, and when its start was cut off, every step up to the farthest one.
    /// </summary>
    public static SortedSet<int> VisitedStations(JsonObject t)
    {
        if (t["stations"] is JsonArray stations)
        {
            var kept = new SortedSet<int> { 0 };
            foreach (var s in stations)
            {
                kept.Add((int)(JsonRead.Int(s) ?? throw new FormatException($"stations: {JsonRead.Str(s)}")));
            }

            return kept;
        }

        var history = t["history"] as JsonArray ?? [];
        var visited = new SortedSet<int> { 0 };
        foreach (var h in history.OfType<JsonObject>())
        {
            foreach (var key in new[] { "from", "to" })
            {
                if (JsonRead.AsString(h[key]) is { } state && Station.TryGetValue(state, out var station) && state != "done")
                {
                    visited.Add(station);
                }
            }
        }

        if (history.Count >= HistoryKeep)
        {
            for (var i = 0; i <= visited.Max; i++)
            {
                visited.Add(i);
            }
        }

        return visited;
    }

    /// <summary>
    /// The stretches of the task's time by board step, from the history of transitions. "Needs a person" belongs to the
    /// step where the task stopped. An unfinished stretch lasts until now.
    /// </summary>
    public static List<StepSpan> StepSpans(JsonObject t, TimeProvider? clock = null)
    {
        var hist = (t["history"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Select(h => (Entry: h, At: Time.ParseIso(HistoryAt(h))))
            .Where(h => h.At is not null)
            .OrderBy(h => h.At!.Value)
            .ToList();
        var output = new List<StepSpan>();
        string? state = null;
        var human = false;
        for (var i = 0; i < hist.Count; i++)
        {
            var h = hist[i].Entry;
            if (JsonRead.Truthy(h["to"]))
            {
                var to = JsonRead.AsString(h["to"]);
                human = to == "needs_human";
                state = human ? JsonRead.AsString(h["from"]) : to;
            }
            else if (JsonRead.AsString(h["event"]) == "created")
            {
                state = "new";
                human = false;
            }

            var start = hist[i].At!.Value;
            var end = i + 1 < hist.Count ? hist[i + 1].At : null;
            if (state is null || !Station.TryGetValue(state, out var station) || Terminal.Contains(state))
            {
                continue;
            }

            output.Add(new StepSpan(start, end ?? Time.Now(clock), station, human));
        }

        return output;
    }

    /// <summary>Time → the board step the task stood on then (a number as a string), or null.</summary>
    public static Func<string?, string?> StepFinder(JsonObject t, TimeProvider? clock = null)
    {
        var spans = StepSpans(t, clock);
        return at =>
        {
            var when = Time.ParseIso(at);
            if (when is null)
            {
                return null;
            }

            foreach (var s in spans)
            {
                if (s.Start <= when && when < s.End)
                {
                    return s.Station.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
            }

            return null;
        };
    }

    /// <summary>The worker works with the user in its session and waits for them.</summary>
    public static bool IsInteractive(JsonObject t) => JsonRead.Truthy(t["interactive"]) || JsonRead.AsString(t["kind"]) == "session";

    /// <summary>The task waits for a person and holds no concurrency slot.</summary>
    public static bool HoldsNoSlot(JsonObject t) =>
        JsonRead.AsString(t["kind"]) == "session"
        || JsonRead.AsString(t["state"]) == "designing"
        || (JsonRead.Truthy(t["interactive"]) && JsonRead.AsString(t["state"]) is "approved" or "in_progress")
        // a planner that asked the user in the card of its chat: the answer can take hours
        || (JsonRead.AsString(t["state"]) == "planning" && JsonRead.Truthy((t["waits"] as JsonObject)?["ask"]));

    /// <summary>
    /// The subscription whose permission the next step of the task waits for (<c>limit_hold</c>, written by the queue);
    /// null: it waits for none.
    /// </summary>
    public static string? HeldBy(JsonObject t) =>
        t[TaskKeys.LimitHold] is JsonObject hold && !Terminal.Contains(JsonRead.AsString(t["state"]) ?? string.Empty)
            ? JsonRead.AsString(hold["provider"]) : null;

    /// <summary>A task without a plan, the worker does it at once.</summary>
    public static bool IsDirect(JsonObject t) => JsonRead.Truthy(t["direct"]) || JsonRead.AsString(t["complexity"]) == "trivial";

    private static string? HistoryAt(JsonObject h) => JsonRead.Truthy(h["at"]) ? JsonRead.Str(h["at"]) : null;

    private static IEnumerable<string> Keys(JsonObject? o) => o is null ? [] : o.Select(p => p.Key);
}
