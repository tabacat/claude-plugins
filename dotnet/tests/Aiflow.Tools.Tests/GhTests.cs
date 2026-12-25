using System.Net;
using System.Text.Json.Nodes;

namespace Aiflow.Tools.Tests;

/// <summary>A label the repository lacks is created and set again; a failure is an error.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class LabelsTests : RussianTests
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "aiflow-labels-" + Guid.NewGuid().ToString("N"));
    private readonly HashSet<string> _repoLabels = [];
    private readonly RecordingRunner _runner;
    private readonly GH _gh;
    private bool _denied;

    public LabelsTests()
    {
        Directory.CreateDirectory(_tmp);
        _runner = new RecordingRunner(Fake);
        // an empty home of the test: no test reads the developer's ~/.aiflow/config.json
        Directory.CreateDirectory(Home);
        _gh = new GH(_tmp, "gh", _runner, _ => { }, home: Home);
    }

    private string Home => Path.Combine(_tmp, "home");

    public override void Dispose()
    {
        try
        {
            Directory.Delete(_tmp, recursive: true);
        }
        catch (IOException)
        {
        }

        base.Dispose();
    }

    [Fact]
    public void AMissingLabelIsCreatedAndSet()
    {
        _gh.AddLabel(1, "plan-approved");
        var made = _runner.Args.Where(a => a.Take(2).SequenceEqual(["label", "create"])).ToList();
        Assert.Single(made);
        Assert.Equal("plan-approved", made[0][2]);
        Assert.Contains("0E8A16", made[0]); // the colour of the approval label, as aiflow init
        Assert.Equal(2, _runner.Args.Count(a => a.Take(2).SequenceEqual(["pr", "edit"])));
    }

    [Fact]
    public void ALabelNamedInTheDefaultsForAllProjectsGetsItsColour()
    {
        AiflowJson.Write(Path.Combine(Home, "config.json"), new JsonObject { ["labels"] = new JsonObject { ["approved"] = "ok-go" } });

        _gh.CreateLabel("ok-go");

        var made = Assert.Single(_runner.Args, a => a.Take(2).SequenceEqual(["label", "create"]));
        Assert.Equal("ok-go", made[2]);
        Assert.Contains("0E8A16", made); // the colour of the approval label: the name comes from the service file
    }

    [Fact]
    public void AnExistingLabelIsSetWithoutCreating()
    {
        _repoLabels.Add("plan-approved");
        _gh.AddLabel(1, "plan-approved");
        Assert.Equal([["pr", "edit", "1", "--add-label", "plan-approved"]], _runner.Args.Select(a => a.ToArray()));
    }

    [Fact]
    public void AFailureIsAnErrorNotSilence()
    {
        _denied = true;
        var e = Assert.Throws<AiflowError>(() => _gh.AddLabel(1, "plan-approved"));
        Assert.Contains("plan-approved", e.Message, StringComparison.Ordinal);
        Assert.Contains("Could not resolve", e.Message, StringComparison.Ordinal);
    }

    private ProcessResult Fake(RecordedCall call)
    {
        var args = call.Cmd.Skip(1).ToList();
        if (_denied)
        {
            return RecordingRunner.Result(call, 1, string.Empty, "GraphQL: Could not resolve to a Repository");
        }

        if (args[0] == "label" && args[1] == "create")
        {
            _repoLabels.Add(args[2]);
            return RecordingRunner.Result(call);
        }

        if (args[0] == "pr" && args[1] == "edit" && args[3] == "--add-label")
        {
            return _repoLabels.Contains(args[4])
                ? RecordingRunner.Result(call)
                : RecordingRunner.Result(call, 1, string.Empty, $"could not add label: '{args[4]}' not found");
        }

        throw new InvalidOperationException(string.Join(' ', args));
    }
}

