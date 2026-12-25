using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;

namespace Aiflow.Queue.Dispatch;

/// <summary>The merged task, the PR states and lines of the tasks, and the GitHub outage pause.</summary>
public partial class Dispatcher
{
    /// <summary>The GitHub status is read at most this often while the outage pause stands.</summary>
    public const double GithubStatusMinutes = 2;

    /// <summary>The PRs whose files <see cref="BackfillKinds"/> reads in one pass.</summary>
    public const int KindsPerPass = 10;

    /// <summary>The longest period of the statistics page in days.</summary>
    public const int KindsDays = 90;

    /// <summary>
    /// The PR is merged: the review lock is released, the task is merged, the lines of the PR are recorded, the
    /// after-merge commands are queued, and the cleanup of <see cref="AdvMerged"/> runs.
    /// </summary>
    public void FinishMerged(JsonObject t)
    {
        ReleaseLock(t);
        SetState(t, "merged");
        t["pr_state"] = "merged";
        if (JsonRead.Truthy(t["pr"]) && !LinesKnown(t))
        {
            var pr = Gh.Seen(PrNumber(t));
            if (pr is null || pr["additions"] is null)
            {
                try
                {
                    pr = Gh.Pr(PrNumber(t), "state,additions,deletions,mergedAt");
                }
                catch (AiflowError)
                {
                    pr = null; // did not work: BackfillLines takes it later
                }
            }

            RecordLines(t, pr);
        }

        if (NoKinds(t))
        {
            RecordKinds(t);
        }

        var cmds = (JsonRead.Or(Cfg["after_merge"], null) as JsonArray ?? [])
            .Select(JsonRead.Str)
            .Where(c => c.Trim().Length > 0)
            .ToList();
        if (cmds.Count > 0)
        {
            // RunAfterMerge runs them when the task's turn comes; the scripts list marks a task of the new version
            t["after_merge"] = new JsonObject
            {
                ["wanted"] = Iso(),
                ["scripts"] = new JsonArray([.. cmds.Select(c => (JsonNode)new JsonObject
                {
                    ["cmd"] = c,
                    ["status"] = "wait",
                    ["code"] = null,
                    ["at"] = null,
                    ["started"] = null,
                })]),
            };
        }

        var id = JsonRead.Str(t["id"]);
        Emit(t, "merged", Lang.L($"{id}: смержено в {BaseBranch} — PR #{JsonRead.Str(t["pr"])}",
            $"{id}: merged into {BaseBranch} — PR #{JsonRead.Str(t["pr"])}"), key: "merged");
        AdvMerged(t);
    }

    /// <summary>
    /// The last seen state of the task's PR (<c>pr_state</c>), for the colour of the PR button of the panel. Taken from
    /// the prefetch answer, no new GitHub calls; written only when it changes.
    /// </summary>
    public void RecordPrStates(List<JsonObject> tasks)
    {
        foreach (var t in tasks)
        {
            if (!JsonRead.Truthy(t["pr"]) || TaskStates.Terminal.Contains(JsonRead.AsString(t["state"]) ?? string.Empty))
            {
                continue;
            }

            var pr = Gh.Seen(PrNumber(t));
            if (!JsonRead.Truthy(pr))
            {
                continue;
            }

            var raw = JsonRead.AsString(pr!["state"]);
            var state = raw switch
            {
                "MERGED" => "merged",
                "CLOSED" => "closed",
                "OPEN" => JsonRead.Truthy(pr["isDraft"]) ? "draft" : "open",
                _ => null,
            };
            var changed = RecordLines(t, pr);
            if (state is not null && JsonRead.AsString(t["pr_state"]) != state)
            {
                t["pr_state"] = state;
                changed = true;
            }

            if (changed)
            {
                Store.SaveTask(t);
            }
        }
    }

    /// <summary>The task has the lines of its current PR: the numbers, or a mark that there are none.</summary>
    public static bool LinesKnown(JsonObject t)
    {
        var pl = JsonRead.Or(t["pr_lines"], null) as JsonObject ?? [];
        return JsonNode.DeepEquals(pl["pr"], t["pr"]) && (pl.ContainsKey("additions") || JsonRead.Truthy(pl["none"]));
    }

