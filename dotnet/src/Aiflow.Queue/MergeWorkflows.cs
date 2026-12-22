using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue;

/// <summary>
/// What <see cref="MergeWorkflows.Inspect"/> found: the state and note of <see cref="MergeWorkflows.Check"/>, the number of
/// workflow runs on the merge commit, and whether a read of gh failed.
/// </summary>
public sealed record MergeCheck(string State, string Note, int Runs, bool Unread);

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
        var c = Inspect(root, task, run, clock);
        return (c.State, c.Note);
    }

    /// <summary>
    /// <see cref="Check"/> with what the panel needs: <see cref="MergeCheck.Runs"/> is the number of workflow runs on the
    /// merge commit, <see cref="MergeCheck.Unread"/> is true when a read of gh failed (the state is then a guess).
    /// </summary>
    public static MergeCheck Inspect(string root, JsonObject task, RunProcess? run = null, TimeProvider? clock = null)
    {
        run ??= ProcessRunner.Default;
        var p = run(["gh", "pr", "view", JsonRead.Str(task["pr"]), "--json", "mergeCommit,mergedAt,baseRefName"], root, 60, null);
        var data = p.ExitCode == 0 ? Parse(p.Stdout) : null;
        if (data is not JsonObject merge)
        {
            return new MergeCheck("wait", Lang.L("не удалось узнать коммит мержа", "could not read the merge commit"), 0, true);
        }

        var sha = (JsonRead.Or(merge["mergeCommit"], null) as JsonObject)?["oid"];
        if (!JsonRead.Truthy(sha))
        {
            return new MergeCheck("ok", string.Empty, 0, false);
        }

        p = run(["gh", "run", "list", "--commit", JsonRead.Str(sha), "--limit", "50", "--json",
            "status,conclusion,workflowName,createdAt"], root, 60, null);
        if ((p.ExitCode == 0 ? Parse(p.Stdout) : null) is not JsonArray list)
        {
            return new MergeCheck("wait", Lang.L("не удалось узнать состояние workflow", "could not read the workflow state"), 0, true);
        }

        var runs = list.OfType<JsonObject>().ToList();
        if (list.Count == 0)
        {
            return Time.AgeMinutes(JsonRead.AsString(merge["mergedAt"]), clock) < 3
                ? new MergeCheck("wait", Lang.L("ждёт запуска workflow после мержа", "waits for the workflow to start after the merge"), 0, false)
                : new MergeCheck("ok", string.Empty, 0, false);
        }

        var going = runs.Where(r => JsonRead.AsString(r["status"]) != "completed").ToList();
        if (going.Count > 0)
        {
            var names = Names(going);
            return new MergeCheck("wait", Lang.L($"идёт {names}", $"running: {names}"), runs.Count, false);
        }

        var branch = JsonRead.Truthy(merge["baseRefName"]) ? JsonRead.Str(merge["baseRefName"]) : null;
        var unread = false;
        var bad = runs.Where(r =>
        {
            if (JsonRead.AsString(r["conclusion"]) is "success" or "skipped" or "neutral")
            {
                return false;
            }

            var (passed, read) = PassedLaterRead(root, r, branch, run);
            unread |= !read;
            return !passed;
        }).ToList();
        if (bad.Count > 0)
        {
            var names = Names(bad);
            return new MergeCheck("failed", Lang.L($"после мержа упал workflow {names}", $"after the merge, the workflow failed: {names}"),
                runs.Count, unread);
        }

        return new MergeCheck("ok", string.Empty, runs.Count, unread);
    }

    /// <summary>
    /// <c>passed_later</c>: the failed workflow passed on <paramref name="branch"/> after it failed: a later merge fixed
    /// it, the failure is not this task's any more.
    /// </summary>
    public static bool PassedLater(string root, JsonObject failed, string? branch, RunProcess? run = null) =>
        PassedLaterRead(root, failed, branch, run).Passed;

    // Read is false when gh could not tell (a failed command or an unreadable answer).
    private static (bool Passed, bool Read) PassedLaterRead(string root, JsonObject failed, string? branch, RunProcess? run)
    {
        run ??= ProcessRunner.Default;
        var name = failed["workflowName"];
        var at = failed["createdAt"];
        if (!JsonRead.Truthy(name) || !JsonRead.Truthy(at) || string.IsNullOrEmpty(branch))
        {
            return (false, true);
        }

        var p = run(["gh", "run", "list", "--workflow", JsonRead.Str(name), "--branch", branch, "--status", "success",
            "--limit", "1", "--json", "createdAt"], root, 60, null);
        if (p.ExitCode != 0)
        {
            return (false, false);
        }

        var since = JsonRead.Str(at);
        if (Parse(p.Stdout) is not JsonArray later)
        {
            return (false, false);
        }

        return (later.Any(x =>
            string.CompareOrdinal(JsonRead.Truthy((x as JsonObject)?["createdAt"]) ? JsonRead.Str(x!["createdAt"]) : string.Empty, since) > 0), true);
    }

    private static string Names(IEnumerable<JsonObject> runs) => string.Join(", ", TextTools.Sorted(
        runs.Select(r => JsonRead.Truthy(r["workflowName"]) ? JsonRead.Str(r["workflowName"]) : "?").Distinct()));

    private static JsonNode? Parse(string text) =>
        AiflowJson.TryParse(text, out var node) ? node : null;
}
