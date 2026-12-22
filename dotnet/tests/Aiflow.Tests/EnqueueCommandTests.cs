using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Commands;
using Aiflow.Core;

namespace Aiflow.Tests;

/// <summary>
/// <c>aiflow enqueue</c>: the input, the batch rules and the dependencies (<c>Dependencies</c> of
/// <c>test_dispatcher.py</c>), the words of the user (<c>UserMessageGoesWhole</c>) and the tasks of a goal
/// (<c>test_goal.py</c>).
/// </summary>
public sealed class EnqueueCommandTests : CliCase
{
    private const string Message = "Сделай экспорт в CSV. Ещё: даты пиши по ISO, а разделитель — точка с запятой, "
                                   + "потому что Excel у бухгалтерии русский.";

    [Fact]
    public void FileWithABomIsReadAsUtf8()
    {
        var path = Path.Combine(Tmp, "tasks.json");
        File.WriteAllText(path, "{\"id\": \"a\", \"text\": \"сделать экспорт\"}", new UTF8Encoding(true));
        var (code, stdout, _) = Run("enqueue", path);
        Assert.Equal(0, code);
        Assert.StartsWith("В очереди: 1 — a\n", stdout);
        Assert.Equal("сделать экспорт", JsonRead.Str(Task("a")["text"]));
    }

    [Fact]
    public void StdinIsReadAsUtf8WithOrWithoutABom()
    {
        byte[] bom = [0xEF, 0xBB, 0xBF];
        Assert.Equal(0, RunWithBytes([.. bom, .. Encoding.UTF8.GetBytes("{\"id\": \"a\", \"text\": \"тест\"}")], "enqueue").Code);
        Assert.Equal(0, RunWithBytes(Encoding.UTF8.GetBytes("{\"id\": \"b\", \"text\": \"тест\"}"), "enqueue", "-").Code);
        Assert.Equal(("тест", "тест"), (JsonRead.Str(Task("a")["text"]), JsonRead.Str(Task("b")["text"])));
    }

    [Fact]
    public void TextThatIsNotUtf8IsRefused()
    {
        var cp1251 = new byte[] { 0x7B, 0x22, 0x69, 0x64, 0x22, 0x3A, 0x22, 0x61, 0x22, 0x2C, 0x22, 0x74, 0x65, 0x78, 0x74, 0x22, 0x3A, 0x22, 0xF2, 0xE5, 0xF1, 0xF2, 0x22, 0x7D };
        var (code, _, stderr) = RunWithBytes(cp1251, "enqueue");
        Assert.Equal(1, code);
        Assert.StartsWith("aiflow: задачи должны быть в UTF-8", stderr);
        Assert.Empty(Store.Tasks());
        var json = RunWithInput("{not json", "enqueue");
        Assert.Equal(1, json.Code);
        Assert.StartsWith("aiflow: задачи — не JSON", json.Err);
    }

    [Fact]
    public void SeveralTasksInOneCallNeedTheSeparateFlag()
    {
        // test_several_tasks_in_one_call_need_the_separate_flag of test_dispatcher.py
        var two = WriteTasks(new JsonArray(new JsonObject { ["id"] = "x1", ["text"] = "one" }, new JsonObject { ["id"] = "x2", ["text"] = "two" }));
        var (code, _, stderr) = Run("enqueue", two);
        Assert.Equal(1, code);
        Assert.StartsWith("aiflow: 2 tasks in one call, nothing is queued.", stderr);
        Assert.Contains("numbered list", stderr);
        Assert.Contains("/aiflow:intake", stderr);
        Assert.Contains("`aiflow intake-rules`", stderr);
        Assert.DoesNotContain("SKILL.md", stderr);
        Assert.Null(Store.Task("x1"));
        Assert.Equal(0, Run("enqueue", two, "--separate").Code);
        Assert.NotNull(Store.Task("x2"));
        Assert.Equal(0, Run("enqueue", WriteTasks(new JsonObject { ["id"] = "x3", ["text"] = "alone" })).Code);
        Assert.NotNull(Store.Task("x3"));
    }

