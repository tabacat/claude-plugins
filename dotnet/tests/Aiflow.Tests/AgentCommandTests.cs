using System.Text.Json.Nodes;
using Aiflow.Commands;
using Aiflow.Core;
using Aiflow.Service;
using Aiflow.Testing;

namespace Aiflow.Tests;

/// <summary><c>report</c>, <c>status</c>, <c>stats</c>, <c>after</c>, <c>model</c>, <c>approve</c>, <c>reply</c> and <c>amend</c>.</summary>
public sealed class AgentCommandTests : CliCase
{
    [Fact]
    public void ReportIsWrittenToTheTaskFolder()
    {
        Add("a");
        File.WriteAllText(Path.Combine(Tmp, "details.md"), "что сделано\r\nи как");
        var (code, stdout, _) = Run("report", "a", "--role", "worker", "--status", "ready_for_review", "--pr", "7",
            "--summary", "готово", "--details-file", "details.md");
        Assert.Equal(0, code);
        Assert.Equal("Отчёт записан: a worker ready_for_review\n", stdout);
        var rep = (JsonObject)AiflowJson.Read(Path.Combine(Store.Runs, "a", "report.json"))!;
        Assert.Equal(("worker", "ready_for_review", 7L, "готово"), (JsonRead.Str(rep["role"]), JsonRead.Str(rep["status"]), JsonRead.Int(rep["pr"]), JsonRead.Str(rep["summary"])));
        Assert.Equal("что сделано\nи как", JsonRead.Str(rep["details"]));
    }

    [Fact]
    public void GoalSessionReportsItsDecisionsAboutStoppedTasks()
    {
        Add("g", new JsonObject { ["kind"] = "goal", ["state"] = "goal_waiting" });
        File.WriteAllText(Path.Combine(Tmp, "decisions.json"), """[{"task": "a", "action": "retry", "note": "use SQLite"}]""");
        Assert.Equal(0, Resolve("g").Code);
        var rep = (JsonObject)AiflowJson.Read(Path.Combine(Store.Runs, "g", "report.json"))!;
        Assert.Equal("resolve", JsonRead.Str(rep["status"]));
        Assert.Equal("a", Assert.Single(GoalActions.Parse(JsonRead.Str(rep["details"]))).Task);
    }

    [Fact]
    public void WrongDecisionsAreRefusedBeforeTheReportIsWritten()
    {
        Add("g", new JsonObject { ["kind"] = "goal", ["state"] = "goal_waiting" });
        Add("a");
        File.WriteAllText(Path.Combine(Tmp, "decisions.json"), """[{"task": "a", "action": "merge"}]""");
        var (code, _, stderr) = Resolve("g");
        Assert.NotEqual(0, code);
        Assert.Contains("retry, allow_paths, leave", stderr);

        // only the session of a goal decides
        File.WriteAllText(Path.Combine(Tmp, "decisions.json"), """[{"task": "a", "action": "retry"}]""");
        Assert.NotEqual(0, Resolve("a").Code);
        Assert.NotEqual(0, Resolve("g", "worker").Code);
        Assert.False(File.Exists(Path.Combine(Store.Runs, "g", "report.json")));
        Assert.False(File.Exists(Path.Combine(Store.Runs, "a", "report.json")));
    }

    private (int Code, string Out, string Err) Resolve(string id, string role = "planner") =>
        Run("report", id, "--role", role, "--status", "resolve", "--summary", "решено", "--details-file", "decisions.json");

    [Fact]
    public void ReportWakesTheService()
    {
        Add("a");
        PanelUrl = Base;
        string[] args = ["report", "a", "--role", "planner", "--status", "plan_ready", "--pr", "1", "--summary", "вопрос снят"];
        Assert.Equal(0, Run(args).Code);
        Assert.Empty(Pokes); // no service: the pass of the session takes the report
        var service = new FileLock(Path.Combine(Store.Runs, "monitor.lock"));
        Assert.True(service.Acquire());
        try
        {
            Assert.Equal(0, Run(args).Code);
        }
        finally
        {
            service.Release();
        }

        Assert.Equal([PanelLinks.ProjectKey(Root)], Pokes);
    }

