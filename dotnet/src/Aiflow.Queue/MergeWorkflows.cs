using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue;

/// <summary>
/// The workflows started by the merge of a task's PR (<c>merge_workflows</c> and <c>passed_later</c> of
/// <c>aiflow_prompts.py</c>).
/// </summary>
public static class MergeWorkflows
{
    /// <summary>
    /// <c>merge_workflows</c>: the state of the workflows of the merge commit: ("ok", ""), ("wait", why) while they run
    /// or cannot be read, ("failed", which). A failed workflow that passed later on the base branch does not count.
    /// </summary>
    public static (string State, string Note) Check(string root, JsonObject task, RunProcess? run = null, TimeProvider? clock = null)
    {
        run ??= ProcessRunner.Default;
        var p = run(["gh", "pr", "view", Py.Str(task["pr"]), "--json", "mergeCommit,mergedAt,baseRefName"], root, 60, null);
        var data = p.ExitCode == 0 ? Parse(p.Stdout) : null;
        if (data is not JsonObject merge)
        {
            return ("wait", Lang.L("не удалось узнать коммит мержа", "could not read the merge commit"));
        }

        var sha = (Py.Or(merge["mergeCommit"], null) as JsonObject)?["oid"];
        if (!Py.Truthy(sha))
        {
            return ("ok", string.Empty);
        }

        p = run(["gh", "run", "list", "--commit", Py.Str(sha), "--limit", "50", "--json",
            "status,conclusion,workflowName,createdAt"], root, 60, null);
        if ((p.ExitCode == 0 ? Parse(p.Stdout) : null) is not JsonArray list)
        {
            return ("wait", Lang.L("не удалось узнать состояние workflow", "could not read the workflow state"));
        }

        var runs = list.OfType<JsonObject>().ToList();
        if (list.Count == 0)
        {
            return Time.AgeMinutes(Py.AsString(merge["mergedAt"]), clock) < 3
                ? ("wait", Lang.L("ждёт запуска workflow после мержа", "waits for the workflow to start after the merge"))
                : ("ok", string.Empty);
        }

        var going = runs.Where(r => Py.AsString(r["status"]) != "completed").ToList();
        if (going.Count > 0)
        {
            var names = Names(going);
            return ("wait", Lang.L($"идёт {names}", $"running: {names}"));
        }

        var branch = Py.Truthy(merge["baseRefName"]) ? Py.Str(merge["baseRefName"]) : null;
        var bad = runs.Where(r => Py.AsString(r["conclusion"]) is not ("success" or "skipped" or "neutral")
            && !PassedLater(root, r, branch, run)).ToList();
        if (bad.Count > 0)
        {
            var names = Names(bad);
            return ("failed", Lang.L($"после мержа упал workflow {names}", $"after the merge, the workflow failed: {names}"));
        }

        return ("ok", string.Empty);
    }

    /// <summary>
    /// <c>passed_later</c>: the failed workflow passed on <paramref name="branch"/> after it failed: a later merge fixed
    /// it, the failure is not this task's any more.
    /// </summary>
    public static bool PassedLater(string root, JsonObject failed, string? branch, RunProcess? run = null)
    {
        run ??= ProcessRunner.Default;
        var name = failed["workflowName"];
        var at = failed["createdAt"];
        if (!Py.Truthy(name) || !Py.Truthy(at) || string.IsNullOrEmpty(branch))
        {
            return false;
        }

        var p = run(["gh", "run", "list", "--workflow", Py.Str(name), "--branch", branch, "--status", "success",
            "--limit", "1", "--json", "createdAt"], root, 60, null);
        if (p.ExitCode != 0)
        {
            return false;
        }

        var since = Py.Str(at);
        return Parse(p.Stdout) is JsonArray later && later.Any(x =>
            string.CompareOrdinal(Py.Truthy((x as JsonObject)?["createdAt"]) ? Py.Str(x!["createdAt"]) : string.Empty, since) > 0);
    }

    private static string Names(IEnumerable<JsonObject> runs) => string.Join(", ", Py.Sorted(
        runs.Select(r => Py.Truthy(r["workflowName"]) ? Py.Str(r["workflowName"]) : "?").Distinct()));

    private static JsonNode? Parse(string text) =>
        PyJson.TryParse(text, out var node) ? node : null;
}