/// <summary>Unit tests of <c>GH</c>: GraphQL batches, push runs, the GitHub status.</summary>
public sealed class GhTests
{
    [Fact]
    public void PrefetchAsksInBatchesOf20AndAnswersPrFromTheCache()
    {
        var queries = new List<string>();
        var runner = new RecordingRunner(call =>
        {
            var args = call.Cmd.Skip(1).ToList();
            if (args[0] == "repo")
            {
                return RecordingRunner.Result(call, stdout: "acme/webshop\n");
            }

            var query = args.Single(a => a.StartsWith("query=", StringComparison.Ordinal));
            queries.Add(query);
            var repo = new JsonObject();
            foreach (var n in Enumerable.Range(1, 45).Where(n => query.Contains($"p{n}: ", StringComparison.Ordinal)))
            {
                repo[$"p{n}"] = new JsonObject { ["state"] = "OPEN", ["isDraft"] = null, ["body"] = null };
            }

            return RecordingRunner.Result(call, stdout: AiflowJson.Line(new JsonObject { ["data"] = new JsonObject { ["repository"] = repo } }));
        });
        var gh = new GH(".", "gh", runner, _ => { });
        gh.Prefetch([.. Enumerable.Range(1, 45).Reverse(), 0, 3]);
        Assert.Equal(3, queries.Count);
        Assert.Contains("p20: pullRequest(number: 20) { " + PrGraphql.FieldsQuery + " }", queries[0], StringComparison.Ordinal);
        Assert.DoesNotContain("p21:", queries[0], StringComparison.Ordinal);
        Assert.Contains("-F", runner.Calls[1].Cmd);
        Assert.Contains("owner=acme", runner.Calls[1].Cmd);
        Assert.Contains("name=webshop", runner.Calls[1].Cmd);
        var pr = gh.Pr(7, "state,isDraft");
        Assert.Equal("OPEN", (string)pr["state"]!);
        Assert.False((bool)pr["isDraft"]!);
        Assert.Equal(string.Empty, (string)pr["body"]!);
        Assert.Same(pr, gh.Seen(7));
        gh.Forget(7);
        Assert.Null(gh.Seen(7));
    }

    [Fact]
    public void LinesBatchTellsAMissingPrFromAnAnswerWithoutIt()
    {
        var runner = new RecordingRunner(call => call.Cmd[1] == "repo"
            ? RecordingRunner.Result(call, stdout: "acme/webshop")
            : RecordingRunner.Result(call, stdout: """{"data": {"repository": {"p1": {"state": "MERGED", "additions": 3}, "p2": null}}}"""));
        var lines = new GH(".", "gh", runner, _ => { }).LinesBatch([3, 2, 1]);
        Assert.Equal([1, 2], lines.Keys.Order());
        Assert.Equal(3, (int)lines[1]!["additions"]!);
        Assert.Null(lines[2]);
    }

    [Fact]
    public void BatchesNeedTheRepository()
    {
        var runner = new RecordingRunner(call => RecordingRunner.Result(call, 1, string.Empty, "no git remotes"));
        var gh = new GH(".", "gh", runner, _ => { });
        gh.Prefetch([1]);
        Assert.Empty(gh.LinesBatch([1]));
        Assert.Single(runner.Calls); // the slug "{owner}/{repo}" is read once
    }

    [Fact]
    public void PushRunsTakeTheNewestRunOfEachPushWorkflow()
    {
        var runs = new JsonArray(
            Run("ci", "workflow_dispatch", "completed", "success", "2026-12-13T10:03:00Z"),
            Run("ci", "push", "completed", "failure", "2026-12-13T10:02:00Z"),
            Run("lint", "push", "completed", "success", "2026-12-13T10:01:00Z"),
            Run("pr-only", "pull_request", "completed", "failure", "2026-12-13T10:04:00Z"),
            Run("lint", "push", "completed", "failure", "2026-12-13T09:00:00Z"));
        var runner = new RecordingRunner(call => RecordingRunner.Result(call, stdout: AiflowJson.Line(runs)));
        var gh = new GH(".", "gh", runner, _ => { });
        var latest = gh.PushRuns("master")!;
        Assert.Equal(["ci:workflow_dispatch", "lint:push"], latest.Select(r => $"{r["workflowName"]}:{r["event"]}"));
        Assert.Equal("2026-12-13T10:03:00Z", (string)gh.LastPushRun("master", latest)!["createdAt"]!);

        latest[1]["conclusion"] = "timed_out";
        Assert.Same(latest[1], gh.LastPushRun("master", latest));
        latest[0]["status"] = "queued";
        Assert.Equal("""{"status": "in_progress"}""", AiflowJson.Line(gh.LastPushRun("master", latest)));
        Assert.Null(gh.LastPushRun("master", []));

        // only pull_request workflows: no push run at all
        var prOnly = new JsonArray(Run("pr-only", "pull_request", "completed", "failure", "2026-12-13T10:04:00Z"));
        var none = new GH(".", "gh", new RecordingRunner(call => RecordingRunner.Result(call, stdout: AiflowJson.Line(prOnly))), _ => { });
        Assert.Empty(none.PushRuns("master")!);
        Assert.Null(none.LastPushRun("master", none.PushRuns("master")!));

        // a push run that still goes: the base branch is in progress
        var going = new JsonArray(
            Run("ci", "push", "in_progress", string.Empty, "2026-12-13T10:05:00Z"),
            Run("lint", "push", "completed", "success", "2026-12-13T10:01:00Z"));
        var running = new GH(".", "gh", new RecordingRunner(call => RecordingRunner.Result(call, stdout: AiflowJson.Line(going))), _ => { });
        Assert.Equal("""{"status": "in_progress"}""", AiflowJson.Line(running.LastPushRun("master", running.PushRuns("master")!)));
    }

