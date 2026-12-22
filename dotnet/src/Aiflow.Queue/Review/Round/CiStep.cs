using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Review;

/// <summary>
/// CI of the PR. The checks must appear before the reviewer starts: without them there is no merge, and the reviewer would
/// work in vain. Their end is awaited together with the reviewer when it is needed: the build and the reading of the diff
/// take 5–10 minutes each, and one after the other is twice as long.
/// </summary>
internal sealed class CiStep
{
    private readonly RoundState _state;
    private readonly RoundSetup _setup;
    private readonly bool _required;
    private readonly double _appearMinutes;
    private readonly double _timeoutMinutes;

    public CiStep(RoundState state)
    {
        _state = state;
        _setup = state.Setup;
        var cfg = _setup.Config;
        _required = CiChecks.CiRequired(cfg, _setup.Runner.Cwd);
        _appearMinutes = cfg.ContainsKey("ci_appear_minutes") ? RoundValues.Float(JsonRead.Or(cfg["ci_appear_minutes"], null)) : 10;
        _timeoutMinutes = RoundValues.Float(cfg["ci_timeout_minutes"]);
    }

    /// <summary>
    /// Waits for the checks to appear, then for their end; or starts the wait beside the reviewer
    /// (<see cref="RoundState.Watch"/>) when one comes: <paramref name="violations"/> of protected paths end the round
    /// without it.
    /// </summary>
    public void Run(bool violations)
    {
        var (r, seams, cfg) = (_setup.Runner, _setup.Seams, _setup.Config);
        EndOnConflict();
        var checks = ChecksAppear();
        if (checks.Count == 0 && _required && _appearMinutes != 0 && _state.Head is { Length: > 0 } head)
        {
            var kicked = seams.KickCi(r, _setup.Pr, head); // GitHub may have lost the PR event: one empty commit
            if (!string.IsNullOrEmpty(kicked))
            {
                _state.MoveHead(kicked);
                checks = ChecksAppear();
            }
        }

        if (CiChecks.PendingChecks(checks) && (!cfg.ContainsKey("review_during_ci") || JsonRead.Truthy(cfg["review_during_ci"]))
            && !violations && _state.Reused is null)
        {
            _state.Watch = new CiWatch(r, _setup.Pr, _timeoutMinutes, checks, Bad, seams.Clock, seams.CiPollSeconds);
        }
        else
        {
            Gate(CiChecks.ChecksFinish(r, _setup.Pr, _timeoutMinutes, checks, seams.Sleep, null, _setup.Context, seams.Clock,
                seams.CiPollSeconds));
        }
    }

    /// <summary>The outcome of CI. Not green: the round ends here and is not spent.</summary>
    public void Gate((string State, List<JsonObject> Failed) outcome)
    {
        var (state, failed) = outcome;
        if (Bad(state))
        {
            _setup.Context.Round = _state.Done;
        }

        switch (state)
        {
            case "none" when _required:
                EndWithoutCi();
                break;
            case "pending":
                EndOnTimeout();
                break;
            case "fail":
                EndOnFailure(failed);
                break;
            case "pass":
                CiChecks.ForgetPassedJobs(_setup.Runner, _setup.Root, _setup.Pr);
                break;
        }

        if (_setup.TaskId is { } tid)
        {
            MergeHelpers.ClearStreak(_setup.Root, tid);
        }
    }

    private bool Bad(string? state) => state is "fail" or "pending" || (state == "none" && _required);

    // GitHub runs no pull_request workflow for a PR that conflicts with the base branch: the checks never appear.
    // So it was: the queue waited for them, pushed an empty commit and called a human "no CI".
    private void EndOnConflict()
    {
        if (!MergeHelpers.PrConflicting(_setup.Runner, _setup.Pr))
        {
            return;
        }

        _setup.Context.Round = _state.Done;
        _setup.Outcome.Finish("merge_conflict", data: new JsonObject
        {
            ["message"] = "there is a conflict with the base branch, and GitHub runs no CI for the PR until it is "
                + "resolved: merge the base branch into the PR branch and resolve it (no rebase, no force push), "
                + "tests, push and aiflow review again",
        });
    }

    // The conflict is read again on each turn of the wait: right after a push or a merge into the base GitHub
    // answers mergeable UNKNOWN and computes it later. So it was: the first read was UNKNOWN, and the round
    // waited for checks that could not come.
    private List<JsonObject> ChecksAppear() => _setup.Seams.ChecksAppear is { } seam
        ? seam(_setup.Runner, _setup.Pr, _required, _appearMinutes * 60)
        : CiChecks.ChecksAppear(_setup.Runner, _setup.Pr, _setup.Context, _required, _appearMinutes * 60, _setup.Seams.Sleep,
            _setup.Seams.Clock, EndOnConflict);

