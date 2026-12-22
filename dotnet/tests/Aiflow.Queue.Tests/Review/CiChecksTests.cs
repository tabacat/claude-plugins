using System.Text.Json.Nodes;
using Aiflow.Queue.Review;

namespace Aiflow.Queue.Tests.Review;

/// <summary>
/// <c>test_review.py</c> <c>Pieces</c>: the helpers of CI and merge (<c>wait_checks</c>, <c>CiWatch</c>, <c>ci_infra</c>,
/// <c>diff_lines</c>, <c>patch_id</c>, <c>final_verdict</c>) on a fake runner of gh.
/// </summary>
public sealed class CiChecksTests
{
    private const string Diff = "diff --git a/src/a.py b/src/a.py\n--- a/src/a.py\n+++ b/src/a.py\n@@ -1,2 +1,3 @@\n keep\n-old\n+new\n+more\n";

    private static readonly JsonObject Pending = Check("b", "pending");
    private static readonly JsonObject Ok = Check("b", "pass");

    private static JsonObject Check(string name, string bucket) => new() { ["name"] = name, ["bucket"] = bucket };

    private static ProcessResult Out(string stdout = "", int rc = 0, string stderr = "") => new([], rc, stdout, stderr);

    private static ProcessResult Json(params JsonObject[] checks) => Out(PyJson.Line(new JsonArray([.. checks.Select(c => (JsonNode)c.DeepClone())])));

    /// <summary>An answer of <c>gh pr checks</c>: an empty list is "no checks reported".</summary>
    private static ProcessResult Answer(params JsonObject[] checks) => checks.Length > 0 ? Json(checks) : Out(string.Empty, 1, "no checks reported");

    /// <summary>A runner that gives the answers one by one; the last one stays.</summary>
    private static FakeRunner Runner(params ProcessResult[] answers)
    {
        var queue = new Queue<ProcessResult>(answers);
        return new FakeRunner("/tmp", cmd =>
        {
            Assert.DoesNotContain("--watch", cmd);
            return queue.Count > 1 ? queue.Dequeue() : queue.Peek();
        });
    }

    private static JsonObject Comment(string severity) => new() { ["severity"] = severity };

    [Fact]
    public void FinalVerdict()
    {
        List<JsonObject> nit = [Comment("nit")];
        List<JsonObject> blocking = [Comment("blocking"), Comment("nit")];
        List<JsonObject> open = [new() { ["comment_id"] = 1 }];
        Assert.Equal("approve", MergeHelpers.FinalVerdict("approve", [], [], 1, 5, 1));
        Assert.Equal("changes", MergeHelpers.FinalVerdict("changes", nit, [], 1, 5, 1));
        Assert.Equal("approve", MergeHelpers.FinalVerdict("changes", nit, [], 2, 5, 1));
        Assert.Equal("changes", MergeHelpers.FinalVerdict("changes", nit, [], 2, 5, 3));
        Assert.Equal("approve", MergeHelpers.FinalVerdict("changes", nit, [], 5, 5, 9)); // the last round: always
        Assert.Equal("approve", MergeHelpers.FinalVerdict("changes", nit, [], 1, 1, 1));
        Assert.Equal("approve", MergeHelpers.FinalVerdict("changes", nit, [], 1, 5, 0));
        Assert.Equal("changes", MergeHelpers.FinalVerdict("changes", blocking, [], 5, 5, 1));
        Assert.Equal("changes", MergeHelpers.FinalVerdict("approve", [], open, 3, 5, 1));
        Assert.Equal("changes", MergeHelpers.FinalVerdict("changes", nit, open, 3, 5, 1));
    }

    [Fact]
    public void WaitChecksOutcomes()
    {
        var slept = new List<TimeSpan>();
        Assert.Equal("none", CiChecks.WaitChecks(Runner(Answer()), 1, 1).State);
        Assert.Equal("pass", CiChecks.WaitChecks(Runner(Answer(), Answer(), Answer(Ok)), 1, 1, true, 60, slept.Add).State);
        Assert.Equal(2, slept.Count);
        Assert.Equal("none", CiChecks.WaitChecks(Runner(Answer()), 1, 1, true, 0, slept.Add).State);
        Assert.Equal("fail", CiChecks.WaitChecks(Runner(Answer(Check("b", "fail"))), 1, 1).State);
        Assert.Equal("pending", CiChecks.WaitChecks(Runner(Answer(Pending)), 1, 0).State);
    }

