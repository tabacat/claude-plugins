using System.Diagnostics;
using System.Text.Json.Nodes;
using Aiflow.Queue.Review;
using Aiflow.Tools;

namespace Aiflow.Queue.Tests.Review;

/// <summary>
/// <c>test_review.py</c> <c>Reviewer</c>: the opencode reviewer: its event stream, usage, the idle guard, the repair in
/// the same session, the continuation of the last round. Instead of opencode: <c>Aiflow.FakeOpencode</c> or scripted runs.
/// </summary>
[Collection(ProcessStateCollection.Name)]
public sealed class ReviewerTests : RussianTests
{
    private readonly TempProject _p = new();
    private readonly JsonObject _task;

    public ReviewerTests() =>
        _task = Probe.AddTask(_p.Store, "a", new JsonObject { ["state"] = "in_review", ["pr"] = 7 });

    public override void Dispose()
    {
        _p.Dispose();
        base.Dispose();
    }

    [Fact]
    public void UsageAndAnswerFromEvents()
    {
        var u = Reviewer.EventsUsage(Probe.Events());
        Assert.Equal([9457L, 194L, 1892L, 5L, 2L],
            new[] { "input", "output", "cache_read", "cache_write", "steps" }.Select(k => (long)u[k]!));
        Assert.Equal(0.002, (double)u["cost"]!, 9);
        Assert.Equal("ок", Py.Str(Reviewer.ExtractJson(Reviewer.EventsText(Probe.Events()))!["summary"]));
        Assert.StartsWith("{", Reviewer.EventsText([Probe.Text("черновик"), .. Probe.Slice(1)]), StringComparison.Ordinal);
        Assert.Equal("читает Import.cs", Reviewer.ToolNote(Probe.Events()[1]["part"] as JsonObject));
        Assert.Equal("выполняет gh pr diff 7", Reviewer.ToolNote(Json("""{"tool": "bash", "state": {"input": {"command": "gh pr diff 7"}}}""")));
    }

    [Fact]
    public void ReviewerReadsItsAttachedFoldersAndSeesWhatChangedAfterThePlan()
    {
        var design = Path.Combine(_p.Tmp, "design");
        var specs = Path.Combine(_p.Tmp, "specs");
        var worker = Path.Combine(_p.Tmp, "worker-only");
        foreach (var dir in new[] { design, specs, worker })
        {
            Directory.CreateDirectory(dir);
        }

        var cfg = new JsonObject
        {
            ["folders"] = new JsonArray(
                new JsonObject { ["path"] = design, ["label"] = "UI", ["description"] = "mockups", ["roles"] = new JsonArray("reviewer") },
                new JsonObject { ["path"] = specs, ["label"] = "Specs", ["roles"] = new JsonArray("planner", "reviewer") },
                new JsonObject { ["path"] = worker, ["label"] = "Data", ["roles"] = new JsonArray("worker") }),
        };
        var task = new JsonObject
        {
            [TaskKeys.FolderTimes] = new JsonObject
            {
                [AttachedFolders.Norm(design)] = "2000-01-01T00:00:00+00:00",
                [AttachedFolders.Norm(specs)] = AttachedFolders.Scan(specs).Modified,
            },
        };

        var folders = Reviewer.Folders(cfg, task);
        Assert.Equal([design, specs], folders.Dirs);
        Assert.Contains($"- UI — {design} (read-only): mockups — changed after the plan", folders.Block, StringComparison.Ordinal);
        Assert.Contains($"- Specs — {specs} (read-only)\n", folders.Block + "\n", StringComparison.Ordinal);
        Assert.DoesNotContain(worker, folders.Block, StringComparison.Ordinal);

        var permission = Reviewer.Permission(folders.Dirs);
        var outside = permission["external_directory"]!.AsObject();
        var slashed = design.Replace('\\', '/');
        Assert.Equal("allow", Py.Str(outside[slashed]));
        Assert.Equal("allow", Py.Str(outside[slashed + "/**"]));
        Assert.Equal("deny", Py.Str(permission["edit"])); // it still only reads
        Assert.False(Reviewer.Permission().ContainsKey("external_directory"));
    }