    [Fact]
    public void ATaskTakesItsContextWindowFromTextOrNumber()
    {
        var tasks = WriteTasks(new JsonArray(
            new JsonObject { ["id"] = "c1", ["text"] = "one", ["worker_context"] = "1M" },
            new JsonObject { ["id"] = "c2", ["text"] = "two", ["planner_context"] = 200000 }));
        Assert.Equal(0, Run("enqueue", tasks, "--separate").Code);
        Assert.Equal("1000000", JsonRead.Str(Task("c1")["worker_context"]));
        Assert.Equal("200000", JsonRead.Str(Task("c2")["planner_context"]));
    }

    [Fact]
    public void CycleDetection()
    {
        // Dependencies.test_cycle_detection of test_dispatcher.py
        static JsonObject Mk(string id, params string[] deps) =>
            new() { ["id"] = id, ["depends_on"] = new JsonArray([.. deps.Select(d => (JsonNode?)d)]) };
        Assert.Empty(EnqueueCommand.DependencyCycle([Mk("a", "b"), Mk("b", "c"), Mk("c")]));
        Assert.Equal(["a", "a"], EnqueueCommand.DependencyCycle([Mk("a", "a")]));
        var cycle = EnqueueCommand.DependencyCycle([Mk("a", "b"), Mk("b", "c"), Mk("c", "a"), Mk("d", "x")]);
        Assert.Equal(cycle[0], cycle[^1]);
        Assert.Equal(["a", "b", "c"], cycle.ToHashSet().Order());
    }

    [Fact]
    public void EnqueueRejectsACycleAndACancelledDependency()
    {
        // Dependencies.test_enqueue_rejects_a_cycle_and_a_cancelled_dependency of test_dispatcher.py
        var loop = WriteTasks(new JsonArray(
            new JsonObject { ["id"] = "a", ["text"] = "t", ["depends_on"] = new JsonArray("b") },
            new JsonObject { ["id"] = "b", ["text"] = "t", ["depends_on"] = new JsonArray("a") }));
        Assert.Contains("цикл", Run("enqueue", loop, "--separate").Err);
        Assert.Empty(Store.Tasks());
        Add("old", new JsonObject { ["state"] = "cancelled" });
        var cancelled = WriteTasks(new JsonObject { ["id"] = "n", ["text"] = "t", ["depends_on"] = new JsonArray("old") });
        Assert.Contains("снята", Run("enqueue", cancelled).Err);
        var chain = WriteTasks(new JsonArray(
            new JsonObject { ["id"] = "x", ["text"] = "t" },
            new JsonObject { ["id"] = "y", ["text"] = "t", ["depends_on"] = new JsonArray("x") }));
        Assert.Equal(0, Run("enqueue", chain, "--separate").Code);
        Assert.Equal(["old", "x", "y"], Store.Tasks().Select(t => JsonRead.Str(t["id"])).Order());
    }

    [Fact]
    public void TaskOfTheQueueIsNotQueuedTwice()
    {
        Add("a");
        var (code, _, stderr) = Run("enqueue", WriteTasks(new JsonObject { ["id"] = "a", ["text"] = "again" }));
        Assert.Equal(1, code);
        Assert.Equal("aiflow: задача a уже есть в очереди\n", stderr);
    }

    [Fact]
    public void FinishedTaskWithTheSameIdGoesToTheArchive()
    {
        Add("a", new JsonObject { ["state"] = "merged" });
        File.WriteAllText(Path.Combine(Store.Runs, "a", "report.json"), "{}");
        Assert.Equal(0, Run("enqueue", WriteTasks(new JsonObject { ["id"] = "a", ["text"] = "again" })).Code);
        Assert.Equal("new", State("a"));
        var archived = Assert.Single(Directory.GetDirectories(Path.Combine(Store.Runs, ".archive")));
        Assert.StartsWith("a-", Path.GetFileName(archived));
        Assert.True(File.Exists(Path.Combine(archived, "report.json")));
    }