    [Fact]
    public void StatusJsonHasTheTasksAndTheStats()
    {
        Add("a");
        Add("b", new JsonObject { ["state"] = "planning" });
        var (code, stdout, _) = Run("status", "--json");
        Assert.Equal(0, code);
        var state = (JsonObject)AiflowJson.Parse(stdout)!;
        Assert.Equal(["a", "b"], ((JsonArray)state["tasks"]!).Select(t => JsonRead.Str(t!["id"])).Order());
        Assert.True(state.ContainsKey("stats"));
        Assert.True(state.ContainsKey("paused"));
        Assert.Contains("\n  \"tasks\": [\n", stdout); // indented by 2
    }

    [Fact]
    public void StatusTextNamesTheTasks()
    {
        Add("export", new JsonObject { ["pr"] = 7 });
        var (code, stdout, _) = Run("status");
        Assert.Equal(0, code);
        Assert.Contains("export", stdout);
        Assert.Contains("#7", stdout);
    }

    [Fact]
    public void StatusActiveLeavesOutTheFinishedTasksAndGivesTheLinks()
    {
        Add("shipped", new JsonObject { ["state"] = "merged" });
        Add("dropped", new JsonObject { ["state"] = "cancelled" });
        Assert.Contains("Незавершённых задач нет.", Run("status", "--active").Out);

        Add("export", new JsonObject { ["state"] = "in_progress" });
        Add("question", new JsonObject { ["state"] = "answered", ["kind"] = "ask" }); // a follow-up goes to its session
        var text = Run("status", "--active").Out;
        Assert.Contains("export", text);
        Assert.Contains("question", text);
        Assert.DoesNotContain("shipped", text);
        Assert.DoesNotContain("dropped", text);
        Assert.Contains("ссылка", text);

        var state = (JsonObject)AiflowJson.Parse(Run("status", "--active", "--json").Out)!;
        Assert.Equal(["export", "question"], ((JsonArray)state["tasks"]!).Select(t => JsonRead.Str(t!["id"])).Order());
        Assert.Contains("shipped", Run("status").Out);
    }

    [Fact]
    public void StatusAsksGhForTheRepositoryAddressOnlyOnce()
    {
        Add("export", new JsonObject { ["pr"] = 7 });
        string PrUrl() => JsonRead.Str(((JsonArray)AiflowJson.Parse(Run("status", "--json").Out)!["tasks"]!)[0]!["pr_url"]);
        Assert.Equal("https://example.test/o/r/pull/7", PrUrl());
        Assert.Equal("https://example.test/o/r", RepoUrls.Known(Store.Root));

        RepoUrls.Save(Store.Root, "https://example.test/kept/r"); // differs from the answer of gh: the kept one is used
        Assert.Equal("https://example.test/kept/r/pull/7", PrUrl());
    }

    [Fact]
    public void StatsJsonCountsTheTasks()
    {
        Add("m", new JsonObject { ["state"] = "merged", ["created_at"] = Ago(60) });
        Add("old", new JsonObject { ["state"] = "merged", ["created_at"] = Ago(40 * 24 * 60) });
        var month = (JsonObject)AiflowJson.Parse(Run("stats", "--json").Out)!;
        Assert.Equal(1, JsonRead.Int(month["tasks"]));
        var all = (JsonObject)AiflowJson.Parse(Run("stats", "--json", "--days", "0").Out)!;
        Assert.Equal(2, JsonRead.Int(all["tasks"]));
    }

    [Fact]
    public void StatsCommandPrintsTheSummary()
    {
        Add("m1", new JsonObject
        {
            ["state"] = "merged",
            ["created_at"] = Ago(90),
            ["history"] = new JsonArray(
                Step(80, "new", "in_review"), Step(70, "in_review", "needs_human", "x", "ci"), Step(60, "needs_human", "in_review"),
                Step(30, "in_review", "merged")),
        });
        var (code, text, _) = Run("stats", "--days", "30");
        Assert.Equal(0, code);
        Assert.Contains("Уходили к человеку: 1 из 1 (100%), всего 1 раз", text);
        Assert.Contains("CI не удалось починить", text);
        Assert.Contains("От постановки до готовности: медиана 1.0 ч", text);
        Assert.Contains("40 мин  ревью (1)", text);
    }

