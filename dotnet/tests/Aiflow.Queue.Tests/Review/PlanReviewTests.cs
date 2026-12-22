using System.Text.Json.Nodes;
using Aiflow.Queue.Review;

namespace Aiflow.Queue.Tests.Review;

/// <summary>A project for <c>aiflow review-plan</c> on fakes of gh and opencode.</summary>
internal sealed class PlanReviewFixture : IDisposable
{
    public PlanReviewFixture(TimeProvider? clock = null)
    {
        Clock = clock ?? TimeProvider.System;
        Probe.AddTask(P.Store, "a", new JsonObject { ["state"] = "plan_check", ["pr"] = 1, ["text"] = "сделать экспорт в CSV" });
        Probe.AddTask(P.Store, "b", new JsonObject { ["state"] = "in_progress", ["title"] = "Импорт" });
        Probe.AddTask(P.Store, "c", new JsonObject { ["state"] = "merged" });
        Runner = new FakeRunner(P.Root, Gh);
    }

    public TempProject P { get; } = new();

    public TimeProvider Clock { get; }

    public FakeRunner Runner { get; }

    /// <summary>The answer of <c>gh pr view</c>.</summary>
    public JsonObject Pr { get; } = new() { ["state"] = "OPEN", ["title"] = "t", ["body"] = string.Empty };

    /// <summary>The bodies of <c>gh pr comment</c>.</summary>
    public List<string> Comments { get; } = [];

    /// <summary>What the fake reviewer returns, or throws.</summary>
    public object Answer { get; set; } = AiflowJson.Parse("""{"summary": "ок", "findings": []}""")!;

    /// <summary>The calls of the reviewer: the brief and the model.</summary>
    public List<(string Brief, string Model, double Idle)> Calls { get; } = [];

    /// <summary>The attached folders each call of the reviewer may read.</summary>
    public List<IReadOnlyList<string>> Folders { get; } = [];

    /// <summary>The base branch each call of the reviewer reads its instructions from.</summary>
    public List<string?> Bases { get; } = [];

    public PlanReviewSeams Seams() => new()
    {
        RepoRoot = () => P.Root,
        Which = name => name,
        OpencodeExe = () => "opencode",
        WorkTop = () => P.Root,
        Runner = (_, _, _) => Runner,
        CallReviewer = (r, ctx, pr, model, brief, tmp, idle) =>
        {
            Calls.Add((brief, model, idle));
            Folders.Add(ctx.Folders);
            Bases.Add(ctx.BaseBranch);
            return Answer is Exception e ? throw e : (JsonObject)((JsonNode)Answer).DeepClone();
        },
        Clock = Clock,
    };

    /// <summary>Runs the plan review: the exit code, the parsed stdout and its text.</summary>
    public (int Code, JsonObject Result, string Stdout) Run()
    {
        var stdout = new StringWriter();
        var code = PlanReview.Main(["--pr", "1"], stdout, new StringWriter(), Seams());
        return (code, (JsonObject)AiflowJson.Parse(stdout.ToString())!, stdout.ToString());
    }

    public void Dispose() => P.Dispose();

    private ProcessResult Gh(IReadOnlyList<string> cmd)
    {
        var a = cmd.Skip(1).ToList();
        if (a.Take(2).SequenceEqual(["pr", "view"]))
        {
            return new ProcessResult(cmd, 0, AiflowJson.Line(Pr), string.Empty);
        }

        if (a.Take(2).SequenceEqual(["pr", "comment"]))
        {
            Comments.Add(File.ReadAllText(a[a.IndexOf("--body-file") + 1]).Replace("\r\n", "\n", StringComparison.Ordinal));
            return new ProcessResult(cmd, 0, string.Empty, string.Empty);
        }

        throw new InvalidOperationException("unexpected gh call: " + string.Join(' ', a));
    }
}

