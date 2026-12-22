using System.Text.Json.Nodes;
using Aiflow.Queue.Dispatch;
using static Aiflow.Queue.Prompts.Prompts;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>
/// <c>LinkedProjects</c> of <c>test_dispatcher.py</c>: a task waits for a task of another project of the service, until
/// it is merged and its workflows after the merge (publish) have passed.
/// </summary>
public sealed class LinkedProjectsTests : ProjectCase
{
    private readonly string _lib;
    private (string State, string Note) _flows = ("ok", string.Empty);
    private int _asked;

    public LinkedProjectsTests()
    {
        _lib = Path.Combine(Project.Tmp, "lib");
        AiflowJson.Write(Path.Combine(_lib, ".aiflow", "config.json"), new JsonObject { ["description"] = "shared packages" });
        AiflowJson.Write(Path.Combine(Env.AiflowHome, "projects.json"), new JsonObject
        {
            ["projects"] = new JsonArray(new JsonObject { ["root"] = Project.Root }, new JsonObject { ["root"] = _lib }),
        });
        Other = new Store(_lib);
        Dispatcher.SeeBase(Other.Root, "master", true, DateTimeOffset.UtcNow);
    }

    private Store Other { get; }

    protected override Dispatcher NewDispatcher() => new(Store, Clis, Gh, Spawners, mergeWorkflows: Flows);

    private (string State, string Note) Flows(string root, JsonObject task)
    {
        _asked++;
        return _flows;
    }

    private void LibTask(string tid, string state, int? pr = null)
    {
        var t = TaskIntake.NormalizeTask(new JsonObject { ["id"] = tid, ["text"] = "x", ["title"] = "Static covers" });
        t["state"] = state;
        t["pr"] = pr;
        Other.SaveTask(t);
    }

    private static string Joined(IEnumerable<JsonObject> events) => string.Join(" ", events.Select(e => JsonRead.Str(e["text"])));

    [Fact]
    public void TaskWaitsForMergeAndPublishInTheOtherProject()
    {
        // a task without a plan starts work: it waits for the merge and the publish (a planner would start at the review)
        LibTask("x", "in_progress", 7);
        Add("a", new JsonObject { ["depends_on"] = new JsonArray("lib/x"), ["direct"] = true });
        Tick();
        Assert.Equal("new", State("a"));
        Assert.Equal(0, _asked); // not merged yet: the workflows are not asked
        LibTask("x", "merged", 7);
        _flows = ("wait", "идёт Publish");
        Tick();
        Assert.Equal("new", State("a"));
        var row = Row();
        Assert.Equal(["lib/x (идёт Publish)"], ((JsonArray)row["waits_for"]!).Select(x => JsonRead.Str(x)));
        Assert.Contains("ждёт задачу", JsonRead.Str(row["activity"]), StringComparison.Ordinal);
        Patch("a", new JsonObject { ["deps_checked"] = new JsonObject() });
        _flows = ("ok", string.Empty);
        Tick();
        Assert.Equal("in_progress", State("a"));
        Assert.Equal(["lib/x"], ((JsonArray)Task("a")["deps_published"]!).Select(x => JsonRead.Str(x)));
        Assert.Contains("lib/x: Static covers (merged PR #7", DepsNote(Store, Task("a")), StringComparison.Ordinal);
    }