    [Fact]
    public void AfterAddsAndRemovesTheDependency()
    {
        Add("a");
        Add("b");
        var (code, stdout, _) = Run("after", "a", "b");
        Assert.Equal(0, code);
        Assert.Equal("a начнётся после b (планирование — когда она пойдёт на ревью, работа — после её мержа)\n", stdout);
        Assert.Equal(["b"], ((JsonArray)Task("a")["depends_on"]!).Select(JsonRead.Str));
        (code, stdout, _) = Run("after", "a", "b", "--remove");
        Assert.Equal(0, code);
        Assert.Equal("a: больше не ждёт b\n", stdout);
        Assert.Empty((JsonArray)Task("a")["depends_on"]!);
    }

    [Fact]
    public void ModelDefaultReturnsTheProjectSetting()
    {
        Add("a", new JsonObject { ["planner_model"] = "fable" });
        var (code, stdout, _) = Run("model", "a", "--planner", "default");
        Assert.Equal(0, code);
        Assert.Equal("a: всё по настройкам проекта\n", stdout);
        Assert.False(Task("a").ContainsKey("planner_model"));
        var history = (JsonObject)((JsonArray)Task("a")["history"]!)[^1]!;
        Assert.Equal("модели: planner_model=по умолчанию", JsonRead.Str(history["note"]));
        Tick();
        Assert.Equal("opus", JsonRead.Str(Claude.Launched[^1]["model"]));
    }

    [Fact]
    public void ModelCanBeSetForAQueuedTask()
    {
        Store.Command(new JsonObject { ["cmd"] = "pause" });
        Tick();
        Add("a");
        var (code, stdout, _) = Run("model", "a", "--planner", "fable", "--worker", "claude-opus-5-5", "--worker-effort", "MAX");
        Assert.Equal(0, code);
        Assert.Equal("a: planner_model = fable, worker_model = claude-opus-5-5, worker_effort = max\n", stdout);
        Store.Command(new JsonObject { ["cmd"] = "resume" });
        Tick();
        Assert.Equal("fable", JsonRead.Str(Claude.Launched[^1]["model"]));
        Report("a", "planner", "delegate", summary: "мелочь");
        Tick();
        var worker = Claude.Launched[^1];
        Assert.Equal(("aiflow:worker", "claude-opus-5-5", "max"), (JsonRead.Str(worker["agent"]), JsonRead.Str(worker["model"]), JsonRead.Str(worker["effort"])));
    }

    [Fact]
    public void TheContextWindowOfATaskGoesToItsSessionAndDefaultRemovesIt()
    {
        Store.Command(new JsonObject { ["cmd"] = "pause" });
        Tick();
        Add("a");
        var (code, stdout, _) = Run("model", "a", "--planner-context", "200k", "--worker-context", "1M");
        Assert.Equal(0, code);
        Assert.Equal("a: planner_context = 200000, worker_context = 1000000\n", stdout);
        Run("model", "a", "--worker-context", "default");
        Assert.False(Task("a").ContainsKey("worker_context"));
        Store.Command(new JsonObject { ["cmd"] = "resume" });
        Tick();
        Assert.Equal(200000, JsonRead.Int(Claude.Launched[^1]["window"]));
    }

    [Fact]
    public void SettingAModelForARunningPlannerWarns()
    {
        Add("a");
        Tick();
        var (code, stdout, _) = Run("model", "a", "--planner", "fable", "--worker", "opus");
        Assert.Equal(0, code);
        var lines = stdout.TrimEnd('\n').Split('\n');
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("Внимание: планировщик этой задачи уже запущен", lines[1]);
        Assert.Equal("fable", JsonRead.Str(Task("a")["planner_model"]));
    }

    [Fact]
    public void BadModelValuesAreRejected()
    {
        Add("a");
        Assert.Contains("укажите", Assert.Throws<AiflowError>(() => ModelCommand.SetModels(Store, "a", [])).Message);
        Assert.Equal("aiflow: укажите, что менять: --planner, --planner-effort, --planner-context, --worker, "
                     + "--worker-effort, --worker-context (или --designer, --designer-effort, --designer-context)\n", Run("model", "a").Err);
        Assert.Contains("effort", Run("model", "a", "--worker-effort", "huge").Err);
        Assert.Contains("worker_context", Run("model", "a", "--worker-context", "50k").Err);
        Patch("a", new JsonObject { ["state"] = "merged" });
        Assert.Contains("завершена", Assert.Throws<AiflowError>(() => ModelCommand.SetModels(Store, "a", [("planner_model", "fable")])).Message);
    }

