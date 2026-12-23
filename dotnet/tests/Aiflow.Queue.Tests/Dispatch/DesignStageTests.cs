using System.Text.Json.Nodes;
using Aiflow.Queue.Dispatch;

namespace Aiflow.Queue.Tests.Dispatch;

/// <summary>The stage "interface design": the designer before a new planner, and the ways into it and out of it.</summary>
public sealed class DesignStageTests : ProjectCase
{
    public DesignStageTests() => Preview("npm run storybook -- --port {port}");

    private void Preview(string command) =>
        SetConfig(new JsonObject { ["ui_preview"] = new JsonObject { ["command"] = command, ["dir"] = "web", ["notes"] = "stories are in web/src" } });

    private static string Agent(JsonObject launch) => JsonRead.Str(launch["agent"]);

    private static string Prompt(JsonObject launch) => JsonRead.Str(launch["prompt"]);

    private void ToDesigning(string tid = "a", JsonObject? fields = null)
    {
        fields ??= [];
        fields["design"] = true;
        Add(tid, fields);
        Tick();
        Assert.Equal("designing", State(tid));
    }

    private void Designed(string tid = "a", string note = "Decided: a two-column card.")
    {
        Report(tid, "designer", "designed", summary: "карточка готова", details: note);
        Claude.FinishTurn(Sid(tid, "designer"));
        Tick();
    }

    [Fact]
    public void The_designer_works_first_and_then_a_new_planner_with_its_note()
    {
        ToDesigning();
        Assert.Equal(("aiflow:designer", "designer: a"), (Agent(LastLaunched), JsonRead.Str(LastLaunched["name"])));
        Assert.Contains("aiflow serve a", Prompt(LastLaunched), StringComparison.Ordinal);
        Assert.Contains("stories are in web/src", Prompt(LastLaunched), StringComparison.Ordinal);
        var designer = Sid("a", "designer");
        Tick();
        Assert.Single(Claude.Launched); // no planner while the designer works

        Designed();

        Assert.Equal("planning", State("a"));
        Assert.Equal("aiflow:planner", Agent(LastLaunched));
        Assert.Contains("Decided: a two-column card.", Prompt(LastLaunched), StringComparison.Ordinal);
        Assert.Contains("ai/a exists and has the design commits", Prompt(LastLaunched), StringComparison.Ordinal);
        Assert.Contains(designer, Claude.Stopped);

        // the stage does not come back by itself
        Patch("a", new JsonObject { ["state"] = "new" });
        Tick();
        Assert.NotEqual("designing", State("a"));
    }

    [Fact]
    public void A_request_in_the_chat_of_the_planner_ends_it_and_the_next_planner_knows_what_it_found()
    {
        Add("a");
        Tick();
        var planner = Sid("a", "planner");
        Report("a", "planner", "design", summary: "сначала дизайн", details: "The list is in web/src/List.tsx.");

        Tick();

        Assert.Equal("designing", State("a"));
        Assert.Contains(planner, Claude.Stopped);
        Assert.Contains("The list is in web/src/List.tsx.", Prompt(LastLaunched), StringComparison.Ordinal);

        Designed();
        Assert.Contains("The list is in web/src/List.tsx.", Prompt(LastLaunched), StringComparison.Ordinal);
        Assert.Contains("Decided: a two-column card.", Prompt(LastLaunched), StringComparison.Ordinal);
        Assert.NotEqual(planner, Sid("a", "planner"));
        Assert.Empty(Claude.Resumed);
    }

    [Theory]
    [InlineData("ask")]
    [InlineData("discuss")]
    public void A_question_or_a_discussion_becomes_a_task(string kind)
    {
        Add("a", new JsonObject { ["kind"] = kind });
        Tick();
        Assert.Equal("discussing", State("a"));
        if (kind == "ask")
        {
            Report("a", "planner", "answered", summary: "ответ");
            Claude.FinishTurn(Sid("a", "planner"));
            Tick();
            Assert.Equal("answered", State("a"));
        }

        Report("a", "planner", "design", details: "found");
        Tick();

        Assert.Equal(("designing", "task"), (State("a"), JsonRead.Str(Task("a")["kind"])));
    }