    /// <summary>
    /// Writes the lines of a merged PR (additions, deletions, mergedAt) to <c>pr_lines</c> of the task. True: the field
    /// changed.
    /// </summary>
    public static bool RecordLines(JsonObject t, JsonObject? pr)
    {
        if (!JsonRead.Truthy(pr) || JsonRead.AsString(pr!["state"]) != "MERGED" || !JsonRead.Truthy(t["pr"]))
        {
            return false;
        }

        var (add, dele, at) = (pr["additions"], pr["deletions"], pr["mergedAt"]);
        if (!IsInteger(add) || !IsInteger(dele) || !JsonRead.Truthy(at))
        {
            return false;
        }

        var fresh = new JsonObject
        {
            ["pr"] = JsonRead.Int(t["pr"]),
            ["additions"] = add!.DeepClone(),
            ["deletions"] = dele!.DeepClone(),
            ["merged_at"] = at!.DeepClone(),
        };
        if (t["pr_lines"] is JsonObject old && JsonNode.DeepEquals(old["pr"], fresh["pr"]))
        {
            foreach (var key in KindFields.Where(old.ContainsKey))
            {
                fresh[key] = old[key]?.DeepClone(); // a merged PR does not change
            }
        }

        if (JsonNode.DeepEquals(t["pr_lines"], fresh))
        {
            return false;
        }

        t["pr_lines"] = fresh;
        return true;
    }

    /// <summary>
    /// The lines of finished tasks with a PR and no <c>pr_lines</c>: merged before the field came, and "done" with a PR
    /// the user merged later. Its own batch request (up to 3 of 20 PRs a pass); the cache of the pass stays. A failed
    /// request marks nothing. A PR that is still open is asked at most once an hour.
    /// </summary>
    public void BackfillLines(List<JsonObject> tasks)
    {
        var todo = new List<JsonObject>();
        foreach (var t in tasks)
        {
            if (!TaskStates.Terminal.Contains(JsonRead.AsString(t["state"]) ?? string.Empty) || !JsonRead.Truthy(t["pr"])
                || LinesKnown(t))
            {
                continue;
            }

            var pl = JsonRead.Or(t["pr_lines"], null) as JsonObject ?? [];
            if (JsonNode.DeepEquals(pl["pr"], t["pr"]) && JsonRead.Truthy(pl["open"]) && AgeMinutes(pl["at"]) < 60)
            {
                continue;
            }

            todo.Add(t);
        }

        for (var i = 0; i < Math.Min(todo.Count, 60); i += 20)
        {
            var part = todo.Skip(i).Take(20).ToList();
            var res = Gh.LinesBatch(part.Select(PrNumber));
            if (res.Count == 0)
            {
                return;
            }

            foreach (var t in part)
            {
                var n = PrNumber(t);
                if (!res.TryGetValue(n, out var pr))
                {
                    continue;
                }

                if (pr is null)
                {
                    t["pr_lines"] = new JsonObject { ["pr"] = n, ["none"] = "not_found", ["at"] = Iso() };
                }
                else if (JsonRead.AsString(pr["state"]) == "MERGED")
                {
                    if (!RecordLines(t, pr))
                    {
                        continue;
                    }
                }
                else if (JsonRead.AsString(pr["state"]) == "CLOSED")
                {
                    t["pr_lines"] = new JsonObject { ["pr"] = n, ["none"] = "closed", ["at"] = Iso() };
                }
                else
                {
                    t["pr_lines"] = new JsonObject { ["pr"] = n, ["open"] = true, ["at"] = Iso() };
                }

                Store.SaveTask(t);
            }
        }
    }

    // pr_lines: the split by kind; there is no such PR; the last try that got no answer
    private static readonly string[] KindFields = ["kinds", "kinds_none", "kinds_at"];

    /// <summary>The lines of the merged PR are known, but not their split by <see cref="LineKinds"/>.</summary>
    private static bool NoKinds(JsonObject t) =>
        LinesKnown(t) && t["pr_lines"] is JsonObject pl && pl.ContainsKey("additions") && !pl.ContainsKey("kinds") && !JsonRead.Truthy(pl["kinds_none"]);