    [Fact]
    public void PushRunsOfAFailedOrUnreadableAnswerAreUnknown()
    {
        Assert.Null(new GH(".", "gh", new RecordingRunner(c => RecordingRunner.Result(c, 1)), _ => { }).PushRuns("m"));
        Assert.Null(new GH(".", "gh", new RecordingRunner(c => RecordingRunner.Result(c, stdout: "not json")), _ => { }).PushRuns("m"));
        Assert.Empty(new GH(".", "gh", new RecordingRunner(), _ => { }).PushRuns("m")!);
    }

    [Fact]
    public void OutageNamesTheBrokenPartsOfGithub()
    {
        using var http = new HttpClient(new Answer("""
            {"components": [{"name": "Actions", "status": "major_outage"}, {"name": "Git Operations", "status": "major_outage"},
             {"name": "Webhooks", "status": "operational"}, {"name": "Pull Requests", "status": "partial_outage"}]}
            """));
        Assert.Equal(["Actions", "Pull Requests"], new GH(".", "gh", new RecordingRunner(), http: http).Outage());
        using var down = new HttpClient(new Answer(null));
        Assert.Null(new GH(".", "gh", new RecordingRunner(), http: down).Outage());
    }

    [Fact]
    public void BehindAndFilesAndRunners()
    {
        var runner = new RecordingRunner(call => call.Cmd[1] switch
        {
            "repo" => RecordingRunner.Result(call, stdout: "acme/webshop"),
            "pr" => RecordingRunner.Result(call, stdout: "a.cs\n\n b.cs \n"),
            _ when call.Cmd[2].EndsWith("/runners", StringComparison.Ordinal) =>
                RecordingRunner.Result(call, stdout: """[{"name": "r1", "status": "online"}, {"name": "r2", "status": "offline"}]"""),
            _ => RecordingRunner.Result(call, stdout: " 4\n"),
        });
        var gh = new GH(".", "gh", runner, _ => { });
        Assert.Equal(4, gh.Behind("master", "ai/x"));
        Assert.Equal(["api", "repos/acme/webshop/compare/master...ai/x", "--jq", ".behind_by"], runner.Args[^1]);
        Assert.Equal(["a.cs", "b.cs"], gh.PrFiles(5)!.Order());
        var (online, offline) = gh.Runners()!.Value;
        Assert.Equal((1, "r2"), (online, Assert.Single(offline)));
    }

    [Fact]
    public void TheLinesOfAPrAreReadByFile()
    {
        var answer = (Code: 0, Out: "{\"path\":\"a b.cs\",\"added\":3,\"deleted\":1}\n{\"path\":\"logo.png\",\"added\":0,\"deleted\":0}\n", Err: string.Empty);
        var runner = new RecordingRunner(call => call.Cmd[1] == "repo"
            ? RecordingRunner.Result(call, stdout: "acme/webshop")
            : new ProcessResult(call.Cmd, answer.Code, answer.Out, answer.Err));
        var gh = new GH(".", "gh", runner, _ => { });
        Assert.Equal([new FileLines("a b.cs", 3, 1), new FileLines("logo.png", 0, 0)], gh.PrLines(5)!.Files);
        Assert.Equal("repos/acme/webshop/pulls/5/files?per_page=100", runner.Args[^1][1]);

        answer = (1, string.Empty, "gh: Not Found (HTTP 404)");
        Assert.False(gh.PrLines(5)!.Found);
        answer = (1, string.Empty, "gh: Bad credentials (HTTP 401)");
        Assert.Null(gh.PrLines(5));
    }

