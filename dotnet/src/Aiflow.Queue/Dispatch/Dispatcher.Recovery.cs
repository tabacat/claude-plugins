using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;
using P = Aiflow.Queue.Prompts.Prompts;

namespace Aiflow.Queue.Dispatch;

/// <summary>
/// The stops of a goal and of its tasks, without a person: the queue retries a transient failure and allows protected
/// paths, the goal session decides the rest. While aiflow handles a stop, the task has <c>goal_stop</c>.
/// </summary>
public partial class Dispatcher
{
    /// <summary>The automatic retries of a task, by the queue and by the goal session together.</summary>
    public const int GoalRetryMax = 2;

    /// <summary>How many minutes after a transient failure the queue retries the task.</summary>
    public const double GoalRetryWait = 2;

    // a failure that often passes by itself: the first retry needs no decision
    private static readonly HashSet<string> TransientStops = ["tool", "session", "silent", "stall"];

    // a person said stop: only a person says go on
    private static readonly HashSet<string> PersonStops = ["label", "changes_requested"];

    private JsonObject? GoalOf(JsonObject t) =>
        JsonRead.AsString(t["goal"]) is { Length: > 0 } id ? ById.GetValueOrDefault(id) : null;

    // the goal looks after its tasks: it works, or the queue is about to retry it
    private static bool LooksAfter(JsonObject? goal) =>
        Goals.IsActive(goal) || (goal is not null && JsonRead.AsString(goal["state"]) == "needs_human"
            && !JsonRead.Truthy(goal["hold"]) && (StopOf(goal) is not null || JsonRead.Truthy(goal["retry_requested"])));

    private static JsonObject? StopOf(JsonObject t) => JsonRead.Or(t["goal_stop"], null) as JsonObject;

    private static bool StoppedBy(JsonObject t, string by) =>
        JsonRead.AsString(t["state"]) == "needs_human" && !JsonRead.Truthy(t["hold"]) && !JsonRead.Truthy(t["retry_requested"])
        && JsonRead.AsString(StopOf(t)?["by"]) == by;

    // the code of the last stop; a permission given while the task waits is an entry without a move
    private static string StopCode(JsonObject t) =>
        JsonRead.AsString((JsonRead.Or(t["history"], null) as JsonArray ?? []).OfType<JsonObject>()
            .LastOrDefault(IsStop)?["code"]) ?? "other";

    private static bool IsStop(JsonObject h) =>
        JsonRead.AsString(h["to"]) == "needs_human" && JsonRead.AsString(h["from"]) != "needs_human";

    private JsonObject NewStop(string code, string by) => new() { ["at"] = Iso(), ["code"] = code, ["by"] = by };

    /// <summary>
    /// The task has just stopped. True: aiflow handles the stop and the user is not called: a path is allowed, the queue
    /// retries later, or the goal session decides.
    /// </summary>
    private bool TakeStop(JsonObject t, string code, string text)
    {
        t.Remove("goal_stop");
        var id = JsonRead.Str(t["id"]);
        var isGoal = JsonRead.AsString(t["kind"]) == "goal";
        var retries = Count(t, "goal_retries");
        if (isGoal ? !TransientStops.Contains(code) : !LooksAfter(GoalOf(t)) || PersonStops.Contains(code))
        {
            return false;
        }

        string ru, en;
        if (code == "paths" && GrantAsked(t) is { Added.Count: > 0, Refused.Count: 0 })
        {
            t["goal_stop"] = NewStop(code, "queue");
            t["retry_requested"] = true;
            (ru, en) = ("Путь разрешён, задача продолжает", "The path is allowed, the task goes on");
        }
        else if (retries >= GoalRetryMax)
        {
            return false;
        }
        else if (isGoal || (retries == 0 && TransientStops.Contains(code)))
        {
            t["goal_stop"] = NewStop(code, "queue");
            (ru, en) = ($"Повторю сам через {GoalRetryWait:0} мин", $"I retry it in {GoalRetryWait:0} min");
        }
        else
        {
            t["goal_stop"] = NewStop(code, "goal");
            (ru, en) = ("Что делать, решит сессия цели", "The goal session decides what to do");
        }

        Emit(t, "goal_stop", Lang.L($"{id}: остановка — {text}. {ru}", $"{id}: stopped — {text}. {en}"), key: $"goal_stop:{Iso()}:{retries}");
        return true;
    }

    /// <summary>The step of a stopped task that aiflow handles: the retry when its time came; to the user when the goal is over.</summary>
    private void WatchStop(JsonObject t)
    {
        if (StopOf(t) is not { } stop || JsonRead.Truthy(t["retry_requested"]))
        {
            return;
        }

        if (JsonRead.AsString(t["kind"]) != "goal" && !LooksAfter(GoalOf(t)))
        {
            LeaveToUser(t); // the goal was cancelled, paused or ended: nobody else decides
        }
        else if (JsonRead.AsString(stop["by"]) == "queue" && AgeMinutes(stop["at"]) >= GoalRetryWait)
        {
            t["goal_retries"] = Count(t, "goal_retries") + 1;
            t["retry_requested"] = true;
        }
    }