    [Fact]
    public void FinishedTaskWhoseFolderIsAFileGoesToTheArchiveToo()
    {
        Add("a", new JsonObject { ["state"] = "merged" });
        var old = Path.Combine(Store.Runs, "a");
        Directory.Delete(old, recursive: true);
        File.WriteAllText(old, "x");
        Assert.Equal(0, Run("enqueue", WriteTasks(new JsonObject { ["id"] = "a", ["text"] = "again" })).Code);
        Assert.Equal("new", State("a"));
        var archived = Assert.Single(Directory.GetFiles(Path.Combine(Store.Runs, ".archive")));
        Assert.Equal("x", File.ReadAllText(archived));
    }

    [Fact]
    public void SplitQueuesTheOtherPartsOfATask()
    {
        // Dependencies.test_split_queues_the_other_parts_of_a_task of test_dispatcher.py (the enqueue half; the
        // build_state and split_note halves are in the View and Queue tests)
        var parts = WriteTasks(new JsonArray(
            new JsonObject { ["id"] = "p2", ["text"] = "вторая часть", ["depends_on"] = new JsonArray("big") },
            new JsonObject { ["id"] = "p3", ["text"] = "третья часть", ["depends_on"] = new JsonArray("p2") }));
        var missing = Run("enqueue", "--split-of", "big", parts);
        Assert.Equal(1, missing.Code);
        Assert.Contains("no task big", missing.Err);
        Assert.Empty(Store.Tasks());
        Add("big");
        Patch("big", new JsonObject { ["ui"] = "docs/design", ["worker_model"] = "opus", ["pr"] = 7 });
        // the parts need no --separate
        Assert.Equal(0, Run("enqueue", "--split-of", "big", "--title", "Первая часть", parts).Code);
        var (p2, p3, big) = (Task("p2"), Task("p3"), Task("big"));
        Assert.Equal(("big", "docs/design", "opus"), (JsonRead.Str(p2["split_of"]), JsonRead.Str(p2["ui"]), JsonRead.Str(p2["worker_model"])));
        Assert.Equal(["big"], ((JsonArray)p2["depends_on"]!).Select(JsonRead.Str));
        Assert.Equal("big", JsonRead.Str(p3["split_of"]));
        Assert.Equal(["p2"], ((JsonArray)p3["depends_on"]!).Select(JsonRead.Str));
        Assert.Equal(["p2", "p3"], ((JsonArray)big["split_into"]!).Select(JsonRead.Str));
        Assert.Equal("Первая часть", JsonRead.Str(big["title"]));
        var split = (JsonObject)((JsonArray)big["history"]!)[^1]!;
        Assert.Equal("split", JsonRead.Str(split["event"]));
        Assert.Equal(["p2", "p3"], ((JsonArray)split["into"]!).Select(JsonRead.Str));
        Patch("big", new JsonObject { ["state"] = "merged" });
        var merged = Run("enqueue", "--split-of", "big", WriteTasks(new JsonObject { ["id"] = "p4", ["text"] = "ещё" }));
        Assert.Equal(1, merged.Code);
        Assert.Contains("no task big", merged.Err);
        Assert.Null(Store.Task("p4"));
    }