    [Fact]
    public void A_plan_that_waits_for_approval_goes_back_to_the_design_and_keeps_its_pr()
    {
        ToPlanReview("a", 7);
        Report("a", "planner", "design", details: "found");
        Tick();

        Assert.Equal("designing", State("a"));
        Assert.Equal(7, JsonRead.Int(Task("a")["pr"]));
        Assert.Contains("PR #7", Prompt(LastLaunched), StringComparison.Ordinal);
        Assert.DoesNotContain(Gh.Calls, c => c.Count >= 2 && c[0] == "pr" && c[1] == "close");

        Designed();
        Assert.Equal("planning", State("a"));
        Assert.Contains("already has PR #7 with an earlier plan", Prompt(LastLaunched), StringComparison.Ordinal);
    }

    [Fact]
    public void An_approved_plan_does_not_go_back_to_the_design()
    {
        ToPlanReview("a", 7);
        Patch("a", new JsonObject { ["plan_approved"] = true });
        Report("a", "planner", "design", details: "found");
        Tick();

        Assert.NotEqual("designing", State("a"));
        Assert.DoesNotContain(Claude.Launched, x => Agent(x) == "aiflow:designer");
    }

    [Fact]
    public void A_request_that_cannot_be_met_any_more_returns_to_the_planner()
    {
        Add("a");
        Tick();
        Report("a", "planner", "design", details: "found");
        Preview(string.Empty);

        var events = Tick();

        Assert.Equal("planning", State("a"));
        Assert.Contains("ui_preview", Assert.Single(Texts(events, "report_rejected")), StringComparison.Ordinal);
        Assert.Contains("ui_preview", LastResumed, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_the_setting_the_task_goes_to_the_planner_and_an_event_says_why()
    {
        Preview(string.Empty);
        Add("a", new JsonObject { ["design"] = true });

        var events = Tick();

        Assert.Equal("planning", State("a"));
        Assert.Contains("ui_preview", Assert.Single(Texts(events, "error")), StringComparison.Ordinal);
    }

    [Fact]
    public void A_task_of_a_goal_goes_straight_to_the_planner()
    {
        Add("g", new JsonObject { ["kind"] = "goal", ["state"] = "goal_waiting", ["goal_round"] = 1, ["hold"] = true });
        Add("a", new JsonObject { ["design"] = true, ["goal"] = "g", ["goal_round"] = 1 });
        Tick();
        Assert.Equal("planning", State("a"));
    }

    [Fact]
    public void The_designer_takes_no_slot_and_needs_none()
    {
        SetConfig(new JsonObject { ["concurrency"] = 1 });
        Add("work");
        Tick();
        ToDesigning(); // the only slot is taken
        Patch("work", new JsonObject { ["hold"] = true });
        Add("more");
        Tick();
        Assert.Equal("planning", State("more"));
    }

    [Fact]
    public void The_designer_waits_for_the_merge_of_the_dependencies()
    {
        Add("dep", new JsonObject { ["state"] = "in_review", ["pr"] = 5, ["hold"] = true });
        Add("a", new JsonObject { ["design"] = true, ["depends_on"] = new JsonArray("dep") });
        Tick();
        Assert.Equal("new", State("a")); // a planner would start at the review

        Patch("dep", new JsonObject { ["state"] = "merged", ["cleaned"] = true });
        Tick();
        Assert.Equal("designing", State("a"));
    }

    [Fact]
    public void The_end_of_a_turn_waits_for_the_user()
    {
        ToDesigning();
        Claude.FinishTurn(Sid("a", "designer"));
        Age("a", 30, "designer");

        var text = Assert.Single(Texts(Tick(), "needs_input"));

        Assert.Contains("дизайнер", text, StringComparison.Ordinal);
        Assert.Equal("designing", State("a"));
        Assert.Empty(Claude.Resumed); // no reminder to report
        Assert.DoesNotContain("needs_input", Kinds(Tick()));
    }

    [Fact]
    public void An_amendment_goes_to_the_designer_and_then_to_the_new_planner_too()
    {
        ToDesigning();
        Claude.FinishTurn(Sid("a", "designer"));
        Patch("a", new JsonObject
        {
            ["amendments"] = new JsonArray(new JsonObject { ["n"] = 1, ["at"] = Time.Iso(), ["text"] = "сделай кнопку красной" }),
        });

        Tick();

        Assert.Equal("designing", State("a"));
        Assert.Contains("сделай кнопку красной", LastResumed, StringComparison.Ordinal);
        Assert.Equal(Sid("a", "designer"), JsonRead.Str(Claude.Resumed[^1]["sid"]));

        Designed();
        Assert.Contains("сделай кнопку красной", Prompt(LastLaunched), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("blocked")]
    [InlineData("error")]
    public void A_problem_of_the_designer_waits_for_the_user_and_a_retry_continues_its_session(string status)
    {
        ToDesigning();
        Report("a", "designer", status, summary: "нужен доступ к макету");
        Claude.FinishTurn(Sid("a", "designer"));
        Tick();
        Assert.Equal("needs_human", State("a"));

        Store.Command(new JsonObject { ["cmd"] = "retry", ["id"] = "a" });
        Tick();

        Assert.Equal("designing", State("a"));
        Assert.Equal(Sid("a", "designer"), JsonRead.Str(Claude.Resumed[^1]["sid"]));
    }

    [Fact]
    public void A_lost_session_is_resumed_and_else_a_new_designer_goes_on_once()
    {
        ToDesigning();
        Claude.FinishTurn(Sid("a", "designer"), state: "failed");
        Age("a", 30, "designer");
        Tick();
        Assert.Equal("designing", State("a"));
        Assert.Single(Claude.Launched);
        Assert.Single(Claude.Resumed);

        Claude.FailResume = true;
        for (var i = 0; i < 4 && Claude.Launched.Count == 1; i++)
        {
            Claude.FinishTurn(Sid("a", "designer"), state: "failed");
            Age("a", 30, "designer");
            Tick();
        }

        Assert.Equal(("designing", "aiflow:designer"), (State("a"), Agent(LastLaunched)));
        Assert.Equal(2, Claude.Launched.Count);

        // the second one is lost too: now the user decides
        for (var i = 0; i < 4 && State("a") != "needs_human"; i++)
        {
            Claude.FinishTurn(Sid("a", "designer"), state: "failed");
            Age("a", 30, "designer");
            Tick();
        }

        Assert.Equal("needs_human", State("a"));
        Assert.Equal(2, Claude.Launched.Count);
    }

    [Fact]
    public void Entering_the_stage_stops_every_process_but_the_preview()
    {
        Add("a", new JsonObject { ["design"] = true });
        JsonObject Entry(string name) => new() { ["name"] = name, ["cmd"] = "x", ["cwd"] = Project.Root, ["port"] = 1, ["pid"] = 0, ["status"] = "stopped" };
        AiflowJson.Write(ServeFile.ServePath(Store, "a"), new JsonObject { ["dev"] = Entry("dev"), ["preview"] = Entry("preview") });

        Tick();

        Assert.Equal(["preview"], ServeFile.Entries(Store, "a").Select(x => x.Key));
    }

    [Fact]
    public void The_designer_uses_its_own_model_and_context()
    {
        SetConfig(new JsonObject { ["designer_model"] = "sonnet", ["designer_effort"] = "high", ["designer_context"] = 300000 });
        ToDesigning("a", new JsonObject { ["designer_effort"] = "max" });
        Assert.Equal(("sonnet", "max", 300000L),
            (JsonRead.Str(LastLaunched["model"]), JsonRead.Str(LastLaunched["effort"]), JsonRead.Int(LastLaunched["window"])));
    }

    [Fact]
    public void The_write_fence_covers_the_designer()
    {
        ToDesigning();
        Tick();
        var guard = Directory.EnumerateFiles(Path.Combine(AiflowPaths.Home(), "guard"), "*.json")
            .Select(f => AiflowJson.Read(f) as JsonObject).Where(x => JsonRead.AsString(x?["task"]) == "a").ToList();
        Assert.Equal("designer", JsonRead.Str(Assert.Single(guard)!["role"]));
    }
}