    /// <summary>aiflow does not handle the stop any more: the user is called now. <paramref name="note"/>: why, by the goal session.</summary>
    private void LeaveToUser(JsonObject t, string note = "")
    {
        if (StopOf(t) is null)
        {
            return; // the user has been called already
        }

        t.Remove("goal_stop");
        if (JsonRead.AsString(t["state"]) == "needs_human")
        {
            CallHuman(t, note);
        }

        Store.SaveTask(t);
    }

    /// <summary>A person sends the task on: the automatic retries start over.</summary>
    private static void RetryByPerson(JsonObject t)
    {
        t.Remove("goal_stop");
        t.Remove("goal_retries");
        t["retry_requested"] = true;
    }

    /// <summary>aiflow allows a task of a goal the protected paths that it asks for, except those that only a person allows.</summary>
    private PathGrant GrantAsked(JsonObject t) => ProtectedPaths.ApplyGoalPaths(Store, t,
        ProtectedPaths.WantedPaths(t, Store.Review(JsonRead.Str(t["id"])) as JsonObject, Cfg), Cfg, _clock);

    /// <summary>
    /// A session of a goal task waits and asks for a protected path: aiflow answers for the user. True: answered (or the
    /// goal session decides); false: the session asks something else, or for a path that is not given.
    /// </summary>
    private bool AnswerPathAsk(JsonObject t, string role, JsonObject e)
    {
        var question = QuestionOf(e);
        var said = question ?? Transcripts.LastWords(SessionUuid(e));
        if (!LooksAfter(GoalOf(t)) || !ProtectedPaths.PathAskRegex().IsMatch(said) || ProtectedPaths.DeniedRegex().IsMatch(said))
        {
            return false;
        }

        if (Fresh(e) || HeldWake(t, role))
        {
            return true; // woken just now: its words in this pass are old; held: the answer waits with the turn
        }

        NotePathAsk(t, said);
        var asked = (JsonRead.Or(t["path_request"], null) as JsonArray ?? []).Select(JsonRead.Str).ToList();
        GrantAsked(t);
        var open = asked.Where(p => ProtectedPaths.Allows(t, Cfg, p)).ToList();
        if (open.Count > 0)
        {
            if (open.Count == asked.Count)
            {
                t.Remove("path_asked");
                t.Remove("path_request");
            }

            PathsAllowed(t, open);
            TellPaths(t);
            return true;
        }

        if (question is not null)
        {
            return false; // the usual answer: decide yourself
        }

        ToHuman(t, said, "paths");
        return true;
    }

    // -- the goal session decides

    private List<JsonObject> StopsForGoal(JsonObject goal) => [.. GoalChildren(goal).Where(c => StoppedBy(c, "goal"))];

    /// <summary>
    /// The task still brings the round something without a decision: it works, waits for a task that works, or is retried
    /// soon.
    /// </summary>
    private bool KeepsRound(JsonObject t)
    {
        var state = JsonRead.AsString(t["state"]) ?? string.Empty;
        return state == "needs_human"
            ? !JsonRead.Truthy(t["hold"]) && (JsonRead.Truthy(t["retry_requested"]) || StoppedBy(t, "queue"))
            : !TaskStates.Terminal.Contains(state) && WaitsForStopped(t) is null;
    }

    /// <summary>The stopped task that this one waits for (<c>depends_on</c>), also through others; null when it can go on.</summary>
    internal string? WaitsForStopped(JsonObject t) => WaitsForStopped(t, []);

    private string? WaitsForStopped(JsonObject t, HashSet<string> seen)
    {
        if (JsonRead.AsString(t["state"]) is not ("new" or "approved") || !seen.Add(JsonRead.Str(t["id"])))
        {
            return null; // it works by itself
        }

        foreach (var d in DependsOn(t))
        {
            if (ById.GetValueOrDefault(d) is not { } dep)
            {
                continue;
            }

            if (JsonRead.AsString(dep["state"]) == "needs_human" ? !KeepsRound(dep) : WaitsForStopped(dep, seen) is not null)
            {
                return d;
            }
        }

        return null;
    }

    // the goal session got the stops and does not work any more: what it did not decide waits for the user
    private bool DropUndecided(JsonObject goal)
    {
        var told = StopsForGoal(goal).Where(c => JsonRead.Truthy(StopOf(c)!["told_at"])).ToList();
        if (told.Count == 0)
        {
            return true;
        }

        if (StoppedByLimit(goal, "planner", Cur(goal, "planner")))
        {
            return false; // the queue resumes the session: it still decides
        }

        told.ForEach(c => LeaveToUser(c));
        return true;
    }

    // wakes the goal session with the stops of a round that still runs (or of the last one); false: it cannot be woken
    private bool TellStops(JsonObject goal, List<JsonObject> stops, bool finished)
    {
        if (!Wake(goal, "planner", P.GoalStopPrompt(Store, goal, Cfg, stops, finished), why: "goal_stop"))
        {
            stops.ForEach(c => LeaveToUser(c));
            return false;
        }

        Cur(goal, "planner")!["resumed_at"] = Iso(); // the session map of this pass is old: Fresh
        Told(goal, stops);
        return true;
    }