    [Fact]
    public void PlannerStartsWhenTheTaskOfTheOtherProjectGoesToReview()
    {
        LibTask("x", "in_review", 7);
        Add("a", new JsonObject { ["depends_on"] = new JsonArray("lib/x") });
        Tick();
        Assert.Equal("planning", State("a"));
        Assert.Equal(0, _asked); // the planning gate does not ask for the publish workflows
        var prompt = JsonRead.Str(LastLaunched["prompt"]);
        Assert.Contains("lib/x: Static covers (not merged yet, PR #7 in review, repository", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("gh pr diff 7", prompt, StringComparison.Ordinal); // another repository: no diff to read here
    }

    [Fact]
    public void MergedButNotPublishedLetsThePlannerStartButNotTheWork()
    {
        LibTask("x", "merged", 7);
        _flows = ("wait", "идёт Publish");
        Add("a", new JsonObject { ["depends_on"] = new JsonArray("lib/x") });
        Tick();
        Assert.Equal("planning", State("a"));
        Assert.Contains("its publish workflows are still running", JsonRead.Str(LastLaunched["prompt"]), StringComparison.Ordinal);
        Report("a", "planner", "self_execute");
        Tick();
        Assert.Equal("planning", State("a"));
        Assert.Contains("was refused", LastResumed, StringComparison.Ordinal);
    }

    [Fact]
    public void ApprovedTaskWaitsForThePublish()
    {
        LibTask("x", "merged", 7);
        _flows = ("wait", "идёт Publish");
        Add("a", new JsonObject
        {
            ["depends_on"] = new JsonArray("lib/x"),
            ["state"] = "approved",
            ["pr"] = 3,
            ["plan_approved"] = true,
        });
        Tick();
        Assert.Equal("approved", State("a"));
        Patch("a", new JsonObject { ["deps_checked"] = new JsonObject() });
        _flows = ("ok", string.Empty);
        Tick();
        Assert.Equal("in_progress", State("a"));
    }

    [Fact]
    public void FailedPublishGoesToTheUser()
    {
        LibTask("x", "merged", 7);
        Add("a", new JsonObject { ["depends_on"] = new JsonArray("lib/x") });
        _flows = ("failed", "после мержа упал workflow Publish");
        Tick();
        Assert.Equal("needs_human", State("a"));
        Assert.Contains("Publish", JsonRead.Str(Task("a")["human_reason"]), StringComparison.Ordinal);
    }

    [Fact]
    public void CancelledDependencyGoesToTheUser()
    {
        LibTask("x", "cancelled");
        Add("a", new JsonObject { ["depends_on"] = new JsonArray("lib/x") });
        Tick();
        Assert.Equal("needs_human", State("a"));
    }

    [Fact]
    public void AfterCommand()
    {
        LibTask("x", "new");
        Add("a");
        Add("b", new JsonObject { ["depends_on"] = new JsonArray("a") });
        Assert.Contains("круг", Assert.Throws<AiflowError>(() => SetAfter(Store, "a", "b")).Message, StringComparison.Ordinal);
        Assert.Contains("нет проекта", Assert.Throws<AiflowError>(() => SetAfter(Store, "a", "nope/x")).Message, StringComparison.Ordinal);
        Assert.Contains("нет задачи", Assert.Throws<AiflowError>(() => SetAfter(Store, "a", "lib/y")).Message, StringComparison.Ordinal);
        SetAfter(Store, "a", "lib/x");
        Assert.Equal(["lib/x"], ((JsonArray)Task("a")["depends_on"]!).Select(x => JsonRead.Str(x)));
        SetAfter(Store, "a", "lib/x", remove: true);
        Assert.Empty((JsonArray)Task("a")["depends_on"]!);
    }

    [Fact]
    public void WorkerWaitsForADependencyAddedAfterThePlan()
    {
        LibTask("x", "in_progress", 7);
        Add("a", new JsonObject { ["state"] = "approved", ["pr"] = 3, ["plan_approved"] = true });
        SetAfter(Store, "a", "lib/x");
        Tick();
        Assert.Equal("approved", State("a"));
        LibTask("x", "merged", 7);
        Tick();
        Assert.Equal("in_progress", State("a"));
    }

    [Fact]
    public void TaskInTheOtherProjectWaitsForThisOne()
    {
        // the dispatcher half of test_task_in_the_other_project_can_wait_for_this_one: the task of lib waits for repo/a
        Add("a", new JsonObject { ["state"] = "plan_review", ["pr"] = 3 });
        var y = TaskIntake.NormalizeTask(new JsonObject { ["id"] = "y", ["text"] = "use the new api", ["depends_on"] = new JsonArray("repo/a") });
        Other.SaveTask(y);
        new Dispatcher(Other, Clis, Gh, Spawners, mergeWorkflows: Flows).Tick();
        Assert.Equal("new", Other.Task("y")?["state"]?.GetValue<string>()); // waits, does not go to the planner
        Assert.Empty(Claude.Launched);
    }

    /// <summary>The planner of task a started and stopped at once: what it needs is not merged in the other project.</summary>
    private void BlockedPlanner()
    {
        LibTask("x", "in_progress", 7);
        Add("a");
        Tick();
        Report("a", "planner", "blocked", summary: "жду lib PR #7");
    }

    [Fact]
    public void BlockedPlannerOfATaskWithAnOpenDependencyIsNotACallForTheUser()
    {
        BlockedPlanner();
        SetAfter(Store, "a", "lib/x"); // the dependency was added while the planner worked
        var events = Tick();
        Assert.Equal("new", State("a"));
        Assert.DoesNotContain("needs_human", Kinds(events));
        Assert.Contains("ждёт задачу lib/x — начнётся после её мержа и публикации", Joined(events), StringComparison.Ordinal);
        var launched = Claude.Launched.Count;
        Tick();
        Assert.Equal(launched, Claude.Launched.Count); // waits: no planner
        LibTask("x", "merged", 7);
        Tick();
        Assert.Equal("planning", State("a"));
        Assert.Equal(launched + 1, Claude.Launched.Count);
    }

    [Fact]
    public void RetryOfATaskWithAnOpenDependencyWaitsInsteadOfWakingThePlanner()
    {
        // so it was: the task went to the user ("waiting for that PR"), got a dependency and "Retry": the same session
        // woke, answered "waiting" again, and the task went back to the user
        BlockedPlanner();
        Tick();
        Assert.Equal("needs_human", State("a"));
        SetAfter(Store, "a", "lib/x");
        var resumed = Claude.Resumed.Count;
        Store.Command(new JsonObject { ["cmd"] = "retry", ["id"] = "a" });
        Tick();
        Assert.Equal("new", State("a"));
        Assert.Equal(resumed, Claude.Resumed.Count);
        Assert.Null(Task("a")["human_reason"]);
        Assert.Contains("ждёт задачу", JsonRead.Str(Row()["activity"]), StringComparison.Ordinal);
        // a planner session that ended its turn with a question does not make the task "waits for you": it waits for the dependency
        Claude.Sessions[Sid("a", "planner")]["state"] = "blocked";
        Assert.Null(LiveRow()["needs"]);
    }

    [Fact]
    public void BlockedPlannerWithoutADependencyStillGoesToTheUser()
    {
        BlockedPlanner();
        Tick();
        Assert.Equal("needs_human", State("a"));
    }

    [Fact]
    public void PlannerIsToldHowToMakeTheOtherTaskWaitForThisOne()
    {
        Add("a");
        Assert.Contains("\"depends_on\": [\"repo/a\"]", PlannerPrompt(Store, Task("a"), Store.Config()), StringComparison.Ordinal);
    }

    [Fact]
    public void PlannerSeesTheOtherProjects()
    {
        Add("a");
        var prompt = PlannerPrompt(Store, Task("a"), Store.Config());
        Assert.Contains("lib (shared packages)", prompt, StringComparison.Ordinal);
        Assert.Contains("aiflow enqueue --project <name> --then a", prompt, StringComparison.Ordinal);
    }
}