    [Fact]
    public void OnlyOneTaskFixesTheBaseBranch()
    {
        // Dependencies.test_only_one_task_fixes_the_base_branch of test_dispatcher.py
        Assert.Equal(0, Run("enqueue", "--separate", WriteTasks(new JsonArray(
            new JsonObject { ["id"] = "fix-ci", ["text"] = "почини CI на master", ["base_fix"] = true },
            new JsonObject { ["id"] = "talk", ["text"] = "обсудим", ["kind"] = "discuss", ["base_fix"] = true },
            new JsonObject { ["id"] = "plain", ["text"] = "обычная", ["base_fix"] = "yes" }))).Code);
        Assert.True(JsonRead.Truthy(Task("fix-ci")["base_fix"]));
        Assert.False(Task("talk").ContainsKey("base_fix")); // a discussion fixes nothing
        Assert.False(Task("plain").ContainsKey("base_fix"));
        var second = Run("enqueue", WriteTasks(new JsonObject { ["id"] = "fix-ci-2", ["text"] = "поправь CI", ["base_fix"] = true }));
        Assert.Equal(1, second.Code);
        Assert.Contains("fix-ci already fixes the red base branch", second.Err);
        Assert.Null(Store.Task("fix-ci-2"));
    }

    [Fact]
    public void UsersMessageIsAttachedWhenTheCoordinatorRetoldIt()
    {
        // UserMessageGoesWhole.test_the_users_message_is_attached_when_the_coordinator_retold_it of test_dispatcher.py
        Said("coord", Message);
        Assert.Equal(0, Run("enqueue", WriteTasks(new JsonObject { ["id"] = "csv", ["text"] = "Экспорт в CSV" })).Code);
        Assert.Equal(Message, JsonRead.Str(Task("csv")["user_message"]));
        Assert.False(File.Exists(PromptsFile("coord"))); // does not go to the next task
        Assert.Equal(0, Run("enqueue", WriteTasks(new JsonObject { ["id"] = "next", ["text"] = "другое" })).Code);
        Assert.False(Task("next").ContainsKey("user_message"));
    }

    [Fact]
    public void ReplyToTheCoordinatorsQuestionGoesToo()
    {
        Said("coord", Message, "Для всех отчётов");
        Run("enqueue", WriteTasks(new JsonObject { ["id"] = "csv", ["text"] = Message }));
        Assert.Equal(Message + "\n\nДля всех отчётов", JsonRead.Str(Task("csv")["user_message"]));
    }

    [Fact]
    public void NothingIsAttachedWhenTheTextAlreadyHasTheMessage()
    {
        Said("coord", Message);
        Run("enqueue", WriteTasks(new JsonObject { ["id"] = "csv", ["text"] = Message + "\n\nУточнение: все отчёты." }));
        Assert.False(Task("csv").ContainsKey("user_message"));
    }

    [Fact]
    public void SplitMessageGivesEachTaskOnlyItsPart()
    {
        Said("coord", Message);
        Run("enqueue", "--separate", WriteTasks(new JsonArray(
            new JsonObject { ["id"] = "a", ["text"] = "экспорт" }, new JsonObject { ["id"] = "b", ["text"] = "даты" })));
        Assert.False(Task("a").ContainsKey("user_message"));
        Assert.False(Task("b").ContainsKey("user_message"));
    }

    [Fact]
    public void OldMessagesAreNotAttached()
    {
        Environment.SetEnvironmentVariable("CLAUDE_CODE_SESSION_ID", "coord");
        AiflowJson.Write(PromptsFile("coord"), new JsonObject
        {
            ["items"] = new JsonArray(new JsonObject { ["at"] = "2020-01-01T00:00:00+00:00", ["text"] = Message }),
        });
        Run("enqueue", WriteTasks(new JsonObject { ["id"] = "csv", ["text"] = "Экспорт в CSV" }));
        Assert.False(Task("csv").ContainsKey("user_message"));
    }

