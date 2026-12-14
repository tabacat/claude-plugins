using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>
/// The GitHub labels of the queue (<c>LABEL_SPECS</c>, <c>label_spec</c> of <c>aiflow_core.py</c>): <c>aiflow init</c>
/// creates them, and <c>GH.AddLabel</c> creates a missing one when it sets it.
/// </summary>
public static class Labels
{
    /// <summary><c>LABEL_SPECS</c>: key of the <c>labels</c> setting → color and description (Russian, English).</summary>
    public static readonly IReadOnlyList<(string Key, string Color, string Ru, string En)> Specs =
    [
        ("approved", "0E8A16", "План одобрен, можно реализовывать", "The plan is approved, it can be implemented"),
        ("needs_human", "D93F0B", "aiflow: нужен человек", "aiflow: needs a human"),
        ("retry", "1D76DB", "aiflow: повторить задачу", "aiflow: retry the task"),
    ];

    /// <summary>
    /// <c>label_spec</c>: color and description of a queue label by its name (<paramref name="labels"/> is the
    /// project's setting; empty or null: the defaults). A label that is not of the queue is grey without a description.
    /// </summary>
    public static (string Color, string Description) Spec(string name, JsonObject? labels = null)
    {
        var names = labels is { Count: > 0 } ? labels : (JsonObject)Settings.DefaultConfig()["labels"]!;
        foreach (var (key, color, ru, en) in Specs)
        {
            if (Py.AsString(names[key]) == name)
            {
                return (color, Lang.L(ru, en));
            }
        }

        return ("EDEDED", string.Empty);
    }
}