    private void EndWithoutCi()
    {
        var g = ReviewRound.FormatG(_appearMinutes);
        _setup.Outcome.Finish("no_ci", 1, new JsonObject
        {
            ["waited_minutes"] = _appearMinutes,
            ["message"] = Lang.L($"за {g} мин после push на PR не появилось ни одной проверки CI, а без неё мержить нельзя "
                + "(задания, пропущенные условием if, проверками не считаются)",
                $"no CI check appeared on the PR in {g} min after the push, and without CI the PR "
                + "cannot be merged (jobs skipped by an if condition are not checks)"),
        });
    }

    private void EndOnTimeout()
    {
        // while we waited, the queue stopped (CI runners offline, the branch turned red): not a review failure
        _setup.EndIfPaused();
        var minutes = JsonRead.Str(_setup.Config["ci_timeout_minutes"]);
        _setup.Outcome.Error(Lang.L($"CI не завершился за {minutes} мин", $"CI did not finish in {minutes} min"));
    }

    private void EndOnFailure(List<JsonObject> failed)
    {
        var names = new JsonArray([.. failed.Select(c => c["name"]?.DeepClone())]);
        var infra = CiChecks.CiInfra(_setup.Runner, failed);
        if (infra.Count > 0)
        {
            EndOnRunnerFailure(failed, names, infra);
        }

        var limit = JsonRead.Int(JsonRead.Or(_setup.Config["max_ci_fixes"], null)) ?? 0;
        if (_setup.TaskId is { } tid && limit != 0 && MergeHelpers.BumpStreak(_setup.Root, tid, "ci_failed") > limit)
        {
            _setup.LabelNeedsHuman();
            _setup.Outcome.Finish("limit_reached", data: new JsonObject
            {
                ["failed"] = names,
                ["message"] = Lang.L($"CI красный {limit} раз подряд: починить не удаётся, PR помечен needs-human",
                    $"CI failed {limit} times in a row: it cannot be fixed, the PR is labeled needs-human"),
            });
        }

        _setup.Outcome.Finish("ci_failed",
            data: new JsonObject { ["failed"] = names, ["logs"] = CiChecks.FailedLogs(_setup.Runner, failed) });
    }

    // A runner failure is not the code's fault: no ci_failed count and no worker. The reruns are counted by the record of
    // the project: so it was, the count of the task was reset by the outcome ci_failed and never reached the limit.
    private void EndOnRunnerFailure(List<JsonObject> failed, JsonArray names, Dictionary<string, InfraRun> infra)
    {
        var jobs = TextTools.Sorted(infra.Values.SelectMany(v => v.Jobs).Distinct()).ToList();
        var spent = CiInfraRecord.Exhausted(CiInfraRecord.Read(_setup.Root), jobs, CiChecks.CiInfraReruns);
        if (spent.Count > 0)
        {
            _setup.LabelNeedsHuman();
            var jobsText = string.Join(", ", spent);
            const int n = CiChecks.CiInfraReruns;
            _setup.Outcome.Finish("limit_reached", data: new JsonObject
            {
                ["failed"] = names,
                ["jobs"] = new JsonArray([.. spent.Select(j => JsonValue.Create(j))]),
                ["message"] = Lang.L($"CI: задания {jobsText} упали без единого упавшего шага и после "
                    + $"{n} перезапусков — раннер для них не приходит. Больше не "
                    + "перезапускаю, PR помечен needs-human: поднимите раннер или уберите задание "
                    + "из workflow",
                    $"CI: the jobs {jobsText} failed without a failed step after {n} "
                    + "reruns too: no runner comes for them. I do not rerun them again, the PR is "
                    + "labeled needs-human: bring the runner back or remove the job from the "
                    + "workflow"),
            });
        }

        foreach (var runId in infra.Keys)
        {
            _setup.Runner.GhRun(["run", "rerun", runId, "--failed"], check: false);
        }

        var url = failed.Select(c => c["link"]).Where(JsonRead.Truthy).Select(JsonRead.Str).FirstOrDefault() ?? string.Empty;
        CiInfraRecord.Bump(_setup.Root, jobs, url);
        var what = string.Join("; ", infra.Values.Select(v => v.Text));
        _setup.Outcome.Finish("ci_rerun", data: new JsonObject
        {
            ["failed"] = names,
            ["message"] = Lang.L($"CI упал не из-за кода — задания без единого упавшего шага: {what}. Упавшие "
                + "задания перезапущены; ревью повторится само",
                $"CI failed not because of the code: jobs without a failed step: {what}. The "
                + "failed jobs were rerun; the review runs again by itself"),
        });
    }
}