    [Fact]
    public void RoundIsQueuedAndTheGoalWaitsForIt()
    {
        // test_round_is_queued_and_the_goal_waits_for_it of test_goal.py
        StartGoal();
        QueueRound("a", "b");
        var events = Tick();
        Assert.Equal("goal_waiting", State("g"));
        Assert.Equal([("g", 1L), ("g", 1L)], new[] { "a", "b" }.Select(i => (JsonRead.Str(Task(i)["goal"]), JsonRead.Int(Task(i)["goal_round"]) ?? 0)));
        Assert.Contains("goal_round", Kinds(events));
        Assert.Equal(["a", "b"], ((JsonArray)((JsonArray)Task("g")["goal_log"]!)[0]!["tasks"]!).Select(JsonRead.Str));
        Assert.Contains("критерии", File.ReadAllText(Path.Combine(Store.Runs, "g", "goal-notes.md")));
        // the tasks of a goal are ordinary tasks: their planners already work
        Assert.Equal(["planning"], new[] { State("a"), State("b") }.Distinct());
        Assert.Contains("step of the goal g", JsonRead.Str(Claude.Launched[^1]["prompt"]));
    }

    [Fact]
    public void EnqueueChecksTheGoalAndSplitPartsStayInItsRound()
    {
        // test_enqueue_checks_the_goal_and_split_parts_stay_in_its_round of test_goal.py
        Assert.Equal(1, Run("enqueue", "--goal", "nope", WriteTasks(new JsonObject { ["id"] = "x", ["text"] = "x" })).Code);
        StartGoal();
        QueueRound("a");
        Tick();
        Assert.Equal(0, Run("enqueue", "--split-of", "a", WriteTasks(new JsonObject { ["id"] = "a2", ["text"] = "вторая часть" })).Code);
        Assert.Equal(("g", 1L), (JsonRead.Str(Task("a2")["goal"]), JsonRead.Int(Task("a2")["goal_round"]) ?? 0));
        var talk = Run("enqueue", "--goal", "g", WriteTasks(new JsonObject { ["id"] = "talk", ["text"] = "x", ["kind"] = "discuss" }));
        Assert.Equal(1, talk.Code);
        Assert.Equal("aiflow: --goal: talk is kind discuss; the tasks of a goal are ordinary tasks\n", talk.Err);
    }

    [Fact]
    public void GoalTaskKindAndRoundsInIntake()
    {
        // test_goal_task_kind_and_rounds_in_intake of test_goal.py, through the command
        Assert.Equal(0, Run("enqueue", WriteTasks(new JsonObject { ["id"] = "g", ["text"] = "цель", ["kind"] = "goal", ["goal_rounds"] = 3 })).Code);
        Assert.Equal(3, JsonRead.Int(Task("g")["goal_max_rounds"]));
        var rules = File.ReadAllText(Path.Combine(Testing.RepoPaths.Root, "plugins", "aiflow", "skills", "intake", "SKILL.md"));
        Assert.Contains("\"kind\": \"goal\"", rules);
    }

    // the prompt hook (not ported here) records the messages of the coordinator session; the test writes them itself
    private void Said(string sid, params string[] texts)
    {
        Environment.SetEnvironmentVariable("CLAUDE_CODE_SESSION_ID", sid);
        AiflowJson.Write(PromptsFile(sid), new JsonObject
        {
            ["items"] = new JsonArray([.. texts.Select(t => (JsonNode?)new JsonObject { ["at"] = Ago(1), ["text"] = t })]),
        });
    }

    private string PromptsFile(string sid) => Path.Combine(Store.Runs, "user_prompts", $"{sid}.json");

    private void StartGoal()
    {
        Add("g", new JsonObject { ["kind"] = "goal", ["title"] = "Приложение заметок" });
        Tick();
    }

    private void QueueRound(params string[] ids)
    {
        var items = new JsonArray([.. ids.Select(i => (JsonNode?)new JsonObject { ["id"] = i, ["title"] = i, ["text"] = $"сделать {i}" })]);
        Assert.Equal(0, Run("enqueue", "--goal", "g", WriteTasks(items)).Code);
        Report("g", "planner", "round", summary: "каркас", details: "критерии: 1) собирается");
        Claude.FinishTurn(Sid("g", "planner"));
    }
}