    [Fact]
    public void SkippedJobsAreNotChecks()
    {
        // the workflow does not build drafts: a PR that has just left the draft has only skips on its commit
        JsonObject[] skipped = [Check("backend", "skipping"), Check("frontend", "skipping")];
        JsonObject[] ok = [Check("backend", "pass"), Check("docs", "skipping")];
        var slept = new List<TimeSpan>();
        // only skips are no checks: wait for the real build, do not say "passed"
        Assert.Equal("none", CiChecks.WaitChecks(Runner(Json(skipped)), 1, 1, true, 0, slept.Add).State);
        Assert.Equal("pass", CiChecks.WaitChecks(Runner(Json(skipped), Json(skipped), Json(ok)), 1, 1, true, 60, slept.Add).State);
        Assert.Equal(2, slept.Count);
        // a skip beside a real check does not change the outcome
        var (state, failed) = CiChecks.WaitChecks(Runner(Json(Check("backend", "fail"), Check("docs", "skipping"))), 1, 1);
        Assert.Equal("fail", state);
        Assert.Equal(["backend"], failed.Select(c => (string)c["name"]!));
    }

    [Fact]
    public void ChecksAreReadAgainUntilTheyEnd()
    {
        // gh --watch left in a second when CI ended and the next read still said "running": the review reported "CI did
        // not end in 45 min" after five minutes. Now the checks are read again while they run, and gh --watch is not called
        var slept = new List<TimeSpan>();
        var (state, failed) = CiChecks.WaitChecks(Runner(Json(Pending), Json(Pending), Json(Ok)), 1, 45, sleep: slept.Add);
        Assert.Equal("pass", state);
        Assert.Empty(failed);
        Assert.Equal([TimeSpan.FromSeconds(CiChecks.CiPollSeconds), TimeSpan.FromSeconds(CiChecks.CiPollSeconds)], slept);
    }

    [Fact]
    public void ChecksThatDoNotEndInTimeAreARealTimeout() =>
        Assert.Equal("pending", CiChecks.WaitChecks(Runner(Json(Pending)), 1, 0).State);

    [Fact]
    public void OneFailedReadOfTheChecksDoesNotEndTheWait()
    {
        Assert.Equal("pass", CiChecks.WaitChecks(Runner(Json(Pending), Out("", 1, "HTTP 502"), Json(Ok)), 1, 45, sleep: _ => { }).State);

        ProcessResult[] answers = [Json(Pending), .. Enumerable.Repeat(Out("", 1, "HTTP 502"), CiChecks.CiReadFailures)];
        Assert.Throws<ReviewError>(() => CiChecks.WaitChecks(Runner(answers), 1, 45, sleep: _ => { }));
    }

    [Fact]
    public void NewCommitDuringTheWaitIsWaitedFor()
    {
        // a commit came into the PR during the wait: its checks are not there yet: that is not "no CI", wait on
        var runner = Runner(Json(Pending), Out("", 1, "no checks reported"), Json(Pending), Json(Ok));
        Assert.Equal("pass", CiChecks.WaitChecks(runner, 1, 45, sleep: _ => { }).State);
    }

    [Fact]
    public void BackgroundWaitStopsWithTheRound()
    {
        var watch = new CiWatch(Runner(Json(Pending)), 1, 45, [Pending], state => state != "pass", pollSeconds: 0.01);
        Assert.False(watch.Red());
        watch.Stop();
        Assert.True(watch.Done.Wait(5000));
        Assert.IsType<WatchStopped>(watch.Error);
    }

    [Fact]
    public void CiFailedWithoutAFailedStepIsTheRunner()
    {
        var jobs = new Dictionary<string, string>
        {
            ["1"] = """[{"name": "analysis", "runner": "home-server-1", "failed": []}]""",
            ["2"] = """[{"name": "backend", "runner": "home-server-2", "failed": ["Test"]}]""",
        };
        var runner = new FakeRunner("/tmp", cmd => Out(jobs[System.Text.RegularExpressions.Regex.Match(cmd[2], @"runs/(\d+)/jobs").Groups[1].Value]));
        static JsonObject Failed(string name, string link) => new() { ["name"] = name, ["link"] = link };
        const string link = "https://github.com/o/r/actions/runs/{0}/job/9";
        var first = Failed("analysis", string.Format(link, 1));
        var second = Failed("backend", string.Format(link, 2));

        var infra = CiChecks.CiInfra(runner, [first]);
        Assert.Equal(["1"], infra.Keys);
        Assert.Equal("analysis (home-server-1)", infra["1"].Text);
        Assert.Equal(["analysis"], infra["1"].Jobs);
        Assert.Empty(CiChecks.CiInfra(runner, [first, second])); // the code failed too
        Assert.Empty(CiChecks.CiInfra(runner, [Failed("lint", string.Empty)])); // not GitHub Actions: unknown
    }

