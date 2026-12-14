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
}
