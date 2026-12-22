using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Aiflow.Core;

/// <summary>
/// CI checks of a commit and of the base branch for the panel and the queue (<c>ci_summary</c>, <c>ci_job</c>,
/// <c>ci_checks</c>, <c>base_ci_summary</c>, <c>ci_text</c> and the <c>CI_*</c> sets of <c>aiflow_core.py</c>). The
/// results have no paths and no log text: they go to the server.
/// </summary>
public static partial class Ci
{
    /// <summary><c>CI_PASS</c>.</summary>
    public static readonly IReadOnlySet<string> Pass = new HashSet<string> { "SUCCESS", "NEUTRAL", "SKIPPED" };

    /// <summary><c>CI_FAIL</c>.</summary>
    public static readonly IReadOnlySet<string> Fail = new HashSet<string>
    {
        "FAILURE", "ERROR", "TIMED_OUT", "CANCELLED", "ACTION_REQUIRED", "STARTUP_FAILURE",
    };

    /// <summary><c>CI_RERUN_STATUSES</c>: the "failed" bucket of the CI window; these are what a rerun restarts.</summary>
    public static readonly IReadOnlySet<string> RerunStatuses = new HashSet<string> { "failure", "timed_out", "startup_failure" };

    /// <summary><c>CI_CONTEXT_STATUS</c>: the state of a commit status (not a check run) as a job status.</summary>
    public static readonly IReadOnlyDictionary<string, string> ContextStatus = new Dictionary<string, string>
    {
        ["SUCCESS"] = "success",
        ["FAILURE"] = "failure",
        ["ERROR"] = "failure",
        ["PENDING"] = "pending",
        ["EXPECTED"] = "pending",
    };

    /// <summary><c>BASE_CI_FAIL</c>: conclusions of a base branch run that make it red.</summary>
    public static readonly IReadOnlySet<string> BaseFail = new HashSet<string> { "failure", "timed_out", "startup_failure" };

    /// <summary>
    /// <c>ci_summary</c>: how many checks passed, failed and still run. Skipped jobs do not count: they checked nothing,
    /// and "3 of 3 passed" about them would be untrue.
    /// </summary>
    public static JsonObject Summary(JsonArray? rollup, string? sha = null)
    {
        int total = 0, passed = 0, failed = 0, pending = 0;
        foreach (var c in (rollup ?? []).OfType<JsonObject>())
        {
            var v = Text(JsonRead.Or(c["conclusion"], c["state"])).ToUpperInvariant();
            if (v == "SKIPPED")
            {
                continue;
            }

            total++;
            if (Pass.Contains(v))
            {
                passed++;
            }
            else if (Fail.Contains(v))
            {
                failed++;
            }
            else
            {
                pending++;
            }
        }

        return new JsonObject
        {
            ["sha"] = sha,
            ["total"] = total,
            ["passed"] = passed,
            ["failed"] = failed,
            ["pending"] = pending,
        };
    }

    /// <summary>
    /// <c>ci_job</c>: one check of a commit as a job of the CI window. Reads a GraphQL node (after
    /// <c>pr_from_graphql</c>) and an item of <c>gh pr view --json statusCheckRollup</c>.
    /// </summary>
    public static JsonObject Job(JsonObject c)
    {
        var ctx = c.ContainsKey("context") && !c.ContainsKey("name");
        var name = ctx ? JsonRead.Str(c["context"]) : Text(c["name"]);
        string status;
        if (ctx)
        {
            var state = Text(c["state"]);
            status = ContextStatus.TryGetValue(state.ToUpperInvariant(), out var mapped)
                ? mapped
                : (state.Length > 0 ? state : "pending").ToLowerInvariant();
        }
        else
        {
            var done = Text(c["conclusion"]);
            status = (done.Length > 0 ? done : Text(JsonRead.Or(c["status"], "queued"))).ToLowerInvariant();
        }

        var url = Text(JsonRead.Or(c["detailsUrl"], c["targetUrl"]));
        var runId = JsonRead.Truthy(c["runId"]) ? c["runId"] : null;
        long? run = runId is not null ? JsonRead.Int(runId) : null;
        if (runId is null && RunUrlRegex().Match(url) is { Success: true } m)
        {
            run = JsonRead.Int(m.Groups[1].Value);
        }

        var flow = Text(c["workflowFile"]).Replace('\\', '/');
        flow = flow[(flow.LastIndexOf('/') + 1)..];
        if (flow.Length == 0)
        {
            flow = Text(c["workflowName"]);
        }

        var note = Text(JsonRead.Or(c["title"], c["description"]));
        return new JsonObject
        {
            ["name"] = name,
            ["status"] = status,
            ["workflow"] = flow,
            ["event"] = Text(c["event"]).ToLowerInvariant(),
            ["run_id"] = run,
            ["started_at"] = JsonRead.Or(JsonRead.Or(c["startedAt"], c["createdAt"]), null)?.DeepClone(),
            ["completed_at"] = JsonRead.Or(c["completedAt"], null)?.DeepClone(),
            ["url"] = url,
            ["note"] = note == name ? string.Empty : (note.Length > 300 ? note[..300] : note),
        };
    }

