using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>The settings of a goal that the queue and the panel both read (<c>goal_rounds</c> of <c>aiflow_prompts.py</c>).</summary>
public static class Goals
{
    /// <summary>
    /// <c>goal_rounds</c>: the rounds of a goal: its own setting or the project's (10 when neither is a number), plus
    /// the rounds given by "Retry" after they ran out.
    /// </summary>
    public static long Rounds(JsonObject t, JsonObject cfg)
    {
        var setting = Py.Or(Py.Or(t["goal_max_rounds"], cfg["goal_max_rounds"]), 10);
        return (Py.Int(setting) ?? 10) + (Py.Int(Py.Or(t["goal_extra_rounds"], 0)) ?? 0);
    }

    /// <summary>
    /// The goal stopped because its rounds ran out: it waits for a person, and the last move to <c>needs_human</c> has
    /// the code <c>goal_rounds</c> (the code is kept only in the history; <c>human_reason</c> is the localized text).
    /// </summary>
    public static bool OutOfRounds(JsonObject t)
    {
        if (Py.AsString(t["kind"]) != "goal" || Py.AsString(t["state"]) != "needs_human")
        {
            return false;
        }

        var last = (Py.Or(t["history"], null) as JsonArray ?? []).OfType<JsonObject>()
            .LastOrDefault(h => Py.AsString(h["to"]) == "needs_human");
        return Py.AsString(last?["code"]) == "goal_rounds";
    }
}