    [Fact]
    public void ReviewerRunGetsTheFoldersOfTheRoundInItsOpencodeConfig()
    {
        var design = Directory.CreateDirectory(Path.Combine(_p.Tmp, "design")).FullName;
        var ctx = Context();
        ctx.Folders = [design];
        JsonNode? seen = null;
        var s = new Scripted(Probe.Events());
        StreamEventsCall stream = (cmd, env, cwd, input, timeout, idle, onEvent, cancel) =>
        {
            // the config is in the temporary folder of the call: read it while the run goes
            seen = PyJson.Parse(File.ReadAllText(env!["OPENCODE_CONFIG"]));
            return s.Stream(cmd, env, cwd, input, timeout, idle, onEvent, cancel);
        };

        var data = Reviewer.CallReviewer(new FakeRunner(_p.Tmp), ctx, 7, 1, 5, "m/x", "brief", Tmp(), stream: stream,
            templates: FakeOpencode.Templates);
        Assert.Equal("ок", Py.Str(data["summary"]));
        var outside = seen!["agent"]!["aiflow-reviewer"]!["permission"]!["external_directory"]!.AsObject();
        var slashed = design.Replace('\\', '/');
        Assert.Equal([slashed, slashed + "/**"], outside.Select(kv => kv.Key));
        Assert.All(outside, kv => Assert.Equal("allow", Py.Str(kv.Value)));
    }

    [Fact]
    public void StreamReadsEventsAsTheyCome()
    {
        var seen = new List<JsonObject>();
        var cmd = FakeOpencode.Command(_p.Tmp, ["out not json", .. FakeOpencode.Out(Probe.Events())]);
        var result = ReviewerProcess.StreamEvents(cmd, null, _p.Tmp, "brief", 60, 30, seen.Add);
        Assert.Equal(0, result.Code);
        Assert.Equal(Probe.Events().Select(e => Py.Str(e["type"])), result.Events.Select(e => Py.Str(e["type"])));
        Assert.Equal(Probe.Events().Count, seen.Count);
        Assert.Equal("not json", result.Other);
    }

