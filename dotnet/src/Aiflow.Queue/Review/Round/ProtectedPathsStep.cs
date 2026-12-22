using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Review;

/// <summary>
/// The protected paths, without the model. The list is needed before CI (with violations its end is awaited, there is no
/// reviewer to work beside it); the findings are published after CI and end the round.
/// </summary>
internal static class ProtectedPathsStep
{
    /// <summary>The changed files that are protected and not allowed for the task.</summary>
    public static IReadOnlyList<string> Violations(RoundState state)
    {
        var protectedPaths = RoundValues.StringList(state.Setup.Config["protected_paths"]);
        var allowed = RoundValues.StringList(JsonRead.Or(state.Setup.Task?["allowed_protected_paths"], null));
        return [.. state.Changes.Files.Where(f => Globs.PathMatches(f, protectedPaths) && !Globs.PathMatches(f, allowed))];
    }

    public static void Publish(RoundState state, IReadOnlyList<string> violations)
    {
        if (violations.Count == 0)
        {
            return;
        }

        var setup = state.Setup;
        var id = JsonRead.Truthy(setup.Task?["id"]) ? JsonRead.Str(setup.Task!["id"]) : "<id>";
        var findings = violations.Select(f => new JsonObject
        {
            ["severity"] = "blocking",
            ["file"] = f,
            ["line"] = null,
            ["text"] = ReviewTexts.ProtectedPathFinding(id, f),
        }).ToList();
        var posted = ReviewPublish.Publish(setup.Runner, setup.Pr, state.Head, "changes", state.Number, state.MaxRounds,
            "Protected paths are changed.", findings, new Dictionary<string, HashSet<int>>(), setup.Tmp, setup.Identity);
        setup.Outcome.Finish("changes_requested", data: new JsonObject
        {
            ["round"] = state.Number,
            ["max_rounds"] = state.MaxRounds,
            ["summary"] = Lang.L("защищённые пути", "protected paths"),
            ["comments"] = new JsonArray([.. posted]),
        });
    }
}