    [Fact]
    public void ApproveAddsTheLabel()
    {
        Add("a", new JsonObject { ["state"] = "plan_review", ["pr"] = 7 });
        Gh.AddPr(7, "a");
        var (code, stdout, _) = Run("approve", "a");
        Assert.Equal(0, code);
        Assert.Equal("План a одобрен (PR #7).\n", stdout);
        Assert.Contains("plan-approved", Gh.Labels(7));
    }

    [Fact]
    public void ReplyPostsToTheThreadFromTheCurrentFolder()
    {
        Runner.Answer = call => call.Cmd.Contains("view")
            ? RecordingRunner.Result(call, stdout: "acme/webshop\n")
            : RecordingRunner.Result(call);
        File.WriteAllText(Path.Combine(Tmp, "reply.md"), "fixed: renamed\r\n");
        var (code, stdout, _) = Run("reply", "--pr", "5", "--comment-id", "77", "--body-file", "reply.md");
        Assert.Equal(0, code);
        Assert.Equal("Ответ отправлен в тред 77.\n", stdout);
        var post = Runner.Calls[^1];
        Assert.Equal(["gh", "api", "--method", "POST", "repos/acme/webshop/pulls/5/comments/77/replies", "-f", "body=<!-- ai-review-reply -->\nfixed: renamed\n"], post.Cmd);
        Assert.Equal(Tmp, post.Cwd);
        Assert.All(Runner.Calls, c => Assert.Equal(Tmp, c.Cwd));
        // the marker that is already there is not added again
        File.WriteAllText(Path.Combine(Tmp, "reply.md"), "<!-- ai-review-reply -->\nfixed\n");
        Run("reply", "--pr", "5", "--comment-id", "77", "--body-file", "reply.md");
        Assert.Equal("body=<!-- ai-review-reply -->\nfixed\n", Runner.Calls[^1].Cmd[^1]);
    }

    [Fact]
    public void ReplyThatFailsSaysWhy()
    {
        Runner.Answer = call => call.Cmd.Contains("view")
            ? RecordingRunner.Result(call, stdout: "acme/webshop")
            : RecordingRunner.Result(call, 1, stderr: "HTTP 404: Not Found\n");
        File.WriteAllText(Path.Combine(Tmp, "reply.md"), "x");
        var (code, _, stderr) = Run("reply", "--pr", "5", "--comment-id", "77", "--body-file", "reply.md");
        Assert.Equal(1, code);
        Assert.Equal("aiflow: ответ в тред не отправлен: HTTP 404: Not Found\n", stderr);
    }

    [Fact]
    public void AmendReachesThePlanner()
    {
        Add("a");
        Tick();
        var (code, stdout, _) = Run("amend", "a", "даты", "по", "ISO");
        Assert.Equal(0, code);
        Assert.EndsWith("a: дополнение принято — его получит планировщик.\n", stdout);
        Assert.Equal("даты по ISO", LastAmendment("a"));
    }

    [Fact]
    public void AmendTakesTheTextFromStdin()
    {
        Add("a");
        var (code, _, _) = RunWithInput("из stdin\r\n", "amend", "a", "--file", "-");
        Assert.Equal(0, code);
        Assert.Equal("из stdin", LastAmendment("a"));
    }

    [Fact]
    public void EnglishErrorsOfAmendAndApprove()
    {
        SetLang("en");
        Add("a");
        var amend = Run("amend", "a");
        Assert.Equal(1, amend.Code);
        Assert.Contains("empty amendment", amend.Err);
        var approve = Run("approve", "a");
        Assert.Equal(1, approve.Code);
        Assert.Contains("task a has no PR with a plan", approve.Err);
    }

    private string LastAmendment(string tid) => JsonRead.Str(((JsonArray)Task(tid)["amendments"]!)[^1]!["text"]);

    private static JsonObject Step(double minutes, string from, string to, string note = "", string? reason = null)
    {
        var h = new JsonObject { ["at"] = Ago(minutes), ["from"] = from, ["to"] = to, ["note"] = note };
        if (reason is not null)
        {
            h["code"] = reason;
        }

        return h;
    }
}
