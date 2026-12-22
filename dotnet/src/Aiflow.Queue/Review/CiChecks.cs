using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Queue.Review;

/// <summary>The background wait for CI was stopped: the round ended before it (<c>WatchStopped</c> of <c>review.py</c>).</summary>
public sealed class WatchStopped() : Exception("the wait for CI was stopped");

/// <summary>
/// The CI helpers of the review (<c>review.py</c>): the checks of a PR, the wait for them, the kick of a missing build,
/// the infrastructure failures and the logs of the failed builds. Every gh call goes through <see cref="IReviewRunner"/>.
/// </summary>
public static partial class CiChecks
{
    /// <summary><c>CI_POLL_SECONDS</c>: how often the checks are read again while they run.</summary>
    public const double CiPollSeconds = 15;

    /// <summary><c>CI_READ_FAILURES</c>: how many reads of the checks in a row may fail before the review gives up.</summary>
    public const int CiReadFailures = 5;

    /// <summary>
    /// <c>CI_INFRA_RERUNS</c>: reruns of one job for the whole project (<see cref="CiInfraRecord"/>); after that it is no
    /// longer a one-off failure of a runner but a reason to call a human.
    /// </summary>
    public const int CiInfraReruns = CiInfraRecord.Limit;

    /// <summary><c>KICK_MESSAGE</c>: the message of the empty commit that starts CI again.</summary>
    public const string KickMessage = "Start CI again: GitHub created no build for the PR";

