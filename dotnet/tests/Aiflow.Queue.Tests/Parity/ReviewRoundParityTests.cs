using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Queue.Review;
using Aiflow.Queue.Tests.Review;

namespace Aiflow.Queue.Tests.Parity;

/// <summary>
/// A round of <c>aiflow review</c> in <c>review.py</c> and in its C# port does the same: for each scenario of
/// <c>ReviewMain</c> the exit code, stdout, the gh calls with the texts of the comments and reviews, the briefs of the
/// reviewer and the files <c>review.json</c>, <c>report.json</c>, <c>approved.json</c> are equal. The Python side is
/// <c>review_round_parity.py</c>; both run the scenarios of <see cref="Scenarios"/>.
/// </summary>
[Collection(ProcessStateCollection.Name)]
public sealed partial class ReviewRoundParityTests : RussianTests
{
    private const string Ok = """{"summary": "ок", "comments": [], "threads": []}""";
    private const string Marker = """{"id": 1, "state": "COMMENTED", "body": "<!-- ai-review -->", "submitted_at": "2026-01-01T00:00:00Z"}""";

    private readonly string _tmp = Directory.CreateTempSubdirectory("aiflow-round-parity-").FullName;

    public override void Dispose()
    {
        try
        {
            Directory.Delete(_tmp, true);
        }
        catch (IOException)
        {
        }

        base.Dispose();
    }

    [SkippableFact]
    public void RoundMatchesPython()
    {
        if (TestPython.Command is null)
        {
            Assert.False(TestPython.Required, TestPython.MissingInCi);
            Skip.If(true, "no Python 3.10+");
        }

        var scenarios = Scenarios();
        var file = Path.Combine(_tmp, "scenarios.json");
        PyJson.Write(file, scenarios);
        var driver = Path.Combine(AppContext.BaseDirectory, "Parity", "review_round_parity.py");
        var r = ProcessRunner.RunTree([.. TestPython.Command!, driver, file, Path.Combine(_tmp, "python")], timeoutSeconds: 300,
            env: TestPython.DriverEnvironment(Path.Combine(_tmp, "home")));
        Assert.True(r.ExitCode == 0, r.Stderr);
        var python = (JsonObject)PyJson.Parse(r.Stdout)!;
        Assert.Contains("\"status\": \"approved\"", Py.Str(python["clean"]!["stdout"]), StringComparison.Ordinal); // the fakes work
        Assert.Contains("\"status\": \"changes_requested\"", Py.Str(python["findings"]!["stdout"]), StringComparison.Ordinal);
        Assert.Contains("\"resume\": [\"ses_round1\"", PyJson.Line(python["resumed"]!["reviewer"]), StringComparison.Ordinal);

        foreach (var sc in scenarios.Select(s => (JsonObject)s!))
        {
            var name = Py.Str(sc["name"]);
            var csharp = RunCase(Path.Combine(_tmp, "csharp"), sc);
            Assert.Equal(name + ": " + Normalized(python[name]), name + ": " + Normalized(csharp));
        }
    }