    // the split of the merged PR goes into pr_lines, or the mark that GitHub does not know the PR; false: GitHub did not answer
    private bool RecordKinds(JsonObject t)
    {
        var pl = (JsonObject)t["pr_lines"]!;
        PrFileLines? lines;
        try
        {
            lines = Gh.PrLines(PrNumber(t));
        }
        catch (AiflowError)
        {
            lines = null;
        }

        if (lines is null)
        {
            pl["kinds_at"] = Iso();
            return false;
        }

        pl.Remove("kinds_at");
        if (lines.Found)
        {
            pl["kinds"] = LineKinds.Split(lines.Files, JsonRead.Int(pl["additions"]) ?? 0, JsonRead.Int(pl["deletions"]) ?? 0);
        }
        else
        {
            pl["kinds_none"] = "not_found";
        }

        return true;
    }

    /// <summary>
    /// The split of the lines by kind for the tasks merged before it was recorded, the last merged first: at most
    /// <see cref="KindsPerPass"/> PRs a pass, and only those that the statistics page can show. When GitHub does not
    /// answer, the rest waits for the next pass and this PR for an hour.
    /// </summary>
    public void BackfillKinds(List<JsonObject> tasks)
    {
        var todo = tasks
            .Where(t => TaskStates.Terminal.Contains(JsonRead.AsString(t["state"]) ?? string.Empty) && JsonRead.Truthy(t["pr"]) && NoKinds(t))
            .Select(t => (Task: t, Lines: (JsonObject)t["pr_lines"]!))
            .Where(x => AgeMinutes(x.Lines["merged_at"]) < KindsDays * 24 * 60
                && (!x.Lines.ContainsKey("kinds_at") || AgeMinutes(x.Lines["kinds_at"]) >= 60))
            .OrderBy(x => AgeMinutes(x.Lines["merged_at"]))
            .Take(KindsPerPass)
            .ToList();
        foreach (var (t, _) in todo)
        {
            var answered = RecordKinds(t);
            Store.SaveTask(t);
            if (!answered)
            {
                return;
            }
        }
    }

    /// <summary>
    /// A GitHub outage (Actions, webhooks): review and merge wait (the pause <c>github_outage</c>) instead of going to
    /// a human. The status is read only when CI did not come (<paramref name="force"/>) and while the pause stands.
    /// When the pause is lifted, the tasks that went to a human without CI are retried by themselves. True: there is an
    /// outage.
    /// </summary>
    public bool CheckGithub(bool force = false)
    {
        var paused = (JsonRead.Or(Q["pauses"], null) as JsonObject)?.ContainsKey("github_outage") ?? false;
        if (!(paused || force))
        {
            return false;
        }

        if (!force && AgeMinutes(Q["github_checked_at"]) < GithubStatusMinutes)
        {
            return paused;
        }

        Q["github_checked_at"] = Iso();
        var down = Gh.Outage();
        if (down is null)
        {
            return paused; // the status cannot be read: it stays as it was
        }

        if (down.Count > 0)
        {
            if (!paused)
            {
                var what = string.Join(", ", down);
                var lift = TaskStates.PauseLifts["github_outage"];
                Pause("github_outage", null, Lang.L(
                    $"сбой GitHub ({what}): сборки CI не запускаются, ревью и мерж ждут; задачи планируются "
                    + $"и пишутся как обычно; {lift}",
                    $"GitHub outage ({what}): CI builds do not start, review and merge wait; tasks are "
                    + $"planned and written as usual; {lift}"));
            }

            return true;
        }

        if (paused)
        {
            Unpause(["github_outage"], Lang.L("GitHub снова работает: ревью и мерж продолжают",
                "GitHub works again: review and merge continue"));
            foreach (var t in Tasks)
            {
                var last = (JsonRead.Or(t["history"], null) as JsonArray)?[^1] as JsonObject;
                if (JsonRead.AsString(t["state"]) == "needs_human" && JsonRead.AsString(last?["code"]) == "noci")
                {
                    t["retry_requested"] = true;
                    Store.SaveTask(t);
                }
            }
        }

        return false;
    }

    // a JSON number without a fraction or an exponent
    private static bool IsInteger(JsonNode? x) =>
        x is JsonValue v && v.GetValueKind() == JsonValueKind.Number
        && long.TryParse(AiflowJson.NumberText(v), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _);
}
