using System.Diagnostics;
using System.Text.Json.Nodes;
using Aiflow.Core.CliTools;
using Aiflow.Queue.Review;
using Aiflow.Tools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Queue.Tests.Review;

/// <summary>
/// The opencode reviewer in a holder session: its fixed launch, usage, the idle guard, the answers to its asks, the
/// repair in the same session, the continuation of the last round. Instead of the holder: <see cref="FakeAgentCli"/>;
/// the event stream of a one-shot run: <c>Aiflow.FakeOpencode</c>.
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
        Assert.Equal("ок", JsonRead.Str(Reviewer.ExtractJson(Reviewer.EventsText(Probe.Events()))!["summary"]));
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
        Assert.Equal("allow", JsonRead.Str(outside[slashed]));
        Assert.Equal("allow", JsonRead.Str(outside[slashed + "/**"]));
        Assert.Equal("deny", JsonRead.Str(permission["edit"])); // it still only reads
        Assert.False(Reviewer.Permission().ContainsKey("external_directory"));
    }

    [Fact]
    public void ReviewerSessionGetsAFixedLaunchWithTheFoldersOfTheRound()
    {
        var design = Directory.CreateDirectory(Path.Combine(_p.Tmp, "design")).FullName;
        var fake = Fake();
        var ctx = Context();
        ctx.Folders = [design];
        var data = Hosted(fake, 1, "m/x", "brief", ctx: ctx);
        Assert.Equal("ок", JsonRead.Str(data["summary"]));

        var turn = fake.Turns[0];
        var sid = JsonRead.Str(turn["sid"]);
        Assert.StartsWith("Review pull request #7, round 1 of 5", JsonRead.Str(turn["prompt"]), StringComparison.Ordinal);
        Assert.EndsWith("\n\nbrief", JsonRead.Str(turn["prompt"]), StringComparison.Ordinal); // the brief goes in the same message
        var launch = turn["launch"]!.AsObject();
        Assert.Equal(("aiflow-reviewer", "m/x"), (JsonRead.Str(launch["agent"]), JsonRead.Str(launch["model"])));
        var config = (JsonObject)AiflowJson.Parse(File.ReadAllText(JsonRead.Str(launch["env"]!["OPENCODE_CONFIG"])))!;
        var agent = config["agent"]!["aiflow-reviewer"]!.AsObject();
        Assert.Equal("deny", JsonRead.Str(agent["permission"]!["edit"])); // it only reads
        var outside = agent["permission"]!["external_directory"]!.AsObject();
        var slashed = design.Replace('\\', '/');
        Assert.Equal("allow", JsonRead.Str(outside[slashed]));
        Assert.Equal("allow", JsonRead.Str(outside[slashed + "/**"]));
        Assert.StartsWith("{file:", JsonRead.Str(agent["prompt"]), StringComparison.Ordinal);

        // the record is the reviewer's: a fixed launch, its role, never a session of a task
        var record = HostedSessions.Read(sid, _p.Home)!;
        Assert.True(JsonRead.Truthy(record["launch_fixed"]));
        Assert.Equal("reviewer", JsonRead.Str(record["role"]));
        Assert.DoesNotContain(fake.Cli.Sessions(), s => s.Key == sid || JsonRead.AsString(s.Value["sid"]) == sid);
        Assert.Equal(sid, ctx.ReviewerHostedSid);
    }

    [Fact]
    public void PlanReviewerHasItsOwnAgentAndRole()
    {
        var fake = Fake();
        fake.Reply = """{"summary": "ок", "findings": []}""";
        var ctx = Context();
        Reviewer.CallReviewer(new FakeRunner(_p.Tmp), ctx, 7, 1, 1, string.Empty, "brief", Tmp(), plan: true,
            templates: FakeOpencode.Templates, hosted: fake.Seams, sleep: _ => { });
        var sid = JsonRead.Str(fake.Turns[0]["sid"]);
        Assert.Equal("aiflow-plan-reviewer", JsonRead.Str(fake.Turns[0]["launch"]!["agent"]));
        Assert.Equal("plan_reviewer", JsonRead.Str(HostedSessions.Read(sid, _p.Home)!["role"]));
        Assert.Equal("plan", JsonRead.Str(Usage.ReviewerRuns(_p.Store, "a")[0]["kind"]));
    }

    [Fact]
    public void StreamReadsEventsAsTheyCome()
    {
        var seen = new List<JsonObject>();
        var cmd = FakeOpencode.Command(_p.Tmp, ["out not json", .. FakeOpencode.Out(Probe.Events())]);
        var result = ReviewerProcess.StreamEvents(cmd, null, _p.Tmp, "brief", 60, 30, seen.Add);
        Assert.Equal(0, result.Code);
        Assert.Equal(Probe.Events().Select(e => JsonRead.Str(e["type"])), result.Events.Select(e => JsonRead.Str(e["type"])));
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
        var fake = Fake();
        fake.KeepHolder = true; // the holder stays up after the turn: the verdict closes it
        var ctx = Context();
        var phases = new List<(string? Phase, JsonObject Detail)>();
        ctx.OnPhase = (phase, detail) => phases.Add((phase, (JsonObject)detail.DeepClone()));
        var data = Hosted(fake, 1, "opencode-go/deepseek", "brief", ctx: ctx);
        Assert.Equal("ок", JsonRead.Str(data["summary"]));

        var sid = JsonRead.Str(fake.Turns[0]["sid"]);
        var runs = Usage.ReviewerRuns(_p.Store, "a");
        Assert.Single(runs);
        // two steps: input without the cached part (600 + 400), output with the reasoning (150 + 100 + 50)
        Assert.Equal(("ses_" + sid, sid, 1L, "opencode-go/deepseek", 1000L, 300L, 200L, 2L),
            (JsonRead.Str(runs[0]["session"]), JsonRead.Str(runs[0]["hosted_sid"]), (long)runs[0]["round"]!, JsonRead.Str(runs[0]["model"]),
                (long)runs[0]["input"]!, (long)runs[0]["output"]!, (long)runs[0]["cache_read"]!, (long)runs[0]["steps"]!));
        Assert.Equal("ses_" + sid, ctx.ReviewerSession);
        var last = phases[^1].Detail;
        Assert.Equal(("reviewer", sid, 2L, "выполняет git status"),
            (phases[^1].Phase, JsonRead.Str(last["hosted_sid"]), (long)last["steps"]!, JsonRead.Str(last["doing"])));
        Assert.Equal("close", JsonRead.Str(fake.Channel[^1]["cmd"]));
        Assert.Empty(fake.Live);
        Assert.Equal("reviewer", JsonRead.Str(Usage.ReviewerUsage(_p.Store, "a")!["role"]));
    }

    [Fact]
    public void TurnThatEndedWithoutTheReplyIsRepairedInTheSameSession()
    {
        // a model worked several steps, its last tool call was refused, and there was no text
        var fake = Fake();
        fake.Replies.Enqueue(string.Empty);
        var data = Hosted(fake, 1, "m/x", "brief");
        Assert.Equal("ок", JsonRead.Str(data["summary"]));
        Assert.Equal(2, fake.Turns.Count);
        Assert.Equal(JsonRead.Str(fake.Turns[0]["sid"]), JsonRead.Str(fake.Turns[1]["sid"]));
        var second = JsonRead.Str(fake.Turns[1]["prompt"]);
        Assert.DoesNotContain("brief", second, StringComparison.Ordinal); // the brief is in the session already
        Assert.Contains("Do not start the review again", second, StringComparison.Ordinal);
        Assert.Contains("rejected", second, StringComparison.Ordinal);
        var runs = Usage.ReviewerRuns(_p.Store, "a");
        Assert.Equal([false, true], runs.Select(x => JsonRead.Truthy(x["repair"]))); // the repair's usage is recorded too
    }

    [Fact]
    public void NextRoundContinuesTheSessionOfTheLastOne()
    {
        // each round went in a new session and read the PR from the start: 58 steps, then 52
        var fake = Fake();
        Hosted(fake, 1, "m/x", "full brief");
        var first = JsonRead.Str(fake.Turns[0]["sid"]);

        var data = Hosted(fake, 2, "m/y", "full brief", (first, "what changed"));
        Assert.Equal("ок", JsonRead.Str(data["summary"]));
        Assert.Equal(2, fake.Turns.Count);
        Assert.Equal(first, JsonRead.Str(fake.Turns[1]["sid"]));
        var prompt = JsonRead.Str(fake.Turns[1]["prompt"]);
        Assert.StartsWith("Continue the review of pull request #7: round 2 of 5", prompt, StringComparison.Ordinal);
        Assert.EndsWith("what changed", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("full brief", prompt, StringComparison.Ordinal); // the full brief does not go to its own session
        Assert.Equal("m/y", JsonRead.Str(fake.Turns[1]["launch"]!["model"])); // the launch is made again for this round
        Assert.True(JsonRead.Truthy(Usage.ReviewerRuns(_p.Store, "a")[^1]["resumed"]));
        // the second round made no files of a session that never was
        var jobs = Path.GetDirectoryName(HostedSessions.JobDir(first, _p.Home))!;
        Assert.Equal([HostedSessions.JobDir(first, _p.Home)], Directory.GetDirectories(jobs, "*.job"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NextRoundDropsTheUnsentMessagesAndAStartOfTheLastOne(bool starting)
    {
        var fake = Fake();
        Hosted(fake, 1, "m/x", "full brief");
        var first = JsonRead.Str(fake.Turns[0]["sid"]);
        fake.Live.Add(4321);
        HostedSessions.Update(first, r =>
        {
            HolderStart.SetPending(r, [new PendingMessage("old", "of the last round", "queue")]);
            if (starting)
            {
                HolderStart.Claim(r, "old-start");
                r["starting"]!["pid"] = 4321;
                r["pid"] = 4321;
            }
        }, _p.Home);

        Hosted(fake, 2, "m/y", "full brief", (first, "what changed"));

        Assert.Equal((2, first), (fake.Turns.Count, JsonRead.Str(fake.Turns[1]["sid"])));
        Assert.DoesNotContain("of the last round", JsonRead.Str(fake.Turns[1]["prompt"]), StringComparison.Ordinal);
        Assert.Equal("m/y", JsonRead.Str(fake.Turns[1]["launch"]!["model"]));
        Assert.Equal(starting, fake.Killed.Contains(4321));
    }

    [Fact]
    public void BusyRecordOfTheLastRoundGivesANewSessionWithTheFullBrief()
    {
        var fake = Fake(FakeAgentCli.ShortLockWait);
        Hosted(fake, 1, "m/x", "full brief");
        var first = JsonRead.Str(fake.Turns[0]["sid"]);
        var gate = new FileLock(HostedSessions.RecordPath(first, _p.Home) + ".lock");
        Assert.True(gate.Acquire());

        var data = Hosted(fake, 2, "m/x", "full brief", (first, "what changed"));

        gate.Release();
        Assert.Equal("ок", JsonRead.Str(data["summary"]));
        Assert.NotEqual(first, JsonRead.Str(fake.Turns[1]["sid"]));
        Assert.EndsWith("full brief", JsonRead.Str(fake.Turns[1]["prompt"]), StringComparison.Ordinal);
    }

    [Fact]
    public void FilesOfTheReviewerOutliveTheRoundAndFollowTheNextOne()
    {
        var (before, after) = (Path.Combine(_p.Tmp, "design"), Path.Combine(_p.Tmp, "specs"));
        var fake = Fake();
        JsonObject Round(long rnd, string folder, (string, string)? resume)
        {
            var tmp = Tmp();
            var ctx = Context();
            ctx.Folders = [folder];
            Reviewer.CallReviewer(new FakeRunner(_p.Tmp), ctx, 7, rnd, 5, "m/x", "brief", tmp, resume: resume,
                templates: FakeOpencode.Templates, hosted: fake.Seams, sleep: _ => { });
            Directory.Delete(tmp, true); // as the round does at its end
            var path = JsonRead.Str(fake.Turns[^1]["launch"]!["env"]!["OPENCODE_CONFIG"]);
            var job = HostedSessions.JobDir(JsonRead.Str(fake.Turns[^1]["sid"]), _p.Home);
            Assert.Equal(job, Path.GetDirectoryName(path));
            Assert.True(File.Exists(Path.Combine(job, "aiflow-reviewer.md")));
            var config = (JsonObject)AiflowJson.Read(path)!;
            Assert.False(config.ContainsKey("permission")); // the config of a normal session allows edit and bash
            return config["agent"]!["aiflow-reviewer"]!["permission"]!["external_directory"]!.AsObject();
        }

        var first = Round(1, before, null);
        Assert.True(first.ContainsKey(before.Replace('\\', '/')));

        var second = Round(2, after, (JsonRead.Str(fake.Turns[0]["sid"]), "what changed"));
        Assert.Equal(JsonRead.Str(fake.Turns[0]["sid"]), JsonRead.Str(fake.Turns[1]["sid"]));
        Assert.True(second.ContainsKey(after.Replace('\\', '/')));
        Assert.False(second.ContainsKey(before.Replace('\\', '/')));
    }

    [Fact]
    public void AnyHolderCliWithAReviewerLaunchRunsTheRound()
    {
        var fake = Fake();
        var cli = new OtherHolderCli(_p.Root, fake.Seams, reviews: true);
        var ctx = Context();
        ctx.Tool = new ReviewerTool(cli.Tool, "Other", "/bin/other", "high", null);
        fake.Replies.Enqueue("I looked, it is fine.");

        var data = Reviewer.CallReviewer(new FakeRunner(_p.Tmp), ctx, 7, 1, 5, "m/x", "brief", Tmp(),
            stream: (_, _, _, _, _, _, _, _) => throw new InvalidOperationException("a one-shot run"),
            templates: FakeOpencode.Templates, sleep: _ => { }, holder: cli);

        Assert.Equal("ок", JsonRead.Str(data["summary"]));
        Assert.Equal(2, fake.Turns.Count); // the reply in text, then the repair in the same session
        var sid = JsonRead.Str(fake.Turns[0]["sid"]);
        Assert.Equal(cli.Tool, HostedSessions.ToolOf(sid));
        Assert.Equal((sid, "aiflow-reviewer"), (JsonRead.Str(fake.Turns[1]["sid"]), JsonRead.Str(fake.Turns[1]["launch"]!["agent"])));
        Assert.Equal(cli.Tool, JsonRead.Str(HostedSessions.Read(sid, _p.Home)!["tool"]));
        Assert.All(Usage.ReviewerRuns(_p.Store, "a"), run => Assert.Equal(sid, JsonRead.Str(run["hosted_sid"])));
    }

    [Fact]
    public void AcpReviewerRunsInAHolderAndARejectedCommandAddsNoMessage()
    {
        const string tool = CliCatalog.Qwen;
        var fake = new FakeAgentCli(tool, _p.Root, home: _p.Home) { Reply = Verdict, AskNext = "permission" };
        fake.Replies.Enqueue("I looked, it is fine.");
        var ctx = Context();
        ctx.Tool = new ReviewerTool(tool, tool, "/fake/bin/" + tool, string.Empty, null);

        var data = Reviewer.CallReviewer(new FakeRunner(_p.Tmp), ctx, 7, 1, 5, "m", "brief", Tmp(),
            stream: (_, _, _, _, _, _, _, _) => throw new InvalidOperationException("a one-shot run"),
            templates: FakeOpencode.Templates, hosted: fake.Seams, sleep: _ => { });

        Assert.Equal("ок", JsonRead.Str(data["summary"]));
        Assert.Equal(2, fake.Turns.Count); // the reply in text, then the repair in the same session
        Assert.Equal(JsonRead.Str(fake.Turns[0]["sid"]), JsonRead.Str(fake.Turns[1]["sid"]));
        Assert.Equal(("acp", tool), (JsonRead.Str(fake.Turns[0]["launch"]!["harness"]), JsonRead.Str(fake.Turns[0]["launch"]!["dialect"])));
        // the holder would send words with a rejection to the agent as one more turn
        var answer = Assert.Single(fake.Channel, c => JsonRead.AsString(c["cmd"]) == "answer");
        Assert.Equal(("reject", null), (JsonRead.AsString(answer["reply"]), JsonRead.AsString(answer["text"])));
    }

    // a call of the Claude Code reviewer; a one-shot run is an error
    private JsonObject Claude(FakeAgentCli fake, long rnd, bool plan = false, (string, string)? resume = null, ReviewContext? ctx = null)
    {
        ctx ??= Context();
        ctx.Tool = new ReviewerTool(CliCatalog.Claude, "Claude Code", "/fake/bin/claude", "high", null);
        return Reviewer.CallReviewer(new FakeRunner(_p.Tmp), ctx, 7, rnd, 5, "sonnet", "full brief", Tmp(), plan: plan, resume: resume,
            stream: (_, _, _, _, _, _, _, _) => throw new InvalidOperationException("a one-shot run"),
            templates: FakeOpencode.Templates, hosted: fake.Seams, sleep: _ => { });
    }

    [Fact]
    public void ClaudeReviewerRunsInAHolderAndTheNextRoundContinuesIt()
    {
        var fake = new FakeAgentCli(CliCatalog.Claude, _p.Root, home: _p.Home) { Reply = Verdict };

        Assert.Equal("ок", JsonRead.Str(Claude(fake, 1)["summary"]));
        var sid = JsonRead.Str(fake.Turns[0]["sid"]);
        Assert.Equal(CliCatalog.Claude, HostedSessions.ToolOf(sid));
        Assert.Equal("claude", JsonRead.Str(fake.Turns[0]["launch"]!["harness"]));
        Assert.EndsWith("full brief", JsonRead.Str(fake.Turns[0]["prompt"]), StringComparison.Ordinal);

        Assert.Equal("ок", JsonRead.Str(Claude(fake, 2, resume: (sid, "what changed"))["summary"]));
        Assert.Equal((2, sid), (fake.Turns.Count, JsonRead.Str(fake.Turns[1]["sid"])));
        Assert.DoesNotContain("full brief", JsonRead.Str(fake.Turns[1]["prompt"]), StringComparison.Ordinal);
        Assert.All(Usage.ReviewerRuns(_p.Store, "a"), run => Assert.Equal((sid, 2L), (JsonRead.Str(run["hosted_sid"]), (long)run["steps"]!)));
        Assert.True(HostedSessions.Chat(sid, _p.Home)); // the panel shows it as a chat
    }

    [Fact]
    public void ClaudeSessionThatIsGoneGivesANewOneWithTheFullBrief()
    {
        var fake = new FakeAgentCli(CliCatalog.Claude, _p.Root, home: _p.Home) { Reply = Verdict };

        Assert.Equal("ок", JsonRead.Str(Claude(fake, 2, resume: ("claude-0000abcd", "what changed"))["summary"]));

        var turn = Assert.Single(fake.Turns);
        Assert.NotEqual("claude-0000abcd", JsonRead.Str(turn["sid"]));
        Assert.EndsWith("full brief", JsonRead.Str(turn["prompt"]), StringComparison.Ordinal);
    }

    [Fact]
    public void ClaudeChecksAPlanInAHolderToo()
    {
        var fake = new FakeAgentCli(CliCatalog.Claude, _p.Root, home: _p.Home) { Reply = """{"summary": "ок", "findings": []}""" };

        Assert.Equal("ок", JsonRead.Str(Claude(fake, 1, plan: true)["summary"]));

        Assert.Equal("plan_reviewer", JsonRead.Str(HostedSessions.Read(JsonRead.Str(Assert.Single(fake.Turns)["sid"]), _p.Home)!["role"]));
    }

    [Theory]
    [InlineData("2.1.100 (Claude Code)")]
    [InlineData(null)]
    public void OldOrMissingClaudeFailsTheReviewAndSaysWhatToInstall(string? version)
    {
        var fake = new FakeAgentCli(CliCatalog.Claude, _p.Root, home: _p.Home) { Installed = version is not null, ClaudeVersion = version ?? string.Empty };

        var e = Assert.Throws<ReviewError>(() => Claude(fake, 1));

        Assert.Contains("npm install -g @anthropic-ai/claude-code", e.Message, StringComparison.Ordinal);
        Assert.Contains(version is null ? "claude не найден" : version, e.Message, StringComparison.Ordinal);
        Assert.Empty(fake.Turns);
    }

    [Theory]
    [InlineData("""{"tool": "read", "state": {"input": {"file_path": "C:\\repo\\a.cs"}}}""", "читает a.cs")]
    [InlineData("""{"tool": "read", "state": {"input": {"path": "src/b.cs"}}}""", "читает b.cs")]
    public void ToolNoteNamesTheFileOfAnyCli(string part, string note) => Assert.Equal(note, Reviewer.ToolNote(Json(part)));

    [Fact]
    public void HolderCliWithoutAReviewerLaunchRunsOneShot()
    {
        var fake = Fake();
        var cli = new OtherHolderCli(_p.Root, fake.Seams, reviews: false);
        var ctx = Context();
        ctx.Tool = new ReviewerTool("custom-aider", "Aider", "/bin/aider", string.Empty, new CustomCli("custom-aider", "Aider", "aider -f {prompt}", null, true));
        var calls = 0;

        var data = Reviewer.CallReviewer(new FakeRunner(_p.Tmp), ctx, 7, 1, 5, string.Empty, "brief", Tmp(),
            stream: (_, _, _, _, _, _, _, _) =>
            {
                calls++;
                return new StreamResult(0, [], Verdict, string.Empty);
            },
            templates: FakeOpencode.Templates, sleep: _ => { }, holder: cli);

        Assert.Equal(("ок", 1), (JsonRead.Str(data["summary"]), calls));
        Assert.Empty(fake.Turns);
    }

    // a holder CLI that is not opencode; without `reviews` it has the base's answer: no reviewer in a holder
    private sealed class OtherHolderCli(string root, HostedSeams seams, bool reviews) : HolderCli(root, seams)
    {
        public override string Tool => "other";

        protected override IReadOnlyList<string>? Program() => ["/bin/other"];

        protected override string Instructions(LaunchSpec spec, string sid) => string.Empty;

        protected override JsonObject LaunchOf(JsonObject record) => throw new InvalidOperationException("the launch is fixed");

        public override JsonObject? ReviewerLaunch(ReviewerSpec spec) =>
            reviews ? new JsonObject { ["agent"] = spec.Agent, ["model"] = spec.Model, ["cwd"] = spec.Cwd } : base.ReviewerLaunch(spec);
    }

    [Fact]
    public void LostSessionFallsBackToANewOneWithTheFullBrief()
    {
        var fake = Fake();
        var gone = HostedSessions.NewSid(CliCatalog.Opencode);
        var data = Hosted(fake, 2, "m/x", "full brief", (gone, "what changed"));
        Assert.Equal("ок", JsonRead.Str(data["summary"]));
        Assert.Single(fake.Turns);
        Assert.NotEqual(gone, JsonRead.Str(fake.Turns[0]["sid"]));
        Assert.EndsWith("full brief", JsonRead.Str(fake.Turns[0]["prompt"]), StringComparison.Ordinal);
    }

    [Fact]
    public void SessionOutsideTheWorkingCopyIsNotContinued()
    {
        var fake = Fake();
        Hosted(fake, 1, "m/x", "full brief");
        var first = JsonRead.Str(fake.Turns[0]["sid"]);
        HostedSessions.Update(first, r => r["cwd"] = Path.GetDirectoryName(_p.Tmp), _p.Home);

        Hosted(fake, 2, "m/x", "full brief", (first, "what changed"));
        Assert.NotEqual(first, JsonRead.Str(fake.Turns[^1]["sid"]));
        Assert.EndsWith("full brief", JsonRead.Str(fake.Turns[^1]["prompt"]), StringComparison.Ordinal);
    }

    [Fact]
    public void StalledContinuationFallsBackToANewSession()
    {
        // the continuation was silent for 5 minutes, the review failed, and each retry continued the same session
        var fake = Fake();
        Hosted(fake, 1, "m/x", "full brief");
        var first = JsonRead.Str(fake.Turns[0]["sid"]);
        fake.RunTurns = false; // the holder of the continuation is up and says nothing

        var clock = Clock();
        var data = Hosted(fake, 2, "m/x", "full brief", (first, "what changed"), clock: clock, sleep: () =>
        {
            clock.Now += TimeSpan.FromMinutes(1);
            fake.RunTurns = true; // the next session answers
        });
        Assert.Equal("ок", JsonRead.Str(data["summary"]));
        Assert.Equal(3, fake.Turns.Count);
        Assert.NotEqual(first, JsonRead.Str(fake.Turns[2]["sid"]));
        Assert.EndsWith("full brief", JsonRead.Str(fake.Turns[2]["prompt"]), StringComparison.Ordinal);
        Assert.Contains(fake.Channel, c => JsonRead.AsString(c["cmd"]) == "interrupt");
        Assert.NotEmpty(fake.Killed);
        Assert.Equal(HostedSessions.Stopped, JsonRead.Str(HostedSessions.Read(first, _p.Home)!["status"]));
    }

    [Fact]
    public void SilentReviewerSessionIsStopped()
    {
        var fake = Fake();
        fake.RunTurns = false;
        var e = Assert.Throws<ReviewerStalled>(() => Hosted(fake, 1, "m/x", "brief", idle: 2));
        Assert.Contains("2 мин", e.Message, StringComparison.Ordinal);
        Assert.Empty(fake.Live);
    }

    [Fact]
    public void ReviewerSessionHasATotalTimeout()
    {
        var fake = Fake();
        fake.RunTurns = false;
        Assert.Throws<RunTimeoutException>(() => Hosted(fake, 1, "m/x", "brief", idle: 0, timeout: 3));
        Assert.Empty(fake.Live);
    }

    [Fact]
    public void ReviewerSessionIsStoppedWhenItsAnswerIsNotNeeded()
    {
        var fake = Fake();
        fake.RunTurns = false;
        Assert.Throws<ReviewCancelled>(() => Hosted(fake, 1, "m/x", "brief", cancel: () => true));
        Assert.Empty(fake.Live);
    }

    [Theory]
    [InlineData("permission", "reject", Reviewer.RejectText)]
    [InlineData("question", "answer", Reviewer.QuestionText)]
    public void NobodyAnswersTheReviewerSoTheQueueDoes(string kind, string reply, string text)
    {
        var fake = Fake();
        fake.AskNext = kind;
        var data = Hosted(fake, 1, "m/x", "brief");
        Assert.Equal("ок", JsonRead.Str(data["summary"]));
        var answer = Assert.Single(fake.Channel, c => JsonRead.AsString(c["cmd"]) == "answer");
        Assert.Equal((reply, text), (JsonRead.Str(answer["reply"]), JsonRead.Str(answer["text"])));
    }

    [Fact]
    public void TurnErrorIsTheErrorOfTheReview()
    {
        var fake = Fake();
        fake.FailTurn = true;
        var e = Assert.Throws<ReviewError>(() => Hosted(fake, 1, string.Empty, "brief"));
        Assert.Contains("model refused", e.Message, StringComparison.Ordinal);
        Assert.Equal(Reviewer.ParseAttempts, fake.Turns.Count); // nothing to repair: a new session each attempt
    }

    [Fact]
    public void HolderThatDoesNotStartFailsTheAttempt()
    {
        var fake = Fake();
        var seams = fake.Seams with { Holder = _ => (null, "no holder program") };
        var e = Assert.Throws<ReviewError>(() => Reviewer.CallReviewer(new FakeRunner(_p.Tmp), Context(), 7, 1, 5, string.Empty,
            "brief", Tmp(), templates: FakeOpencode.Templates, hosted: seams, sleep: _ => { }));
        Assert.Contains("no holder program", e.Message, StringComparison.Ordinal);
        Assert.Empty(fake.Turns);
    }

    [Fact]
    public void EarlierRoundIsContinuedOnlyByItsHolderSession()
    {
        var reviews = new List<JsonObject> { new() { ["commit_id"] = "abc1234" } };
        Reviewer.RecordReviewer(_p.Root, _task, new JsonObject { ["session"] = "ses_old", ["round"] = 1, ["pr"] = 7 });
        // a round of the old `opencode run`: nothing to continue
        Assert.Null(ReviewTexts.EarlierRound(_p.Root, _task, 7, 1, reviews, _ => true));

        Reviewer.RecordReviewer(_p.Root, _task,
            new JsonObject { ["session"] = "ses_new", ["hosted_sid"] = "opencode2-x", ["round"] = 2, ["pr"] = 7 });
        Assert.Equal(("opencode2-x", "abc1234"), ReviewTexts.EarlierRound(_p.Root, _task, 7, 2, reviews, _ => true));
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
        var fake = Fake();
        fake.Replies.Enqueue("Замечаний нет, всё хорошо.");
        Assert.Equal("[]", AiflowJson.Line(Hosted(fake, 1, "m/x", "brief")["comments"]));
        Assert.Contains("not one JSON object", JsonRead.Str(fake.Turns[1]["prompt"]), StringComparison.Ordinal);
    }

    [Fact]
    public void FailedRepairStartsANewAttemptAndTheLimitHolds()
    {
        var fake = Fake();
        fake.Reply = "не JSON";
        var e = Assert.Throws<ReviewError>(() => Hosted(fake, 1, string.Empty, "brief"));
        Assert.Contains("не вернул валидный JSON", e.Message, StringComparison.Ordinal);
        Assert.Equal(2 * Reviewer.ParseAttempts, fake.Turns.Count);
        // a turn and its repair in each session, a new session for each attempt
        Assert.Equal(Reviewer.ParseAttempts, fake.Turns.Select(t => JsonRead.Str(t["sid"])).Distinct().Count());
    }

    [Fact]
    public void OtherNamesOfTheSameKeysAreAccepted()
    {
        // a reply from life: findings instead of comments, issue instead of text, an own severity
        var reply = Json("""{"summary": "s", "findings": [{"severity": "must", "file": "a.sh", "line": 3, "issue": "сломано"}]}""");
        var (verdict, comments, _) = ReviewPublish.Normalize(Reviewer.CoerceReply(reply, "comments")!, false);
        Assert.Equal("changes", verdict);
        Assert.Equal("""[{"severity": "blocking", "file": "a.sh", "line": 3, "text": "сломано"}]""", AiflowJson.Line(new JsonArray([.. comments])));
        var plan = Reviewer.CoerceReply(Json("""{"comments": [{"severity": "advice", "message": "уточнить"}]}"""), "findings")!;
        Assert.Equal("уточнить", JsonRead.Str(PlanReview.NormalizePlan(plan).Findings[0]["text"]));
    }

    [Fact]
    public void UnknownSeverityIsBlocking()
    {
        var (verdict, cs, _) = ReviewPublish.Normalize(Json("""{"comments": [{"severity": "wat", "text": "x"}]}"""), false);
        Assert.Equal(("changes", "blocking"), (verdict, JsonRead.Str(cs[0]["severity"])));
        Assert.Equal("changes", ReviewPublish.Normalize(Json("""{"comments": []}"""), true).Verdict); // a big diff without the confirmation that it was read
        Assert.Equal("approve", ReviewPublish.Normalize(Json("""{"comments": [], "diff_fully_read": true}"""), true).Verdict);
    }

    [Theory]
    [InlineData("\"the check is wrong\"", "the check is wrong")]
    [InlineData("7", "7")]
    [InlineData("""["a", "b"]""", """["a", "b"]""")]
    [InlineData("""{"severity": "nit", "file": "a.sh", "what": "broken"}""", """{"severity": "nit", "file": "a.sh", "what": "broken"}""")]
    [InlineData("""{"severity": "nit", "text": null}""", """{"severity": "nit", "text": null}""")]
    [InlineData("""{"severity": "nit", "message": {"en": "broken"}}""", """{"severity": "nit", "message": {"en": "broken"}}""")]
    [InlineData("""{"severity": "nit", "text": {"en": "broken"}}""", """{"severity": "nit", "text": {"en": "broken"}}""")]
    [InlineData("""{"severity": "nit", "text": ["broken"]}""", """{"severity": "nit", "text": ["broken"]}""")]
    [InlineData("""{"severity": "nit", "text": true}""", """{"severity": "nit", "text": true}""")]
    public void FindingThatCannotBeReadIsBlocking(string item, string text)
    {
        var reply = Reviewer.CoerceReply(Json($$"""{"comments": [{{item}}]}"""), "comments")!;
        var (verdict, comments, _) = ReviewPublish.Normalize(reply, false);
        var c = Assert.Single(comments);
        Assert.Equal(("changes", "blocking", text), (verdict, JsonRead.Str(c["severity"]), JsonRead.Str(c["text"])));
    }

    [Fact]
    public void LongUnreadableFindingIsShortened()
    {
        var reply = Json($$"""{"comments": ["{{new string('x', 5000)}}"]}""");
        Assert.Equal(ReviewPublish.RawFindingChars, JsonRead.Str(ReviewPublish.Normalize(reply, false).Comments[0]["text"]).Length);
    }

    [Fact]
    public void EmptyFindingsAreSkipped()
    {
        var reply = Reviewer.CoerceReply(Json("""{"comments": [null, "", "  ", {}]}"""), "comments")!;
        Assert.Equal("approve", ReviewPublish.Normalize(reply, false).Verdict);
    }

    [Fact]
    public void FindingsUnderASecondListNameAreAdded()
    {
        var reply = Reviewer.CoerceReply(
            Json("""{"comments": [{"text": "one"}], "findings": [{"text": "one"}], "issues": [{"issue": "two"}]}"""), "comments")!;
        Assert.Equal(["one", "two"], ReviewPublish.Normalize(reply, false).Comments.Select(c => JsonRead.Str(c["text"])));
        Assert.NotNull(Reviewer.CoerceReply(Json("""{"comments": [], "problems": null}"""), "comments"));
        Assert.Null(Reviewer.CoerceReply(Json("""{"comments": [], "problems": "the build is broken"}"""), "comments"));
    }

    [Fact]
    public void ReplyWithoutAListOfCommentsIsNotAnApproval()
    {
        Assert.Null(Reviewer.CoerceReply(Json("""{"summary": "всё хорошо"}"""), "comments"));
        Assert.Null(Reviewer.CoerceReply(Json("""{"comments": "нет"}"""), "comments"));
        Assert.Null(Reviewer.CoerceReply(null, "comments"));
        Assert.Equal("""{"comments": []}""", AiflowJson.Line(Reviewer.CoerceReply(Json("""{"comments": []}"""), "comments")));
    }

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

    [Fact]
    public void ModelListOfTheReviewDoesNotLoadTheConfigOfTheProject()
    {
        var r = new EnvRunner(_p.Tmp);
        Assert.Contains("m/typo", Reviewer.UnknownModel(r, "m/typo"), StringComparison.Ordinal);
        Assert.Equal(("1", "1"), (r.Env!["OPENCODE_DISABLE_PROJECT_CONFIG"], r.Env["OPENCODE_CONFIG_PROJECT_DISABLE"]));
        Assert.Equal("kept", r.Env["AIFLOW_TEST_VAR"]);
    }

    // `opencode models` that keeps the environment it got
    private sealed class EnvRunner(string cwd) : IReviewRunner
    {
        public IReadOnlyDictionary<string, string>? Env { get; private set; }

        public string Gh => "gh";

        public string Opencode => "opencode";

        public string Cwd => cwd;

        public IReadOnlyDictionary<string, string> GhEnv { get; } = new Dictionary<string, string>();

        public IReadOnlyDictionary<string, string> PlainEnv { get; } = new Dictionary<string, string> { ["AIFLOW_TEST_VAR"] = "kept" };

        public IReadOnlyList<string> Private => [];

        public string Repo => "acme/webshop";

        public ProcessResult Run(IReadOnlyList<string> cmd, IReadOnlyDictionary<string, string>? env, bool check = true,
            double timeout = 180, string? input = null)
        {
            Env = env;
            return new ProcessResult(cmd, 0, "m/known\n", string.Empty);
        }

        public ProcessResult GhRun(IReadOnlyList<string> args, bool check = true, double timeout = 180) => throw new InvalidOperationException("gh");

        public JsonNode? GhJson(params string[] args) => throw new InvalidOperationException("gh");
    }

    [Fact]
    public void SessionOfTheReviewerGetsTheInstructionsOfTheBaseBranch()
    {
        var fake = Fake();
        var ctx = Context();
        ctx.BaseBranch = "main";
        var r = new FakeRunner(_p.Tmp, cmd => new ProcessResult(cmd, 0,
            cmd.SequenceEqual(["git", "show", "origin/main:.opencode/aiflow-reviewer.md"]) ? "---\nmode: primary\n---\nOwn rules\n" : string.Empty, string.Empty));

        Reviewer.CallReviewer(r, ctx, 7, 1, 5, "m/x", "brief", Tmp(), templates: FakeOpencode.Templates, hosted: fake.Seams, sleep: _ => { });

        var job = HostedSessions.JobDir(JsonRead.Str(fake.Turns[0]["sid"]), _p.Home);
        Assert.Equal("Own rules\n", File.ReadAllText(Path.Combine(job, "aiflow-reviewer.md")));
    }

    // gh inside the reviewer (gh pr view, gh pr diff) acts as the project's account
    [Fact]
    public void ReviewerGhActsAsTheProjectAccount()
    {
        AiflowJson.Write(Path.Combine(_p.Root, ".aiflow", "config.json"), new JsonObject { ["gh_account"] = "anon-cat" });
        Assert.Equal("tok-anon-cat", ReviewerEnv()["GH_TOKEN"]);
    }

    [Fact]
    public void ReviewerGhWithoutAnAccountIsUntouched()
    {
        AiflowJson.Write(Path.Combine(_p.Root, ".aiflow", "config.json"), new JsonObject());
        Assert.False(ReviewerEnv().ContainsKey("GH_TOKEN"));
    }

    private Dictionary<string, string> ReviewerEnv()
    {
        var saved = Environment.GetEnvironmentVariable("GH_TOKEN");
        Environment.SetEnvironmentVariable("GH_TOKEN", "bot");
        try
        {
            var r = new ReviewRunner("gh", "opencode", null, _p.Root);
            return Reviewer.ReviewerConfig(r, null, Tmp(), templates: FakeOpencode.Templates, token: login => $"tok-{login}");
        }
        finally
        {
            Environment.SetEnvironmentVariable("GH_TOKEN", saved);
        }
    }

    [Theory]
    [InlineData(false)] // a review round
    [InlineData(true)] // the plan check
    public void TheClaudeReviewerGetsTheCacheLifetimeOfTheProject(bool plan)
    {
        AiflowJson.Write(Path.Combine(_p.Root, ".aiflow", "config.json"), new JsonObject { ["reviewer_cache_ttl"] = "5m" });
        var fake = new FakeAgentCli(CliCatalog.Claude, _p.Root, home: _p.Home) { Reply = plan ? """{"summary": "ок", "findings": []}""" : Verdict };

        Claude(fake, 1, plan: plan);

        Assert.Equal("5m", JsonRead.AsString(fake.Turns[0]["launch"]!["env"]!["CLAUDE_CODE_PROMPT_CACHE_TTL"]));
    }

    private static JsonObject Json(string text) => (JsonObject)AiflowJson.Parse(text)!;

    private const string Verdict = """{"summary": "ок", "comments": []}""";

    private ReviewContext Context(TimeProvider? clock = null) => new(clock) { Root = _p.Root, Task = _task, Pr = 7, Round = 1 };

    private string Tmp() => Directory.CreateDirectory(Path.Combine(_p.Tmp, "call-" + Guid.NewGuid().ToString("N"))).FullName;

    private static FixedClock Clock() => new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

    // the opencode reviewer in a fake holder: each turn replies with the verdict unless the test says otherwise
    private FakeAgentCli Fake(double lockWait = HostedSessions.LockWaitSeconds) =>
        new(CliCatalog.Opencode, _p.Root, home: _p.Home, lockWait: lockWait) { Reply = Verdict };

    // one call of the reviewer; a pause between two reads of the event log moves the clock a minute on
    private JsonObject Hosted(FakeAgentCli fake, long rnd, string model, string brief, (string, string)? resume = null,
        ReviewContext? ctx = null, FixedClock? clock = null, Action? sleep = null, Func<bool>? cancel = null, double idle = 5,
        double timeout = 45)
    {
        clock ??= Clock();
        sleep ??= () => clock.Now += TimeSpan.FromMinutes(1);
        var c = ctx ?? Context(clock);
        return Reviewer.CallReviewer(new FakeRunner(_p.Tmp), c, 7, rnd, 5, model, brief, Tmp(), idle, timeout, cancel: cancel,
            resume: resume, templates: FakeOpencode.Templates, hosted: fake.Seams, sleep: _ => sleep());
    }
}
