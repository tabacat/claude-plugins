using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>The settings of a goal that the queue and the panel both read.</summary>
public static class Goals
{
    /// <summary>
    /// The rounds of a goal: its own setting or the project's (10 when neither is a number), plus the rounds given by
    /// "Retry" after they ran out.
    /// </summary>
    public static long Rounds(JsonObject t, JsonObject cfg)
    {
        var setting = JsonRead.Or(JsonRead.Or(t["goal_max_rounds"], cfg["goal_max_rounds"]), 10);
        return (JsonRead.Int(setting) ?? 10) + (JsonRead.Int(JsonRead.Or(t["goal_extra_rounds"], 0)) ?? 0);
    }

    /// <summary>
    /// The goal stopped because its rounds ran out: it waits for a person, and the last move to <c>needs_human</c> has
    /// the code <c>goal_rounds</c> (the code is kept only in the history; <c>human_reason</c> is the localized text).
    /// </summary>
    public static bool OutOfRounds(JsonObject t)
    {
        if (JsonRead.AsString(t["kind"]) != "goal" || JsonRead.AsString(t["state"]) != "needs_human")
        {
            return false;
        }

        var last = (JsonRead.Or(t["history"], null) as JsonArray ?? []).OfType<JsonObject>()
            .LastOrDefault(h => JsonRead.AsString(h["to"]) == "needs_human");
        return JsonRead.AsString(last?["code"]) == "goal_rounds";
    }

    /// <summary>How many fix tasks for a red base branch a goal gets without a green build in between.</summary>
    public const int BaseFixes = 3;

    /// <summary>A goal at work: it decides or waits for its round, and is not on hold.</summary>
    public static bool IsActive(JsonObject? t) =>
        t is not null && JsonRead.AsString(t["kind"]) == "goal"
        && TaskStates.GoalStates.Contains(JsonRead.AsString(t["state"]) ?? string.Empty) && !JsonRead.Truthy(t["hold"]);

    /// <summary>The goal at work; of several, the oldest one.</summary>
    public static JsonObject? Active(IEnumerable<JsonObject> tasks) =>
        tasks.Where(IsActive).OrderBy(t => JsonRead.Str(t["created_at"]), StringComparer.Ordinal).FirstOrDefault();

    /// <summary>
    /// What to do with a red base branch now: the <c>base_fix</c> setting, but while a goal works there is nobody to
    /// ask, and <c>ask</c> is <c>auto</c>, until <see cref="BaseFixes"/> fix tasks in a row did not make the branch green.
    /// </summary>
    public static string BaseFixMode(JsonObject? cfg, IEnumerable<JsonObject> tasks)
    {
        var mode = TaskStates.BaseFixMode(cfg);
        return mode == "ask" && Active(tasks) is { } goal && (JsonRead.Int(JsonRead.Or(goal["goal_base_fixes"], 0)) ?? 0) < BaseFixes
            ? "auto"
            : mode;
    }

    /// <summary>
    /// The round of a task added to the goal now: while a round runs, this one; when the goal decides, the next one.
    /// </summary>
    public static long RoundOfNewTask(JsonObject goal) =>
        (JsonRead.Int(JsonRead.Or(goal["goal_round"], 0)) ?? 0) + (JsonRead.AsString(goal["state"]) == "goal_waiting" ? 0 : 1);
}