    /// <summary>The scenarios: the <c>ReviewMain</c> cases that end without the background wait for CI.</summary>
    private static JsonArray Scenarios()
    {
        var findings = """
            [{"severity": "blocking", "file": "src/a.py", "line": 2, "text": "в строке диффа"},
             {"severity": "blocking", "file": "src/a.py", "line": 640, "text": "в файле из PR, но строка не в диффе"},
             {"severity": "nit", "file": "src/a.py", "line": null, "text": "к файлу без строки"},
             {"severity": "nit", "file": "src/other.py", "line": 7, "text": "файла в PR нет"}]
            """;
        var cases = new (string Name, string Json)[]
        {
            ("clean", "{}"),
            ("paused", """{"pauses": ["integration_red"]}"""),
            ("held", """{"task": {"hold": {"at": "2026-01-01T00:00:00+00:00"}}}"""),
            ("findings", $$$"""{"config": {"reviewer_model": "m/x"}, "answer": {"summary": "итог", "comments": {{{findings}}}}}"""),
            ("protected", """{"files": ["src/a.py", ".github/workflows/ci.yml"]}"""),
            ("ci_failed", """{"checks": [[{"name": "build", "bucket": "fail", "link": ""}]]}"""),
            ("ci_capped", """{"config": {"max_ci_fixes": 0}, "checks": [[{"name": "build", "bucket": "fail", "link": ""}]]}"""),
            ("limit", $$"""{"config": {"max_rounds": 1}, "reviews": [{{Marker}}]}"""),
            ("human", """{"pr": {"comments": [{"author": {"login": "me"}, "body": "<!-- human -->\nпоправь", "createdAt": "2099-01-01T00:00:00Z"}]}}"""),
            ("behind", """{"behind": 2}"""),
            ("closed", """{"pr": {"state": "MERGED"}}"""),
            ("nits_second_round", $$$"""
                {"reviews": [{{{Marker}}}],
                 "answer": {"summary": "мелочи", "comments": [{"severity": "nit", "file": "src/a.py", "line": 2, "text": "имя"}]}}
                """),
            ("resumed", """
                {"reviews": [{"id": 1, "state": "COMMENTED", "body": "<!-- ai-review -->", "submitted_at": "2026-01-01T00:00:00Z", "commit_id": "c0ffee1"}],
                 "pr": {"headRefOid": "beef002"}, "commit": "c0ffee1",
                 "reviewer_json": {"runs": [{"session": "ses_plan", "round": 1, "pr": 1, "kind": "plan"}, {"session": "ses_round1", "round": 1, "pr": 1}]}}
                """),
            ("direct", """{"task": {"direct": true, "brief": "правь src/a.py:2", "text": "переименуй old в new"}}"""),
            ("no_ci", """{"workflow": true, "config": {"ci_appear_minutes": 0}, "checks": [[]]}"""),
            ("bad_identity", """{"config": {"review_identity": "robot"}}"""),
        };
        var output = new JsonArray();
        foreach (var (name, json) in cases)
        {
            var sc = (JsonObject)PyJson.Parse(json)!;
            sc["name"] = name;
            var cfg = new JsonObject { ["watch_integration"] = true, ["plan_check"] = "off", ["base_fix"] = "off" };
            foreach (var (key, value) in sc["config"] as JsonObject ?? [])
            {
                cfg[key] = value?.DeepClone();
            }

            sc["config"] = cfg;
            var task = (JsonObject)PyJson.Parse("""
                {"id": "a", "title": "сделать a", "text": "сделать a", "state": "in_review",
                 "created_at": "2026-12-01T10:00:00+00:00", "pr": 1, "plan_approved": true,
                 "comments_floor": "2026-01-01T00:00:00+00:00"}
                """)!;
            foreach (var (key, value) in sc["task"] as JsonObject ?? [])
            {
                task[key] = value?.DeepClone();
            }

            sc["task"] = task;
            sc["answer"] ??= PyJson.Parse(Ok);
            output.Add(sc);
        }

        return output;
    }