/// <summary><c>aiflow review-plan</c> on fakes of gh and opencode.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class PlanReviewMainTests : RussianTests
{
    private readonly PlanReviewFixture _f = new();

    public override void Dispose()
    {
        _f.Dispose();
        base.Dispose();
    }

    [Fact]
    public void CleanPlan()
    {
        var (code, res, _) = _f.Run();
        Assert.Equal((0, "ok", "[]"), (code, JsonRead.Str(res["status"]), AiflowJson.Line(res["findings"])));
        Assert.Equal("ok", JsonRead.Str(AiflowJson.Read(_f.P.Store.PlanReviewPath("a"))!["status"]));
        Assert.Equal([JsonRead.Str(_f.P.Store.Config()["base_branch"])], _f.Bases);
        var brief = _f.Calls[0].Brief;
        Assert.Contains("сделать экспорт в CSV", brief, StringComparison.Ordinal); // the reviewer checks the plan against it
        Assert.Contains("- b: Импорт", brief, StringComparison.Ordinal); // the tasks in work, for overlaps
        Assert.DoesNotContain("- c:", brief, StringComparison.Ordinal); // finished ones do not matter
        Assert.Contains("draft: …", brief, StringComparison.Ordinal); // the branch can hold a UI draft: not the work itself
        Assert.StartsWith(PlanReview.Marker, _f.Comments[0], StringComparison.Ordinal);
        Assert.Contains(Comments.Markers, m => _f.Comments[0].Contains(m, StringComparison.Ordinal)); // not a human comment
    }

    [Fact]
    public void PlanBriefNamesTheReviewersAttachedFolders()
    {
        var design = Directory.CreateDirectory(Path.Combine(_f.P.Tmp, "design")).FullName;
        var path = Path.Combine(_f.P.Root, ".aiflow", "config.json");
        var cfg = AiflowJson.Read(path) as JsonObject ?? [];
        cfg["folders"] = new JsonArray(
            new JsonObject { ["path"] = design, ["label"] = "UI", ["description"] = "mockups", ["roles"] = new JsonArray("reviewer") });
        AiflowJson.Write(path, cfg);

        var (code, _, _) = _f.Run();
        Assert.Equal(0, code);
        Assert.Contains($"- UI — {design} (read-only): mockups", _f.Calls[0].Brief, StringComparison.Ordinal);
        Assert.Equal([design], _f.Folders[0]);
    }

    [Fact]
    public void FindingsAreWrittenAndPosted()
    {
        _f.Answer = AiflowJson.Parse("""
            {"summary": "есть ошибка", "findings": [
              {"severity": "blocking", "section": "Files", "text": "нет src/x.py"},
              {"severity": "странное", "text": "без раздела"}, {"severity": "nit", "text": "  "}, "мусор"]}
            """)!;
        var (code, res, _) = _f.Run();
        Assert.Equal((0, "findings"), (code, JsonRead.Str(res["status"])));
        var saved = (JsonArray)AiflowJson.Read(_f.P.Store.PlanReviewPath("a"))!["findings"]!;
        Assert.Equal(["blocking", "blocking"], saved.Select(f => JsonRead.Str(f!["severity"]))); // an unknown severity is blocking
        Assert.Contains("1. [blocking] (Files) нет src/x.py", _f.Comments[0], StringComparison.Ordinal);
        Assert.Contains("findings: 2", _f.Comments[0], StringComparison.Ordinal);
    }

    [Fact]
    public void GithubTextIsEnglishWhateverTheUiLanguage()
    {
        // the tests run with the Russian UI language by default: the comment for GitHub must not follow it
        var body = PlanReview.FormatPlanBody([new JsonObject { ["severity"] = "blocking", ["text"] = "x" }], string.Empty);
        Assert.Contains("**AI plan review**: findings: 1", body, StringComparison.Ordinal);
        Assert.DoesNotContain(body, ch => ch is >= 'А' and <= 'я');
        Assert.Equal("**AI plan review**: no findings", PlanReview.FormatPlanBody([], string.Empty).Split('\n')[1]);
    }

    [Fact]
    public void ReviewerErrorIsAResultToo()
    {
        _f.Answer = new ReviewError("ревьюер не вернул валидный JSON");
        var (code, res, _) = _f.Run();
        Assert.Equal((1, "error"), (code, JsonRead.Str(res["status"])));
        Assert.Contains("валидный JSON", JsonRead.Str(AiflowJson.Read(_f.P.Store.PlanReviewPath("a"))!["message"]), StringComparison.Ordinal);
        Assert.Empty(_f.Comments);
    }

    [Fact]
    public void ClosedPrIsAnError()
    {
        _f.Pr["state"] = "CLOSED";
        var (_, res, _) = _f.Run();
        Assert.Equal("error", JsonRead.Str(res["status"]));
        Assert.Empty(_f.Calls);
    }

    [Fact]
    public void WrongArgumentsAreAUsageError()
    {
        var stderr = new StringWriter();
        Assert.Equal(2, PlanReview.Main([], new StringWriter(), stderr, _f.Seams()));
        Assert.Contains("the following arguments are required: --pr", stderr.ToString(), StringComparison.Ordinal);
        stderr = new StringWriter();
        Assert.Equal(2, PlanReview.Main(["--pr", "x"], new StringWriter(), stderr, _f.Seams()));
        Assert.Contains("argument --pr: invalid int value: 'x'", stderr.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void NoRepositoryIsOneLineOfJson()
    {
        var stdout = new StringWriter();
        var seams = new PlanReviewSeams { RepoRoot = () => throw new AiflowError("not a git repository") };
        Assert.Equal(1, PlanReview.Main(["--pr", "1"], stdout, new StringWriter(), seams));
        Assert.Equal("""{"status": "error", "message": "not a git repository"}""" + "\n", stdout.ToString());
    }
}

/// <summary>The instruction files of the plan reviewer and the reviewer.</summary>
public sealed class PlanReviewerFilesTests
{
    [Fact]
    public void ThePlanReviewerHasItsOwnInstructionsAndAgent()
    {
        var r = new FakeRunner("/nonexistent");
        var text = Reviewer.ReviewerPrompt(r, null, "plan-reviewer", FakeOpencode.Templates);
        Assert.Contains("findings", text, StringComparison.Ordinal);
        Assert.DoesNotContain("mode: primary", text, StringComparison.Ordinal); // the frontmatter is dropped
        Assert.NotEqual(text, Reviewer.ReviewerPrompt(r, null, templates: FakeOpencode.Templates));
    }

    [Theory]
    [InlineData("reviewer")]
    [InlineData("plan-reviewer")]
    public void TheProjectsOwnInstructionsAreTheOnesOfTheBaseBranch(string name)
    {
        var repo = Directory.CreateTempSubdirectory("aiflow-instructions-").FullName;
        try
        {
            void Git(params string[] args) =>
                Assert.Equal(0, ProcessRunner.Start(["git", "-c", "user.name=t", "-c", "user.email=t@example.com", .. args], repo).ExitCode);
            void Commit(string text)
            {
                File.WriteAllText(Path.Combine(repo, ".opencode", $"aiflow-{name}.md"), text);
                Git("add", ".");
                Git("commit", "-q", "-m", text);
            }

            var r = new ReviewRunner("gh", "opencode", null, repo);
            var template = Reviewer.ReviewerPrompt(r, null, name, FakeOpencode.Templates);
            Git("init", "-q");
            Directory.CreateDirectory(Path.Combine(repo, ".opencode"));
            Git("commit", "-q", "--allow-empty", "-m", "start");
            Git("update-ref", "refs/remotes/origin/bare", "HEAD");
            Commit("of the base");
            Git("update-ref", "refs/remotes/origin/main", "HEAD");
            Commit("of the branch");

            Assert.Equal("of the base\n", Reviewer.ReviewerPrompt(r, "main", name, FakeOpencode.Templates));
            Assert.Equal(template, Reviewer.ReviewerPrompt(r, "bare", name, FakeOpencode.Templates)); // the base branch has no such file
            Assert.Equal(template, Reviewer.ReviewerPrompt(r, "absent", name, FakeOpencode.Templates)); // no such branch on the remote
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(repo, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal); // the objects of git are read-only
            }

            Directory.Delete(repo, true);
        }
    }
}