    /// <summary><c>ci_required</c>: are the CI checks of the PR required: <c>require_ci</c> true/false, auto: if the repository has a workflow.</summary>
    public static bool CiRequired(JsonObject cfg, string cwd)
    {
        var node = cfg["require_ci"];
        if (node is JsonValue value && value.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
        {
            return value.GetValueKind() == JsonValueKind.True;
        }

        var text = node is null && !cfg.ContainsKey("require_ci") ? "auto" : JsonRead.Str(node).ToLowerInvariant();
        if (text is "true" or "false")
        {
            return text == "true";
        }

        var wf = Path.Combine(cwd, ".github", "workflows");
        return Directory.Exists(wf) && Directory.EnumerateFileSystemEntries(wf).Any(p => WorkflowName().IsMatch(Path.GetFileName(p)));
    }

    /// <summary><c>read_checks</c>: <c>gh pr checks</c>; no checks give an empty list.</summary>
    public static List<JsonObject> ReadChecks(IReviewRunner r, long pr)
    {
        var proc = r.GhRun(["pr", "checks", pr.ToString(System.Globalization.CultureInfo.InvariantCulture), "--json", "name,state,bucket,link,workflow"], check: false);
        var text = proc.Stdout.Trim();
        if (!text.StartsWith('['))
        {
            if ((proc.Stderr + proc.Stdout).Contains("no checks", StringComparison.OrdinalIgnoreCase))
            {
                return [];
            }

            var body = (proc.Stderr.Length > 0 ? proc.Stderr : proc.Stdout).Trim();
            throw new ReviewError("gh pr checks: " + ReviewRunner.Head(body, 300));
        }

        return [.. ((JsonArray)AiflowJson.Parse(text)!).OfType<JsonObject>()];
    }

    /// <summary>
    /// <c>real_checks</c>: the checks that tell something about the code. A job skipped by an <c>if</c> of the workflow
    /// checked nothing; only skips are the same as "no checks".
    /// </summary>
    public static List<JsonObject> RealChecks(IEnumerable<JsonObject> checks) =>
        [.. checks.Where(c => Bucket(c) != "skipping")];

    /// <summary><c>pending_checks</c>.</summary>
    public static bool PendingChecks(IEnumerable<JsonObject> checks) => checks.Any(c => Bucket(c) == "pending");

    /// <summary>
    /// <c>checks_appear</c>: the checks of the PR commit. After a push there are none for a while; when they are required,
    /// waits <paramref name="appearSeconds"/> for them. <paramref name="ctx"/> shows the phase to the panel.
    /// <paramref name="onWait"/> runs on each turn of the wait, before the pause; it may end the round (a conflict with
    /// the base branch that GitHub reported late: no check comes for such a PR).
    /// </summary>
    public static List<JsonObject> ChecksAppear(IReviewRunner r, long pr, ReviewContext? ctx = null, bool required = false,
        double appearSeconds = 0, Action<TimeSpan>? sleep = null, TimeProvider? clock = null, Action? onWait = null)
    {
        clock ??= TimeProvider.System;
        var deadline = clock.GetUtcNow().AddSeconds(appearSeconds);
        var checks = RealChecks(ReadChecks(r, pr));
        while (checks.Count == 0 && required && clock.GetUtcNow() < deadline)
        {
            ctx?.SetPhase("ci_appear");
            onWait?.Invoke();
            (sleep ?? Thread.Sleep)(TimeSpan.FromSeconds(15));
            checks = RealChecks(ReadChecks(r, pr));
        }

        return checks;
    }

    /// <summary>
    /// <c>checks_finish</c>: waits for the end of the checks that have appeared. → (pass | fail | pending | none, the failed
    /// checks). "No checks" is its own outcome, none; pending: they did not end in <paramref name="timeoutMin"/>.
    /// The checks are read again every <paramref name="pollSeconds"/>. <paramref name="phase"/> receives the phase for the
    /// panel (the background wait gives it a no-op); without it the phase goes to <paramref name="ctx"/>.
    /// </summary>
    public static (string State, List<JsonObject> Failed) ChecksFinish(IReviewRunner r, long pr, double timeoutMin,
        List<JsonObject> checks, Action<TimeSpan>? sleep = null, Action<string>? phase = null, ReviewContext? ctx = null,
        TimeProvider? clock = null, double pollSeconds = CiPollSeconds)
    {
        clock ??= TimeProvider.System;
        if (checks.Count > 0)
        {
            if (phase is not null)
            {
                phase("ci");
            }
            else
            {
                ctx?.SetPhase("ci");
            }

            var until = clock.GetUtcNow().AddSeconds(timeoutMin * 60);
            var failures = 0;
            // an empty list in the middle of the wait is a new commit whose checks GitHub has not made yet: wait for it too
            while ((checks.Count == 0 || PendingChecks(checks)) && clock.GetUtcNow() < until)
            {
                (sleep ?? Thread.Sleep)(TimeSpan.FromSeconds(pollSeconds));
                try
                {
                    checks = RealChecks(ReadChecks(r, pr));
                    failures = 0;
                }
                catch (Exception e) when (e is ReviewError or RunTimeoutException or JsonException)
                {
                    failures++; // GitHub did not answer: one failed read of forty is no reason to drop the review
                    if (failures >= CiReadFailures)
                    {
                        throw;
                    }
                }
            }
        }

        if (checks.Count == 0)
        {
            return ("none", []);
        }

        if (PendingChecks(checks))
        {
            return ("pending", checks);
        }

        var failed = checks.Where(c => Bucket(c) is "fail" or "cancel").ToList();
        return (failed.Count > 0 ? "fail" : "pass", failed);
    }

    /// <summary>
    /// <c>kick_ci</c>: an empty commit over the head of the PR (through the GitHub API): the synchronize event, and GitHub
    /// makes the build again. The local branch moves to this commit if it stands on the old head. → the new head or null.
    /// </summary>
    public static string? KickCi(IReviewRunner r, long pr, string head)
    {
        string branch;
        string neu;
        try
        {
            var branchName = (r.GhJson("pr", "view", pr.ToString(System.Globalization.CultureInfo.InvariantCulture), "--json", "headRefName") as JsonObject)?["headRefName"];
            var tree = ((r.GhJson("api", $"repos/{r.Repo}/git/commits/{head}") as JsonObject)?["tree"] as JsonObject)?["sha"];
            if (!JsonRead.Truthy(branchName) || !JsonRead.Truthy(tree))
            {
                return null;
            }

            var created = (r.GhJson("api", "--method", "POST", $"repos/{r.Repo}/git/commits", "-f", $"message={KickMessage}",
                "-f", $"tree={JsonRead.Str(tree)}", "-f", $"parents[]={head}") as JsonObject)?["sha"];
            if (!JsonRead.Truthy(created))
            {
                return null;
            }

            branch = JsonRead.Str(branchName);
            neu = JsonRead.Str(created);
            r.GhRun(["api", "--method", "PATCH", $"repos/{r.Repo}/git/refs/heads/{branch}", "-f", $"sha={neu}", "-F", "force=false"]);
        }
        catch (Exception e) when (e is ReviewError or JsonException or RunTimeoutException or InvalidCastException)
        {
            return null;
        }

        try
        {
            if (r.Run(["git", "fetch", "-q", "origin", branch], r.PlainEnv, check: false).ExitCode == 0)
            {
                r.Run(["git", "update-ref", $"refs/heads/{branch}", neu, head], r.PlainEnv, check: false);
            }
        }
        catch (Exception e) when (e is IOException or Win32Exception or RunTimeoutException)
        {
            // the worker pulls the commit itself if its push fails
        }

        return neu;
    }

    /// <summary><c>wait_checks</c>: waits for the checks to appear and to end.</summary>
    public static (string State, List<JsonObject> Failed) WaitChecks(IReviewRunner r, long pr, double timeoutMin,
        bool required = false, double appearSeconds = 0, Action<TimeSpan>? sleep = null, ReviewContext? ctx = null,
        TimeProvider? clock = null) =>
        ChecksFinish(r, pr, timeoutMin, ChecksAppear(r, pr, ctx, required, appearSeconds, sleep, clock), sleep, null, ctx, clock);

    /// <summary>
    /// <c>ci_infra</c>: failed builds where the code is not to blame: each failed job has no failed step (the runner
    /// vanished or lost the connection). → {build id: description and job names}; empty if any build failed on a step.
    /// </summary>
    public static Dictionary<string, InfraRun> CiInfra(IReviewRunner r, IEnumerable<JsonObject> failed)
    {
        var result = new Dictionary<string, InfraRun>();
        foreach (var c in failed)
        {
            var m = Ci.RunUrlRegex().Match(JsonRead.Str(JsonRead.Or(c["link"], JsonValue.Create(string.Empty))));
            if (!m.Success)
            {
                return [];
            }

            var id = m.Groups[1].Value;
            if (result.ContainsKey(id))
            {
                continue;
            }

            var p = r.GhRun(["api", $"repos/{{owner}}/{{repo}}/actions/runs/{id}/jobs", "--jq",
                "[.jobs[] | select(.conclusion == \"failure\" or .conclusion == \"cancelled\") | "
                + "{name, runner: .runner_name, failed: [.steps[]? | select(.conclusion == \"failure\") | .name]}]"],
                check: false, timeout: 60);
            JsonArray jobs;
            try
            {
                jobs = p.ExitCode == 0 ? AiflowJson.Parse(p.Stdout.Length > 0 ? p.Stdout : "[]") as JsonArray ?? [] : [];
            }
            catch (JsonException)
            {
                jobs = [];
            }

            var objects = jobs.OfType<JsonObject>().ToList();
            if (objects.Count == 0 || objects.Any(j => JsonRead.Truthy(j["failed"])))
            {
                return [];
            }

            var runners = string.Join(", ", TextTools.Sorted(objects.Where(j => JsonRead.Truthy(j["runner"])).Select(j => JsonRead.Str(j["runner"])).Distinct()));
            List<string> names = [.. objects.Select(j => JsonRead.Str(j["name"]))];
            result[id] = new InfraRun(string.Join(", ", names) + (runners.Length > 0 ? $" ({runners})" : string.Empty), names);
        }

        return result;
    }

    /// <summary>
    /// <c>forget_passed_jobs</c>: CI of the round is green: the passed jobs leave the record of reruns. The record is not
    /// cleared whole from a PR: it also holds the jobs of the base branch and of other PRs.
    /// </summary>
    public static void ForgetPassedJobs(IReviewRunner r, string root, long pr)
    {
        if (CiInfraRecord.Read(root).Count == 0)
        {
            return;
        }

        List<string> passed;
        try
        {
            passed = [.. ReadChecks(r, pr).Where(c => Bucket(c) == "pass").Select(c => JsonRead.Str(c["name"]))];
        }
        catch (Exception e) when (e is ReviewError or RunTimeoutException or JsonException)
        {
            return; // not read: the next green round removes them
        }

        CiInfraRecord.Forget(root, passed);
    }

    /// <summary><c>failed_logs</c>: the tail of the log of each failed build, in <paramref name="budget"/> characters.</summary>
    public static string FailedLogs(IReviewRunner r, IEnumerable<JsonObject> failed, int budget = 3000)
    {
        var parts = new List<string>();
        var seen = new HashSet<string>();
        foreach (var c in failed)
        {
            var m = Ci.RunUrlRegex().Match(JsonRead.Str(JsonRead.Or(c["link"], JsonValue.Create(string.Empty))));
            if (!m.Success || !seen.Add(m.Groups[1].Value))
            {
                continue;
            }

            var p = r.GhRun(["run", "view", m.Groups[1].Value, "--log-failed"], check: false, timeout: 120);
            var log = p.Stdout.Length > 0 ? p.Stdout : p.Stderr;
            parts.Add($"## {JsonRead.Str(JsonRead.Or(c["workflow"], JsonValue.Create(string.Empty)))} / {JsonRead.Str(c["name"])}\n" + Tail(log, budget));
        }

        return Tail(string.Join("\n\n", parts), budget);
    }

    private static string Tail(string s, int n) => s.Length <= n ? s : s[^n..];

    private static string? Bucket(JsonObject c) => JsonRead.AsString(c["bucket"]);

    [GeneratedRegex(@"^.*\.y.*ml$", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex WorkflowName();
}

/// <summary>A build of <see cref="CiChecks.CiInfra"/>: the description for a human and the names of its failed jobs.</summary>
public sealed record InfraRun(string Text, IReadOnlyList<string> Jobs);

/// <summary>
/// <c>CiWatch</c>: the wait for the end of CI in a background thread while the reviewer works. The reviewer reads the diff
/// for 8–10 minutes and the build takes 5–10: one after the other is twice as long. The answer of the reviewer is posted
/// only when CI is green; otherwise the round ends as if the reviewer was not started.
/// </summary>
public sealed class CiWatch
{
    private readonly ManualResetEventSlim _stop = new(false);
    private readonly Func<string?, bool> _bad;

    /// <param name="bad">The CI outcome with which the answer of the reviewer is not needed.</param>
    /// <param name="sleep">Replaces the pause between reads; it must throw <see cref="WatchStopped"/> when stopped.</param>
    /// <param name="pollSeconds">The pause between reads.</param>
    public CiWatch(IReviewRunner r, long pr, double timeoutMin, List<JsonObject> checks, Func<string?, bool> bad,
        TimeProvider? clock = null, double pollSeconds = CiChecks.CiPollSeconds)
    {
        _bad = bad;
        new Thread(() => Run(r, pr, timeoutMin, checks, clock, pollSeconds)) { IsBackground = true }.Start();
    }

    public string? State { get; private set; }

    public List<JsonObject> Failed { get; private set; } = [];

    public Exception? Error { get; private set; }

    /// <summary>Set when the wait is over: with an outcome, an error or a stop.</summary>
    public ManualResetEventSlim Done { get; } = new(false);

    /// <summary><c>red</c>: CI has ended and not green: there is no use to wait for the reviewer.</summary>
    public bool Red() => Done.IsSet && (Error is not null || _bad(State));

    /// <summary><c>result</c>: waits for the end and gives the outcome, or throws the error of the wait.</summary>
    public (string State, List<JsonObject> Failed) Result()
    {
        Done.Wait();
        if (Error is not null)
        {
            ExceptionDispatchInfo.Capture(Error).Throw();
        }

        return (State is { Length: > 0 } s ? s : "none", Failed);
    }

    public void Stop() => _stop.Set();

    private void Run(IReviewRunner r, long pr, double timeoutMin, List<JsonObject> checks, TimeProvider? clock, double pollSeconds)
    {
        try
        {
            (State, Failed) = CiChecks.ChecksFinish(r, pr, timeoutMin, checks, Sleep, _ => { }, null, clock, pollSeconds);
        }
        catch (Exception e)
        {
            Error = e; // the error of the read is thrown by Result, in the main thread
        }
        finally
        {
            Done.Set();
        }
    }

    private void Sleep(TimeSpan span)
    {
        if (_stop.Wait(span))
        {
            throw new WatchStopped();
        }
    }
}