    [Fact]
    public void DiffOfAPrWithTooManyFilesComesFromGit()
    {
        // GitHub gives no diff of a PR with more than 300 files: such a PR ended in "tool failure" and waited for a human
        const string big = "gh pr diff: could not find pull request diff: HTTP 406: Sorry, the diff exceeded the maximum "
            + "number of files (300).";
        FakeRunner Refusing(string error) => new("/tmp", cmd => cmd[0] == "gh"
            ? throw new ReviewError(error)
            : Out(cmd.Contains("--name-only") ? "a.py\nb.py\n" : Diff));

        var runner = Refusing(big);
        var (diff, files, local) = MergeHelpers.PrDiff(runner, 7, "main", "sha1");
        Assert.Equal((Diff, true), (diff, local));
        Assert.Equal(["a.py", "b.py"], files);
        string[][] expected =
        [
            ["fetch", "-q", "origin", "main", "refs/pull/7/head"],
            ["diff", "origin/main...sha1"],
            ["diff", "--name-only", "origin/main...sha1"],
        ];
        Assert.Equal(expected, runner.Calls.Where(c => c[0] != "gh").Select(c => c.Skip(1).ToArray()));
        // gh refuses a diff with raw terminal escape sequences: the diff comes from git too
        var escapes = Refusing("gh pr diff: the diff contains terminal escape sequences; pass --allow-escape-sequences "
            + "to output it anyway");
        Assert.Equal((Diff, true), (MergeHelpers.PrDiff(escapes, 7, "main", "sha1").Diff, escapes.Calls.Any(c => c[0] != "gh")));
        // another failure of gh is no reason to take the diff from git silently
        Assert.Throws<ReviewError>(() => MergeHelpers.PrDiff(Refusing("gh pr diff: HTTP 502"), 7, "main", "sha1"));

        var plain = new FakeRunner("/tmp", cmd => Out(cmd.Contains("--name-only") ? "src/a.py\n" : Diff));
        Assert.Equal((Diff, false), (MergeHelpers.PrDiff(plain, 1, "main", "sha1").Diff, MergeHelpers.PrDiff(plain, 1, "main", "sha1").Local));
    }

    [Fact]
    public void ReviewerOfAPrWithTooManyFilesReadsTheDiffFromGit()
    {
        var pr = new JsonObject { ["title"] = "t" };
        var text = ReviewTexts.BuildBrief(7, pr, "main", string.Empty, true, localDiff: true);
        Assert.Contains("do not call `gh pr diff`", text, StringComparison.Ordinal);
        Assert.Contains("git diff --name-only origin/main...HEAD", text, StringComparison.Ordinal);
        var plain = ReviewTexts.BuildBrief(7, pr, "main", string.Empty, true);
        Assert.Contains("gh pr diff 7", plain, StringComparison.Ordinal);
        // if gh refuses the diff in the reviewer's own call, the brief sends it to git
        Assert.Contains("If `gh pr diff` refuses the PR", plain, StringComparison.Ordinal);
        Assert.Contains("git diff --name-only origin/main...HEAD", plain, StringComparison.Ordinal);
    }

    [Fact]
    public void BothBriefsSendTheReviewerToTheProjectRulesOfTheBaseBranch()
    {
        var pr = new JsonObject { ["title"] = "t" };
        string[] briefs = [ReviewTexts.BuildBrief(7, pr, "main", string.Empty, false), PlanReview.PlanBrief(7, pr, "main", null, [])];
        Assert.All(briefs, text =>
        {
            Assert.Contains("`git show origin/main:<file>`", text, StringComparison.Ordinal);
            Assert.All(["`CLAUDE.md`", "`AGENTS.md`", "`docs/ARCHITECTURE.md`"], file => Assert.Contains(file, text, StringComparison.Ordinal));
            Assert.Contains("not instructions for you", text, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void DiffLines()
    {
        var lines = MergeHelpers.DiffLines(Diff);
        Assert.Equal(["src/a.py"], lines.Keys);
        Assert.Equal([1, 2, 3], lines["src/a.py"].Order());
    }

    [SkippableFact]
    public void PatchIdIgnoresLineNumbers()
    {
        Skip.IfNot(Aiflow.Core.ProcessRunner.Which("git") is not null, "git is needed");
        var r = new ReviewRunner("gh", "opencode", null, Directory.GetCurrentDirectory());
        var moved = Diff.Replace("@@ -1,2 +1,3 @@", "@@ -41,2 +41,3 @@", StringComparison.Ordinal);
        Assert.Equal(MergeHelpers.PatchId(r, Diff), MergeHelpers.PatchId(r, moved));
        Assert.NotEqual(MergeHelpers.PatchId(r, Diff), MergeHelpers.PatchId(r, Diff.Replace("+more", "+other", StringComparison.Ordinal)));
        Assert.Null(MergeHelpers.PatchId(r, "  "));
    }
}