    // the prompt that the goal session has just got names these stops and the refused decisions
    private void Told(JsonObject goal, List<JsonObject> stops)
    {
        goal.Remove("goal_refused");
        foreach (var c in stops)
        {
            StopOf(c)!["told_at"] = Iso();
            Store.SaveTask(c);
        }
    }

    /// <summary>
    /// The report <c>resolve</c> of the goal session. The rights are checked here, whatever the prompt said: only tasks
    /// of this goal that wait for a decision, within the limits. True: at least one task goes on.
    /// </summary>
    private bool Resolve(JsonObject goal, string details)
    {
        List<GoalAction> actions;
        try
        {
            actions = GoalActions.Parse(details);
        }
        catch (AiflowError e)
        {
            Refuse(goal, e.Message, e.Message);
            return false;
        }

        var applied = false;
        foreach (var a in actions)
        {
            var c = ById.GetValueOrDefault(a.Task);
            if (c is null || JsonRead.AsString(c["goal"]) != JsonRead.Str(goal["id"]))
            {
                Refuse(goal, $"{a.Task} — не задача этой цели", $"{a.Task} is not a task of this goal");
            }
            else if (JsonRead.AsString(c["state"]) != "needs_human" || JsonRead.Truthy(c["retry_requested"]))
            {
                Refuse(goal, $"{a.Task} не ждёт решения", $"{a.Task} does not wait for a decision");
            }
            else if (a.Action == "leave")
            {
                LeaveToUser(c, a.Note);
            }
            else if (GoOnRefusal(c) is { } why)
            {
                Refuse(goal, $"{a.Task}: {why.Ru}", $"{a.Task}: {why.En}");
            }
            else
            {
                applied |= a.Action == "retry" ? RetryByGoal(goal, c, a) : AllowByGoal(goal, c, a);
            }
        }

        return applied;
    }

    private (string Ru, string En)? GoOnRefusal(JsonObject c)
    {
        if (JsonRead.Truthy(c["hold"]))
        {
            return ("на паузе, продолжить её может только пользователь", "it is on hold, only the user resumes it");
        }

        if (JsonRead.Truthy(c["pr"]) && JsonRead.AsString(Gh.Seen(PrNumber(c))?["state"]) == "MERGED")
        {
            return ("её PR уже смержен", "its PR is already merged");
        }

        return PersonStops.Contains(StopCode(c))
            ? ("её остановил человек, продолжить может только он", "a person stopped it, only a person sends it on")
            : null;
    }

    private bool RetryByGoal(JsonObject goal, JsonObject c, GoalAction a)
    {
        if (Count(c, "goal_retries") >= GoalRetryMax)
        {
            Refuse(goal, $"{a.Task}: автоматических повторов уже {GoalRetryMax}, дальше решает пользователь",
                $"{a.Task}: it already had {GoalRetryMax} automatic retries, now the user decides");
            return false;
        }

        c["goal_retries"] = Count(c, "goal_retries") + 1;
        GoOn(c, a.Note);
        return true;
    }

    private bool AllowByGoal(JsonObject goal, JsonObject c, GoalAction a)
    {
        var grant = ProtectedPaths.ApplyGoalPaths(Store, c, a.Paths, Cfg, _clock);
        if (grant.Refused.Count > 0)
        {
            var kept = string.Join(", ", grant.Refused);
            Refuse(goal, $"{a.Task}: путь {kept} разрешает только пользователь", $"{a.Task}: only the user allows the path {kept}");
        }

        if (grant.Added.Count == 0)
        {
            if (grant.Refused.Count == 0)
            {
                Refuse(goal, $"{a.Task}: эти пути уже разрешены, нужен retry", $"{a.Task}: these paths are already allowed, use retry");
            }

            return false;
        }

        GoOn(c, a.Note);
        return true;
    }

    // the task goes on in its own step of the pass; the note is for its session
    private void GoOn(JsonObject c, string note)
    {
        var stop = NewStop(StopCode(c), "goal");
        if (note.Length > 0)
        {
            stop["note"] = note;
            var said = "сессия цели: " + note; // for the session: always in Russian, not translated
            c["retry_note"] = JsonRead.Truthy(c["retry_note"]) ? $"{JsonRead.Str(c["retry_note"])}; {said}" : said;
        }

        c["goal_stop"] = stop;
        c["retry_requested"] = true;
        Store.SaveTask(c);
    }

    private void Refuse(JsonObject goal, string ru, string en)
    {
        var id = JsonRead.Str(goal["id"]);
        SetDefaultArray(goal, "goal_refused").Add(en);
        Emit(goal, "goal_refused", Lang.L($"{id}: решение сессии цели не принято — {ru}", $"{id}: a decision of the goal session is refused — {en}"));
    }
}