    [Fact]
    public void TheDescriptionOfAPrGoesThroughAFileThatIsRemoved()
    {
        string? file = null, text = null;
        var code = 0;
        var gh = new GH(".", "gh", new RecordingRunner(call =>
        {
            file = call.Cmd[^1];
            text = File.ReadAllText(file);
            Assert.Equal(["gh", "pr", "edit", "5", "--body-file"], call.Cmd.Take(5));
            return RecordingRunner.Result(call, code);
        }), _ => { });
        gh.SetPrBody(5, "line 1\nline 2");
        Assert.Equal("line 1\nline 2", text);
        Assert.False(File.Exists(file));
        code = 1;
        Assert.Throws<AiflowError>(() => gh.SetPrBody(5, "x"));
    }

    [Fact]
    public void PrFromGraphqlFlattensTheChecks()
    {
        var node = AiflowJson.Parse("""
            {"state": "OPEN", "isDraft": true, "headRefOid": "abc", "headRefName": "ai/a", "body": "b", "additions": 1,
             "deletions": 2, "mergedAt": null, "labels": {"nodes": [{"name": "x"}, null]},
             "comments": {"nodes": [{"author": {"login": "me"}, "body": "hi", "createdAt": "t"}]},
             "reviews": {"nodes": [{"author": {"login": "me"}, "state": "COMMENTED", "submittedAt": "t"}, null]},
             "commits": {"nodes": [{"commit": {"statusCheckRollup": {"contexts": {"nodes": [
               {"__typename": "CheckRun", "name": "build", "checkSuite": {"workflowRun": {"databaseId": 9, "event": "pull_request",
                "file": {"path": ".github/workflows/ci.yml"}, "workflow": {"name": "ci"}}}},
               {"__typename": "StatusContext", "context": "ext", "state": "SUCCESS"}, null]}}}}]}}
            """)!.AsObject();
        Assert.Equal(
            """{"state": "OPEN", "isDraft": true, "headRefOid": "abc", "headRefName": "ai/a", "body": "b", "additions": 1, "deletions": 2, "mergedAt": null, "labels": [{"name": "x"}], "comments": [{"author": {"login": "me"}, "body": "hi", "createdAt": "t"}], "reviews": [{"author": {"login": "me"}, "state": "COMMENTED", "submittedAt": "t"}], "statusCheckRollup": [{"__typename": "CheckRun", "name": "build", "runId": 9, "event": "pull_request", "workflowFile": ".github/workflows/ci.yml", "workflowName": "ci"}, {"__typename": "StatusContext", "context": "ext", "state": "SUCCESS"}]}""",
            AiflowJson.Line(PrGraphql.PrFromGraphql(node)));
        Assert.Equal(
            """{"state": null, "isDraft": false, "headRefOid": null, "headRefName": null, "body": "", "additions": null, "deletions": null, "mergedAt": null, "labels": [], "comments": [], "reviews": [], "statusCheckRollup": []}""",
            AiflowJson.Line(PrGraphql.PrFromGraphql([])));
    }