    /// <summary><c>run_case</c> of the driver in C#.</summary>
    private static JsonObject RunCase(string bas, JsonObject sc)
    {
        var root = Path.Combine(bas, Py.Str(sc["name"]), "repo");
        Directory.CreateDirectory(Path.Combine(root, ".aiflow"));
        PyJson.Write(Path.Combine(root, ".aiflow", "config.json"), (JsonObject)sc["config"]!.DeepClone());
        var store = new Store(root);
        store.SaveTask((JsonObject)sc["task"]!.DeepClone());
        if (sc["pauses"] is JsonArray { Count: > 0 } pauses)
        {
            var q = store.Queue();
            var all = (JsonObject)q["pauses"]!;
            foreach (var reason in pauses)
            {
                all[Py.Str(reason)] = new JsonObject { ["at"] = "2026-01-01T00:00:00+00:00", ["until"] = null };
            }

            store.SaveQueue(q);
        }

        if (Py.Truthy(sc["reviewer_json"]))
        {
            PyJson.Write(Path.Combine(root, ".aiflow", "a", "reviewer.json"), (JsonObject)sc["reviewer_json"]!.DeepClone());
        }

        if (Py.Truthy(sc["workflow"]))
        {
            var dir = Directory.CreateDirectory(Path.Combine(root, ".github", "workflows")).FullName;
            File.WriteAllText(Path.Combine(dir, "ci.yml"), "name: CI\n");
        }

        var r = new FakeReviewRunner(root);
        foreach (var (key, value) in sc["pr"] as JsonObject ?? [])
        {
            r.Pr[key] = value?.DeepClone();
        }

        r.Reviews = [.. (sc["reviews"] as JsonArray ?? []).Select(x => (JsonObject)x!.DeepClone())];
        if (sc["files"] is JsonArray files)
        {
            r.Files = [.. files.Select(Py.Str)];
        }

        if (sc["checks"] is JsonArray checks)
        {
            r.Checks = [.. checks.Select(c => (JsonArray)c!.DeepClone())];
        }

        r.Behind = (int)(Py.Int(sc["behind"]) ?? 0);
        var briefs = new JsonArray();
        var commit = Py.AsString(sc["commit"]);
        var seams = new ReviewRoundSeams
        {
            RepoRoot = () => root,
            Which = name => name,
            OpencodeExe = () => "opencode",
            WorkTop = () => root,
            Runner = (_, _, _, _) => r,
            CallReviewer = (_, _, _, _, _, model, brief, _, _, _, _, resume) =>
            {
                briefs.Add(new JsonObject
                {
                    ["brief"] = brief,
                    ["resume"] = resume is { } x ? new JsonArray(x.Session, x.Input) : null,
                    ["model"] = model,
                });
                return (JsonObject)sc["answer"]!.DeepClone();
            },
            PatchId = ReviewMainTests.PatchId,
            CommitExists = (_, sha) => sha == commit,
            Sleep = _ => { },
        };
        var stdout = new StringWriter();
        var code = ReviewRound.Main(["--pr", "1"], stdout, new StringWriter(), seams);
        var state = Path.Combine(root, ".aiflow", "a");
        return new JsonObject
        {
            ["code"] = code,
            ["stdout"] = stdout.ToString(),
            ["calls"] = new JsonArray([.. r.Calls.Select(c => (JsonNode)new JsonArray([.. c.Select(x => (JsonNode)x)]))]),
            ["bodies"] = new JsonArray([.. r.Bodies.Select(x => (JsonNode)x)]),
            ["reviewer"] = briefs,
            ["review"] = Read(Path.Combine(state, "review.json")),
            ["report"] = Read(Path.Combine(state, "report.json")),
            ["approved"] = Read(Path.Combine(state, "approved.json")),
            ["phase"] = File.Exists(Path.Combine(state, "phase.json")),
        };
    }

    private static string? Read(string path) =>
        File.Exists(path) ? File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal) : null;

    /// <summary>The case as one line, with the times, the ids and the process id replaced.</summary>
    private static string Normalized(JsonNode? result)
    {
        var c = (JsonObject)result!.DeepClone();
        foreach (var key in new[] { "stdout", "review", "report", "approved" })
        {
            if (c[key] is JsonValue v && v.TryGetValue<string>(out var text))
            {
                c[key] = Pid().Replace(Stamp().Replace(text.Replace("\r\n", "\n", StringComparison.Ordinal), "\"$1\": \"<$1>\""), "\"pid\": 0");
            }
        }

        return PyJson.Line(c);
    }

    [GeneratedRegex("\"(at|since|rid|created_at|updated_at)\": \"[^\"]*\"")]
    private static partial Regex Stamp();

    [GeneratedRegex("\"pid\": \\d+")]
    private static partial Regex Pid();
}