    [Fact]
    public void SilentReviewerIsStoppedEarly()
    {
        var cmd = FakeOpencode.Command(_p.Tmp, [.. FakeOpencode.Out(Probe.Slice(0, 2)), "sleep 120"]);
        var watch = Stopwatch.StartNew();
        Assert.Throws<ReviewerStalled>(() => ReviewerProcess.StreamEvents(cmd, null, _p.Tmp, string.Empty, 600, 2));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(40));
    }

    [Fact]
    public void ReviewerIsStoppedWhenItsAnswerIsNotNeeded()
    {
        var cmd = FakeOpencode.Command(_p.Tmp, [.. FakeOpencode.Out(Probe.Slice(0, 2)), "sleep 120"]);
        var watch = Stopwatch.StartNew();
        Assert.Throws<ReviewCancelled>(() => ReviewerProcess.StreamEvents(cmd, null, _p.Tmp, string.Empty, 600, 300,
            cancel: () => watch.Elapsed > TimeSpan.FromSeconds(1)));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(40));
    }

    [Fact]
    public void TotalTimeoutStillApplies()
    {
        var cmd = FakeOpencode.Command(_p.Tmp, """every 0.2 {"type": "step_start", "part": {}}""");
        Assert.Throws<RunTimeoutException>(() => ReviewerProcess.StreamEvents(cmd, null, _p.Tmp, string.Empty, 2, 30));
    }

    [Fact]
    public void RoundRecordsUsageSessionAndPhase()
    {
        var ctx = Context();
        var phases = new List<(string? Phase, JsonObject Detail)>();
        ctx.OnPhase = (phase, detail) => phases.Add((phase, (JsonObject)detail.DeepClone()));
        var fake = FakeOpencode.Command(_p.Tmp, [.. FakeOpencode.Out(Probe.Events())]);
        var r = new FakeRunner(_p.Tmp);

        // instead of "opencode run …" the fake runs; the rest (pipes, environment) is as in life
        StreamEventsCall stream = (cmd, env, cwd, input, timeout, idle, onEvent, cancel) =>
            ReviewerProcess.StreamEvents(fake, env, cwd, input, timeout, idle, onEvent, cancel);
        var data = Reviewer.CallReviewer(r, ctx, 7, 1, 5, "opencode-go/deepseek", "brief", Tmp(), stream: stream,
            templates: FakeOpencode.Templates);
        Assert.Equal("ок", Py.Str(data["summary"]));
        var runs = Usage.ReviewerRuns(_p.Store, "a");
        Assert.Single(runs);
        Assert.Equal(("ses_test1", 1L, "opencode-go/deepseek", 9457L),
            (Py.Str(runs[0]["session"]), (long)runs[0]["round"]!, Py.Str(runs[0]["model"]), (long)runs[0]["input"]!));
        Assert.Equal(0.002, (double)runs[0]["cost"]!, 9);
        Assert.Equal("читает Import.cs", Py.Str(phases[0].Detail["doing"]));
        Assert.Equal(2L, (long)phases[^1].Detail["steps"]!);
        var usage = Usage.ReviewerUsage(_p.Store, "a")!;
        Assert.Equal("reviewer", Py.Str(usage["role"]));
        Assert.Equal(0.002, (double)usage["models"]!["opencode-go/deepseek"]!["reported_cost"]!, 9);
    }

    [Fact]
    public void TurnThatEndedOnARejectedToolIsRepairedInTheSameSession()
    {
        // a model worked several steps, its last tool call was refused, and there was no text
        var s = new Scripted(Probe.Slice(0, 3), Probe.Slice(3));
        var data = Call(s, 1, "m/x", "brief");
        Assert.Equal("ок", Py.Str(data["summary"]));
        Assert.Equal(2, s.Calls.Count);
        Assert.Equal("brief", s.Calls[0].Input);
        var second = s.Calls[1].Cmd.ToList();
        Assert.Equal("ses_test1", second[second.IndexOf("--session") + 1]);
        Assert.Equal(string.Empty, s.Calls[1].Input); // the brief is not sent again: it is in the session already
        Assert.Contains("Do not start the review again", second[2], StringComparison.Ordinal);
        Assert.Contains("rejected", second[2], StringComparison.Ordinal);
        var runs = Usage.ReviewerRuns(_p.Store, "a");
        Assert.Equal([false, true], runs.Select(x => Py.Truthy(x["repair"]))); // the repair's usage is recorded too
    }

    [Fact]
    public void NextRoundContinuesTheSessionOfTheLastOne()
    {
        // each round went in a new session and read the PR from the start: 58 steps, then 52
        var s = new Scripted(Probe.Events());
        var data = Call(s, 2, "m/x", "full brief", ("ses_round1", "what changed"));
        Assert.Equal("ок", Py.Str(data["summary"]));
        Assert.Single(s.Calls);
        var cmd = s.Calls[0].Cmd.ToList();
        Assert.Equal("ses_round1", cmd[cmd.IndexOf("--session") + 1]);
        Assert.DoesNotContain("--title", cmd); // the session has a title already
        Assert.Contains("Continue the review of pull request #7: round 2 of 5", cmd[2], StringComparison.Ordinal);
        Assert.Equal("what changed", s.Calls[0].Input); // the full brief does not go to its own session
        Assert.True(Py.Truthy(Usage.ReviewerRuns(_p.Store, "a")[0]["resumed"]));
    }

    [Fact]
    public void LostSessionFallsBackToANewOneWithTheFullBrief()
    {
        var s = new Scripted([], Probe.Events())
        {
            Before = cmd => cmd.Contains("--session")
                ? new StreamResult(1, [], string.Empty, "Error: Session not found")
                : null,
        };
        var data = Call(s, 2, "m/x", "full brief", ("ses_gone", "what changed"));
        Assert.Equal("ок", Py.Str(data["summary"]));
        var fresh = s.Calls[1];
        Assert.DoesNotContain("--session", fresh.Cmd);
        Assert.DoesNotContain("--pure", fresh.Cmd); // no session is not a failure of the opencode plugins
        Assert.Contains("--title", fresh.Cmd);
        Assert.Equal("full brief", fresh.Input);
    }

    [Fact]
    public void StalledContinuationFallsBackToANewSession()
    {
        // the continuation was silent for 5 minutes, the review failed, and each retry continued the same session
        var s = new Scripted([], Probe.Events())
        {
            Before = cmd => cmd.Contains("--session")
                ? throw new ReviewerStalled("ревьюер opencode молчит 5 мин и был остановлен")
                : null,
        };
        var data = Call(s, 2, "m/x", "full brief", ("ses_stuck", "what changed"));
        Assert.Equal("ок", Py.Str(data["summary"]));
        Assert.Equal(2, s.Calls.Count);
        Assert.DoesNotContain("--session", s.Calls[1].Cmd);
        Assert.Equal("full brief", s.Calls[1].Input);
    }

    [Fact]
    public void SessionIsContinuedFromItsOwnDirectory()
    {
        // the last round was started from a subfolder, and its continuation from the root was silent
        var tmp = _p.Tmp;
        var listing = PyJson.Line(new JsonArray(
            new JsonObject { ["id"] = "ses_sub", ["directory"] = Path.Combine(tmp, "frontend") },
            new JsonObject { ["id"] = "ses_here", ["directory"] = tmp },
            new JsonObject { ["id"] = "ses_away", ["directory"] = Path.Combine(Path.GetDirectoryName(tmp)!, "elsewhere") }));
        Directory.CreateDirectory(Path.Combine(tmp, "frontend"));
        foreach (var (sid, continued, cwd) in new[]
        {
            ("ses_sub", true, Path.Combine(tmp, "frontend")), ("ses_here", true, tmp), ("ses_away", false, tmp),
        })
        {
            var s = new Scripted(Probe.Events());
            var r = new FakeRunner(tmp, cmd => new ProcessResult(cmd, 0, listing, string.Empty));
            Call(s, 2, "m/x", "full brief", (sid, "what changed"), r);
            Assert.Equal(continued, s.Calls[0].Cmd.Contains("--session"));
            Assert.True(Reviewer.SameDir(s.Calls[^1].Cwd, cwd), sid);
            if (!continued)
            {
                Assert.Equal("full brief", s.Calls[0].Input);
            }
        }
    }

    [Fact]
    public void ReviewerWorksFromTheTopOfTheWorkingCopy()
    {
        // the worker started aiflow review from frontend/app, and the session of the reviewer was kept there
        var repo = Path.Combine(_p.Tmp, "work");
        Directory.CreateDirectory(Path.Combine(repo, "frontend", "app"));
        Assert.Equal(0, ProcessRunner.Start(["git", "init", "-q", repo]).ExitCode);
        Assert.True(Reviewer.SameDir(Reviewer.WorkTop(Path.Combine(repo, "frontend", "app")), repo));
        var outside = Directory.CreateTempSubdirectory("aiflow-no-git-").FullName;
        try
        {
            Assert.Equal(outside, Reviewer.WorkTop(outside)); // not git: the folder itself
        }
        finally
        {
            Directory.Delete(outside, true);
        }
    }

    [Fact]
    public void ReplyInTheWrongFormIsRepairedToo()
    {
        var prose = new List<JsonObject> { Probe.Events()[0], Probe.Text("Замечаний нет, всё хорошо."), Probe.Events()[5] };
        var s = new Scripted(prose, Probe.Slice(3));
        Assert.Equal("[]", PyJson.Line(Call(s, 1, "m/x", "brief")["comments"]));
        Assert.Contains("not one JSON object", s.Calls[1].Cmd[2], StringComparison.Ordinal);
    }

    [Fact]
    public void FailedRepairStartsANewAttemptAndTheLimitHolds()
    {
        var replies = Enumerable.Range(0, 2 * Reviewer.ParseAttempts)
            .Select(_ => new List<JsonObject> { Probe.Events()[0], Probe.Text("не JSON"), Probe.Events()[5] })
            .ToArray();
        var s = new Scripted(replies);
        var e = Assert.Throws<ReviewError>(() => Call(s, 1, string.Empty, "brief"));
        Assert.Contains("не вернул валидный JSON", e.Message, StringComparison.Ordinal);
        Assert.Equal(2 * Reviewer.ParseAttempts, s.Calls.Count);
        Assert.Equal(Enumerable.Range(0, Reviewer.ParseAttempts).SelectMany(_ => new[] { false, true }),
            s.Calls.Select(c => c.Cmd.Contains("--session")));
    }

    [Fact]
    public void OtherNamesOfTheSameKeysAreAccepted()
    {
        // a reply from life: findings instead of comments, issue instead of text, an own severity
        var reply = Json("""{"summary": "s", "findings": [{"severity": "must", "file": "a.sh", "line": 3, "issue": "сломано"}]}""");
        var (verdict, comments, _) = ReviewPublish.Normalize(Reviewer.CoerceReply(reply, "comments")!, false);
        Assert.Equal("changes", verdict);
        Assert.Equal("""[{"severity": "blocking", "file": "a.sh", "line": 3, "text": "сломано"}]""", PyJson.Line(new JsonArray([.. comments])));
        var plan = Reviewer.CoerceReply(Json("""{"comments": [{"severity": "advice", "message": "уточнить"}]}"""), "findings")!;
        Assert.Equal("уточнить", Py.Str(PlanReview.NormalizePlan(plan).Findings[0]["text"]));
    }

    // test_review.py Pieces
    [Fact]
    public void UnknownSeverityIsBlocking()
    {
        var (verdict, cs, _) = ReviewPublish.Normalize(Json("""{"comments": [{"severity": "wat", "text": "x"}]}"""), false);
        Assert.Equal(("changes", "blocking"), (verdict, Py.Str(cs[0]["severity"])));
        Assert.Equal("changes", ReviewPublish.Normalize(Json("""{"comments": []}"""), true).Verdict); // a big diff without the confirmation that it was read
        Assert.Equal("approve", ReviewPublish.Normalize(Json("""{"comments": [], "diff_fully_read": true}"""), true).Verdict);
    }

    [Fact]
    public void ReplyWithoutAListOfCommentsIsNotAnApproval()
    {
        Assert.Null(Reviewer.CoerceReply(Json("""{"summary": "всё хорошо"}"""), "comments"));
        Assert.Null(Reviewer.CoerceReply(Json("""{"comments": "нет"}"""), "comments"));
        Assert.Null(Reviewer.CoerceReply(null, "comments"));
        Assert.Equal("""{"comments": []}""", PyJson.Line(Reviewer.CoerceReply(Json("""{"comments": []}"""), "comments")));
    }

    // test_opencode2.py Events
    [Fact]
    public void ToolNoteOfAnOpencode2PathIsItsName() =>
        Assert.EndsWith("app.py", Reviewer.ToolNote(Json("""{"tool": "read", "state": {"input": {"path": "C:\\repo\\src\\app.py"}}}""")),
            StringComparison.Ordinal);

    [Fact]
    public void FailureNamesTheEventError()
    {
        var ev = Json("""{"type": "error", "error": {"type": "unknown", "message": "Agent not found: \"aiflow-reviewer\""}}""");
        Assert.Contains("Agent not found", Reviewer.ReviewerFailure(new FakeRunner(_p.Tmp), string.Empty, [ev]), StringComparison.Ordinal);
    }

    // test_gh_account.py Reviewer: gh inside the reviewer (gh pr view, gh pr diff) acts as the project's account
    [Fact]
    public void ReviewerGhActsAsTheProjectAccount()
    {
        PyJson.Write(Path.Combine(_p.Root, ".aiflow", "config.json"), new JsonObject { ["gh_account"] = "anon-cat" });
        Assert.Equal("tok-anon-cat", ReviewerEnv()["GH_TOKEN"]);
    }

    [Fact]
    public void ReviewerGhWithoutAnAccountIsUntouched()
    {
        PyJson.Write(Path.Combine(_p.Root, ".aiflow", "config.json"), new JsonObject());
        Assert.False(ReviewerEnv().ContainsKey("GH_TOKEN"));
    }

    private Dictionary<string, string> ReviewerEnv()
    {
        var saved = Environment.GetEnvironmentVariable("GH_TOKEN");
        Environment.SetEnvironmentVariable("GH_TOKEN", "bot");
        try
        {
            var r = new ReviewRunner("gh", "opencode", null, _p.Root);
            return Reviewer.ReviewerConfig(r, Tmp(), templates: FakeOpencode.Templates, token: login => $"tok-{login}");
        }
        finally
        {
            Environment.SetEnvironmentVariable("GH_TOKEN", saved);
        }
    }

    private static JsonObject Json(string text) => (JsonObject)PyJson.Parse(text)!;

    private ReviewContext Context() => new() { Root = _p.Root, Task = _task, Pr = 7, Round = 1 };

    private string Tmp() => Directory.CreateDirectory(Path.Combine(_p.Tmp, "call-" + Guid.NewGuid().ToString("N"))).FullName;

    private JsonObject Call(Scripted s, long rnd, string model, string brief, (string, string)? resume = null, FakeRunner? r = null) =>
        Reviewer.CallReviewer(r ?? new FakeRunner(_p.Tmp), Context(), 7, rnd, 5, model, brief, Tmp(), resume: resume,
            stream: s.Stream, templates: FakeOpencode.Templates);
}