    [Fact]
    public void InfraFailureOnlyWhenNoStepFailed()
    {
        string answer = """[{"name": "build", "runner": "r1", "failed": []}, {"name": "test", "runner": null, "failed": []}]""";
        var runner = new RecordingRunner(call => call.Cmd[1] == "repo"
            ? RecordingRunner.Result(call, stdout: "acme/webshop")
            : RecordingRunner.Result(call, stdout: answer));
        var gh = new GH(".", "gh", runner, _ => { });
        var infra = gh.InfraFailure(5);
        Assert.NotNull(infra);
        Assert.Equal("runner", infra.Kind);
        Assert.Equal(["build", "test"], infra.Jobs);
        Assert.Contains("build, test", infra.Text, StringComparison.Ordinal);
        Assert.Contains("r1", infra.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(runner.Args, a => a[0] == "run"); // the runner rule decides first: no log is read
        answer = "[]";
        Assert.Null(gh.InfraFailure(5));
    }

    private const string NetworkLog =
        "install-linux\tCheckout\t2026-12-18T10:00:00.1234567Z fatal: unable to access 'https://github.com/o/r/': Failed to connect to github.com port 443\n"
        + "install-linux\tCheckout\t2026-12-18T10:00:01.0000000Z ##[error]The process failed\n";

    private static GH NetworkGh(string jobs, Func<string> log, int logRc = 0) =>
        new(".", "gh", new RecordingRunner(call => call.Cmd[1] == "repo"
            ? RecordingRunner.Result(call, stdout: "acme/webshop")
            : call.Cmd[1] == "run"
                ? RecordingRunner.Result(call, stdout: log(), exitCode: logRc)
                : RecordingRunner.Result(call, stdout: jobs)), _ => { });

    [Fact]
    public void InfraFailureIsNetworkWhenEveryFailedJobHasANetworkLine()
    {
        var gh = NetworkGh("""[{"name": "install-linux", "failed": ["Checkout"]}]""", () => NetworkLog);
        var infra = gh.InfraFailure(5);
        Assert.NotNull(infra);
        Assert.Equal("network", infra.Kind);
        Assert.Contains("install-linux", infra.Text, StringComparison.Ordinal);
        Assert.Contains("Failed to connect to github.com port 443", infra.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void InfraFailureIsCodeWhenAFailedJobHasNoNetworkLine()
    {
        var gh = NetworkGh("""[{"name": "install-linux", "failed": ["Checkout"]}, {"name": "test", "failed": ["Run"]}]""", () => NetworkLog);
        Assert.Null(gh.InfraFailure(5));
    }

    [Fact]
    public void InfraFailureSaysWhenTheLogCannotBeRead()
    {
        var gh = NetworkGh("""[{"name": "install-linux", "failed": ["Checkout"]}]""", () => string.Empty, logRc: 1);
        var infra = gh.InfraFailure(5);
        Assert.NotNull(infra);
        Assert.True(infra.LogMissing);
        Assert.Equal(string.Empty, infra.Kind);
    }

    private static JsonObject Run(string workflow, string ev, string status, string conclusion, string at) => new()
    {
        ["workflowName"] = workflow,
        ["event"] = ev,
        ["status"] = status,
        ["conclusion"] = conclusion,
        ["createdAt"] = at,
    };

    private sealed class Answer(string? json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(GH.GithubStatusUrl, request.RequestUri!.ToString());
            return json is null
                ? throw new HttpRequestException("no network")
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
        }
    }
}

/// <summary>The fakes of the test library and the guard.</summary>
public sealed class FakesAndGuardTests
{
    [Theory]
    [InlineData("claude")]
    [InlineData("C:\\Program Files\\GitHub CLI\\gh.exe")]
    [InlineData("/usr/local/bin/opencode")]
    [InlineData("OpenCode-CLI.cmd")]
    public void RealToolsCannotBeStarted(string program)
    {
        Assert.Null(ProcessRunner.Which(program));
        Assert.Throws<FileNotFoundException>(() => ProcessRunner.Start([program, "--version"]));
        Assert.Throws<AiflowError>(() => ProcessRunner.Run([program, "--version"]));
        Assert.Throws<AiflowError>(() => ProcessRunner.Need(program));
    }

    [Fact]
    public void GhIsNeededToCreateItsClient()
    {
        Assert.Throws<AiflowError>(() => GH.Create("."));
    }

    [Fact]
    public void FakeGhKeepsPrsAndLabels()
    {
        var gh = new FakeGh();
        gh.AddPr(3, "a");
        gh.AddLabel(3, "x");
        gh.AddLabel(3, "y");
        gh.RemoveLabel(3, "x");
        Assert.Equal(["y"], gh.Labels(3));
        Assert.Equal("ai/a", (string)gh.Pr(3, "headRefName")["headRefName"]!);
        gh.Down = true;
        Assert.Throws<AiflowError>(() => gh.Pr(3, "state"));
        Assert.Empty(gh.LinesBatch([3]));
    }
}