    /// <summary><c>ci_checks</c>: the checks of the PR head commit by job, for the CI window of the panel.</summary>
    public static JsonObject Checks(JsonArray? rollup, string? sha = null, string? url = null)
    {
        var jobs = (rollup ?? []).OfType<JsonObject>().Select(Job).ToList();
        var starts = TextTools.Sorted(jobs.Where(j => JsonRead.Truthy(j["started_at"])).Select(j => JsonRead.Str(j["started_at"])));
        return new JsonObject
        {
            ["sha"] = sha,
            ["started_at"] = starts.Count > 0 ? starts[0] : null,
            ["url"] = url ?? string.Empty,
            ["jobs"] = new JsonArray([.. jobs]),
        };
    }

    /// <summary>
    /// <c>base_ci_summary</c>: CI/CD of the base branch for the project header: one run per workflow that runs on push.
    /// Red when one failed, running when one has not finished, else green. Cancelled and skipped are not failed. No such
    /// workflows — null.
    /// </summary>
    public static JsonObject? BaseSummary(string branch, JsonArray? runs, string checkedAt)
    {
        var list = (runs ?? []).OfType<JsonObject>().ToList();
        if (runs is null || runs.Count == 0)
        {
            return null;
        }

        var flows = new List<JsonObject>();
        foreach (var r in list)
        {
            var done = JsonRead.AsString(r["status"]) == "completed";
            var state = !done ? "run" : JsonRead.AsString(r["conclusion"]) is { } c && BaseFail.Contains(c) ? "fail" : "ok";
            flows.Add(new JsonObject
            {
                ["name"] = Text(r["workflowName"]),
                ["state"] = state,
                ["url"] = Text(r["url"]),
                ["at"] = JsonRead.Or(r["createdAt"], null)?.DeepClone(),
            });
        }

        var overall = flows.Any(f => JsonRead.AsString(f["state"]) == "fail") ? "fail"
            : flows.Any(f => JsonRead.AsString(f["state"]) == "run") ? "run" : "ok";
        var deciding = flows.FirstOrDefault(f => JsonRead.AsString(f["state"]) == overall);
        var newest = list[0];
        foreach (var r in list.Skip(1))
        {
            // max(): the first of equal keys stays
            if (string.CompareOrdinal(Text(r["createdAt"]), Text(newest["createdAt"])) > 0)
            {
                newest = r;
            }
        }

        var url = deciding is not null && overall != "ok" ? JsonRead.Str(deciding["url"]) : Text(newest["url"]);
        return new JsonObject
        {
            ["branch"] = branch,
            ["state"] = overall,
            ["sha"] = Text(newest["headSha"]),
            ["url"] = url,
            ["workflows"] = new JsonArray([.. flows]),
            ["checked_at"] = checkedAt,
        };
    }

    /// <summary><c>ci_text</c>: "прошло 3 из 4, упало 1"; empty without checks.</summary>
    public static string CiText(JsonObject? ci)
    {
        if (ci is null || ci.Count == 0 || !JsonRead.Truthy(ci["total"]))
        {
            return string.Empty;
        }

        var passed = JsonRead.Str(ci["passed"]);
        var total = JsonRead.Str(ci["total"]);
        var text = Lang.L($"прошло {passed} из {total}", $"{passed} of {total} passed");
        if (JsonRead.Truthy(ci["failed"]))
        {
            var failed = JsonRead.Str(ci["failed"]);
            text += Lang.L($", упало {failed}", $", {failed} failed");
        }

        return text;
    }

    /// <summary><c>CI_RUN_URL_RE</c>: the run id in a job's address.</summary>
    [GeneratedRegex(@"/actions/runs/(\d+)", RegexOptions.CultureInvariant)]
    public static partial Regex RunUrlRegex();

    // str(x or "")
    private static string Text(JsonNode? node) => JsonRead.Truthy(node) ? JsonRead.Str(node) : string.Empty;
}
