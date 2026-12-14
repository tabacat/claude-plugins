using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Queue.Review;
using Aiflow.Queue.Tests.Review;

namespace Aiflow.Queue.Tests.Parity;

/// <summary>
/// The reviewer of <c>review.py</c> and its C# port do the same: the <c>opencode run</c> command lines and their stdin
/// (a new session, the plan, a resumed and a lost session, the repair, the <c>--pure</c> fallback, the private flags of
/// opencode 2, with and without <c>--model</c>), and the stdout, the file and the comment of <c>aiflow review-plan</c>.
/// The cases of <c>review_parity.py</c> run here in C# too.
/// </summary>
[Collection(ProcessStateCollection.Name)]
public sealed partial class ReviewParityTests : RussianTests
{
    private const string PlanAnswer = """{"summary": "план годный", "findings": [{"severity": "nit", "text": "уточнить"}]}""";

    private readonly TempProject _python = new();
    private readonly TempProject _csharp = new();

    public override void Dispose()
    {
        _python.Dispose();
        _csharp.Dispose();
        base.Dispose();
    }

    [SkippableFact]
    public void ReviewerAndPlanReviewMatchPython()
    {
        if (TestPython.Command is null)
        {
            Assert.False(TestPython.Required, TestPython.MissingInCi);
            Skip.If(true, "no Python 3.10+");
        }

        var work = Directory.CreateDirectory(Path.Combine(_csharp.Tmp, "work")).FullName;
        foreach (var p in new[] { _python, _csharp })
        {
            Probe.AddTask(p.Store, "a", new JsonObject { ["state"] = "plan_check", ["pr"] = 1, ["text"] = "сделать экспорт в CSV" });
            Probe.AddTask(p.Store, "b", new JsonObject { ["state"] = "in_progress", ["title"] = "Импорт" });
            Probe.AddTask(p.Store, "c", new JsonObject { ["state"] = "merged" });
        }

        var driver = Path.Combine(AppContext.BaseDirectory, "Parity", "review_parity.py");
        var r = ProcessRunner.RunTree([.. TestPython.Command!, driver, work, _python.Root], timeoutSeconds: 120,
            env: TestPython.DriverEnvironment(Path.Combine(_python.Tmp, "home")));
        Assert.True(r.ExitCode == 0, r.Stderr);
        var python = (JsonObject)PyJson.Parse(r.Stdout)!;

        Assert.Equal(Lines(python["calls"]), Lines(CallCases(work)));
        Assert.Equal(Lines(python["plan"]), Lines(PlanCases(_csharp.Root)));
    }

    private static List<string> Lines(JsonNode? cases) =>
        ((JsonObject)cases!).Select(c => c.Key + ": " + PyJson.Line(c.Value)).ToList();

    private static JsonObject Ok(List<JsonObject> events) => new() { ["code"] = 0, ["events"] = new JsonArray([.. events]), ["err"] = string.Empty };

    private static JsonObject Fail(string err) => new() { ["code"] = 1, ["events"] = new JsonArray(), ["err"] = err };

    private static List<JsonObject> Plan()
    {
        var events = Probe.Events();
        events[4] = Probe.Text(PlanAnswer);
        return events;
    }

    /// <summary>The cases of <c>CASES</c>.</summary>
    private static JsonObject CallCases(string work)
    {
        var cases = new (string Name, long Rnd, string Model, bool Plan, (string, string)? Resume, string[] Private, JsonObject[] Replies)[]
        {
            ("new", 1, "m/x", false, null, [], [Ok(Probe.Events())]),
            ("no_model", 1, string.Empty, false, null, [], [Ok(Probe.Events())]),
            ("plan", 1, "m/x", true, null, [], [Ok(Plan())]),
            ("resumed", 2, "m/x", false, ("ses_round1", "what changed"), [], [Ok(Probe.Events())]),
            ("resume_lost", 2, "m/x", false, ("ses_gone", "what changed"), [], [Fail("Error: Session not found"), Ok(Probe.Events())]),
            ("repair", 1, "m/x", false, null, [], [Ok(Probe.Slice(0, 3)), Ok(Probe.Slice(3))]),
            ("pure", 1, "m/x", false, null, [], [Fail("plugin crashed"), Ok(Probe.Events())]),
            ("private", 1, "m/x", false, null, ["--port", "4096"], [Fail("plugin crashed"), Ok(Probe.Events())]),
            ("private_plan_resumed", 3, string.Empty, true, ("ses_p", "again"), ["--port", "4096"], [Ok(Plan())]),
        };
        var output = new JsonObject();
        foreach (var c in cases)
        {
            var calls = new JsonArray();
            StreamResult Stream(IReadOnlyList<string> cmd, IReadOnlyDictionary<string, string>? env, string cwd, string input,
                double timeout, double idle, Action<JsonObject>? onEvent, Func<bool>? cancel)
            {
                var reply = c.Replies[calls.Count];
                calls.Add(new JsonObject
                {
                    ["argv"] = new JsonArray([.. cmd.Select(x => (JsonNode)x)]),
                    ["input"] = input,
                    ["cwd"] = Reviewer.SameDir(cwd, work) ? "<cwd>" : cwd,
                    ["config"] = Path.GetFileName(env!["OPENCODE_CONFIG"]),
                });
                var events = ((JsonArray)reply["events"]!).Select(e => (JsonObject)e!.DeepClone()).ToList();
                foreach (var e in events)
                {
                    onEvent?.Invoke(e);
                }

                return new StreamResult((int)reply["code"]!, events, string.Empty, Py.Str(reply["err"]));
            }

            var r = new FakeRunner(work) { Private = c.Private };
            var tmp = Directory.CreateTempSubdirectory("aiflow-parity-").FullName;
            JsonObject result;
            try
            {
                var answer = Reviewer.CallReviewer(r, new ReviewContext(), 7, c.Rnd, 5, c.Model, "full brief", tmp, plan: c.Plan,
                    resume: c.Resume, stream: Stream, templates: FakeOpencode.Templates);
                result = new JsonObject { ["calls"] = calls, ["answer"] = answer };
            }
#pragma warning disable CA1031 // the error is a result of the case
            catch (Exception e)
#pragma warning restore CA1031
            {
                result = new JsonObject { ["calls"] = calls, ["error"] = e.Message };
            }
            finally
            {
                Directory.Delete(tmp, true);
            }

            output[c.Name] = result;
        }

        return output;
    }

    /// <summary>The cases of <c>PLAN_CASES</c>.</summary>
    private static JsonObject PlanCases(string root)
    {
        var cases = new (string Name, string State, object Answer, long Pr)[]
        {
            ("clean", "OPEN", """{"summary": "ок", "findings": []}""", 1),
            ("findings", "OPEN", """
                {"summary": "есть ошибка", "findings": [
                  {"severity": "blocking", "section": "Files", "text": "нет src/x.py"},
                  {"severity": "странное", "text": "без раздела"}, {"severity": "nit", "text": "  "}, "мусор"]}
                """, 1),
            ("error", "OPEN", new ReviewError("ревьюер не вернул валидный JSON"), 1),
            ("closed", "CLOSED", """{"summary": "ок", "findings": []}""", 1),
            ("no_task", "OPEN", """{"summary": "", "findings": [{"severity": "question", "section": "Risks", "text": "а если?"}]}""", 9),
        };
        var output = new JsonObject();
        var path = new Store(root).PlanReviewPath("a");
        foreach (var c in cases)
        {
            var comments = new JsonArray();
            var briefs = new JsonArray();
            var runner = new FakeRunner(root, cmd =>
            {
                var a = cmd.Skip(1).ToList();
                if (a.Take(2).SequenceEqual(["pr", "view"]))
                {
                    return new ProcessResult(cmd, 0, PyJson.Line(new JsonObject { ["state"] = c.State, ["title"] = "t" }), string.Empty);
                }

                Assert.Equal(["pr", "comment"], a.Take(2));
                comments.Add(Lf(File.ReadAllText(a[a.IndexOf("--body-file") + 1])));
                return new ProcessResult(cmd, 0, string.Empty, string.Empty);
            });
            var seams = new PlanReviewSeams
            {
                RepoRoot = () => root,
                Which = name => name,
                OpencodeExe = () => "opencode",
                WorkTop = () => root,
                Runner = (_, _, _) => runner,
                CallReviewer = (r, ctx, n, model, brief, tmp, idle) =>
                {
                    briefs.Add(brief);
                    return c.Answer is Exception e ? throw e : (JsonObject)PyJson.Parse((string)c.Answer)!;
                },
            };
            File.Delete(path);
            var stdout = new StringWriter();
            var code = PlanReview.Main(["--pr", c.Pr.ToString(System.Globalization.CultureInfo.InvariantCulture)], stdout,
                new StringWriter(), seams);
            output[c.Name] = new JsonObject
            {
                ["code"] = code,
                ["stdout"] = At().Replace(stdout.ToString(), "\"at\": \"<at>\""),
                ["file"] = File.Exists(path) ? At().Replace(Lf(File.ReadAllText(path)), "\"at\": \"<at>\"") : null,
                ["comments"] = comments,
                ["briefs"] = briefs,
            };
        }

        return output;
    }

    private static string Lf(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal);

    [GeneratedRegex("\"at\": \"[^\"]*\"")]
    private static partial Regex At();
}
