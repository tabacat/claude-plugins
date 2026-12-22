using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;
using Aiflow.Testing;

namespace Aiflow.Server.Tests.Local;

[Collection(LocalCollection.Name)]
public sealed class LocalActionsTests() : LocalCase("en"), IDisposable
{
    private readonly List<string> _roots = [];
    private readonly List<TempProject> _projects = [];
    private readonly List<(string Action, Store? Store, string Origin)> _calls = [];

    public new void Dispose()
    {
        foreach (var project in _projects)
        {
            project.Dispose();
        }

        base.Dispose();
    }

    private TempProject AddProject()
    {
        var project = new TempProject();
        _projects.Add(project);
        _roots.Add(project.Root);
        return project;
    }

    private string AddUninitialized()
    {
        var project = AddProject();
        File.Delete(Path.Combine(project.Root, ".aiflow", "config.json"));
        return project.Root;
    }

    private ActionHandler Recording(string action) => (store, body, origin) =>
    {
        _calls.Add((action, store, origin));
        return (200, new JsonObject { ["ok"] = true });
    };

    private LocalActions Actions(params string[] handled) =>
        new(handled.ToDictionary(a => a, Recording, StringComparer.Ordinal),
            new LocalProjects(() => _roots, TimeProvider.System, NoPanel.Instance));

    private static JsonObject Body(string json) => (JsonObject)JsonNode.Parse(json)!;

    private static void AssertError((int Status, JsonObject Body) reply, int status, string error)
    {
        Assert.Equal(status, reply.Status);
        Assert.Equal(error, (string?)reply.Body["error"]);
    }

    [Fact]
    public void Action_of_the_registry_without_a_handler_is_an_unknown_action()
    {
        var project = AddProject();
        var key = PanelLinks.ProjectKey(project.Root);
        var body = Body($$"""{"action": "pause", "project": "{{key}}"}""");

        AssertError(Actions().Run(body), 400, "unknown action");
        AssertError(Actions().Run(body, "remote:bob"), 400, "bad_command");
    }

    [Fact]
    public void Action_without_a_project_runs_with_no_projects_at_all()
    {
        AssertError(Actions().Run(Body("""{"action": "tick"}""")), 400, "unknown action");

        var reply = Actions("tick").Run(Body("""{"action": "tick"}"""));

        Assert.Equal(200, reply.Status);
        var call = Assert.Single(_calls);
        Assert.Null(call.Store);
        Assert.Equal(LocalActions.Panel, call.Origin);
    }

    [Fact]
    public void The_only_project_is_taken_when_the_body_names_none()
    {
        var project = AddProject();

        var reply = Actions("pause").Run(Body("""{"action": "pause"}"""));

        Assert.Equal(200, reply.Status);
        Assert.Equal(project.Root, Assert.Single(_calls).Store!.Root);
    }

    [Fact]
    public void The_named_project_is_taken_among_several()
    {
        AddProject();
        var second = AddProject();

        var reply = Actions("pause").Run(Body($$"""{"action": "pause", "project": "{{PanelLinks.ProjectKey(second.Root)}}"}"""));

        Assert.Equal(200, reply.Status);
        Assert.Equal(second.Root, Assert.Single(_calls).Store!.Root);
    }

    [Fact]
    public void Unknown_or_missing_project_is_no_project_given()
    {
        AddProject();
        var actions = Actions("pause");

        // one project, but the body names another one
        AssertError(actions.Run(Body("""{"action": "pause", "project": "0123456789"}""")), 400, "no project given");

        AddProject();
        AssertError(actions.Run(Body("""{"action": "pause"}""")), 400, "no project given");
        AssertError(actions.Run(Body("""{"action": "pause", "project": 5}""")), 400, "no project given");
        Assert.Empty(_calls);
    }

    [Fact]
    public void Uninitialized_project_is_refused_where_the_action_needs_one()
    {
        var root = AddUninitialized();
        var key = PanelLinks.ProjectKey(root);
        var actions = Actions("pause", "forget");

        AssertError(actions.Run(Body($$"""{"action": "pause", "project": "{{key}}"}""")), 400, "project is not initialized");
        Assert.Empty(_calls);

        // forget needs only a known project
        Assert.Equal(200, actions.Run(Body($$"""{"action": "forget", "project": "{{key}}"}""")).Status);
        Assert.Equal(root, Assert.Single(_calls).Store!.Root);
    }

    [Fact]
    public void Unknown_action_checks_the_project_first()
    {
        var project = AddProject();
        AddProject();
        var actions = Actions("delete_task");

        AssertError(actions.Run(Body("""{"action": "delete_task", "project": "0123456789"}""")), 400, "no project given");
        AssertError(
            actions.Run(Body($$"""{"action": "delete_task", "project": "{{PanelLinks.ProjectKey(project.Root)}}"}""")),
            400, "unknown action");
        AssertError(
            actions.Run(Body($$"""{"action": "TICK", "project": "{{PanelLinks.ProjectKey(project.Root)}}"}""")),
            400, "unknown action");
        Assert.Empty(_calls);
    }

    [Fact]
    public void Body_that_is_not_an_object_is_an_unknown_action()
    {
        AssertError(Actions().Run(JsonNode.Parse("[1]")), 400, "unknown action");
        AssertError(Actions().Run(null), 400, "unknown action");
    }

    [Fact]
    public void Remote_call_gets_fixed_codes()
    {
        var project = AddProject();
        var key = PanelLinks.ProjectKey(project.Root);
        var actions = Actions("pause", "tick", "open_folder");
        const string Remote = "remote:bob";

        AssertError(actions.Run(JsonNode.Parse("[1]"), Remote), 400, "bad_command");
        AssertError(actions.Run(Body($$"""{"action": "nope", "project": "{{key}}"}"""), Remote), 400, "bad_command");
        AssertError(actions.Run(Body($$"""{"action": "open_folder", "project": "{{key}}"}"""), Remote), 403, "local_only");
        AssertError(actions.Run(Body("""{"action": "tick"}"""), Remote), 404, "unknown_project");
        AssertError(actions.Run(Body("""{"action": "pause", "project": "0123456789"}"""), Remote), 404, "unknown_project");
        Assert.Empty(_calls);

        Assert.Equal(200, actions.Run(Body($$"""{"action": "tick", "project": "{{key}}"}"""), Remote).Status);
        Assert.Equal((project.Root, Remote), (Assert.Single(_calls).Store!.Root, Assert.Single(_calls).Origin));
    }

    [Theory]
    [InlineData("\"..\"")]
    [InlineData("\".\"")]
    [InlineData("\"../a\"")]
    [InlineData("\"a/b\"")]
    [InlineData("\"a\\\\b\"")]
    [InlineData("\"c:a\"")]
    [InlineData("\"a\\nb\"")]
    [InlineData("5")]
    [InlineData("[\"a\"]")]
    public void Remote_call_with_an_id_that_is_not_one_name_does_not_run(string id)
    {
        var key = PanelLinks.ProjectKey(AddProject().Root);

        AssertError(Actions("retry").Run(Body($$"""{"action": "retry", "project": "{{key}}", "id": {{id}}}"""), "remote:bob"),
            400, "bad_command");

        Assert.Empty(_calls);
    }

    [Theory]
    [InlineData("\"add-a-theme\"")]
    [InlineData("\"Old_task.v2\"")]
    [InlineData("\"a-task-with-a-name-that-is-longer-than-the-forty-eight-characters-of-today\"")]
    [InlineData("null")]
    [InlineData("\"\"")]
    public void Remote_call_with_the_id_of_an_older_task_or_without_one_runs(string id)
    {
        var key = PanelLinks.ProjectKey(AddProject().Root);

        var reply = Actions("retry").Run(Body($$"""{"action": "retry", "project": "{{key}}", "id": {{id}}}"""), "remote:bob");

        Assert.Equal(200, reply.Status);
        Assert.Single(_calls);
    }

    [Fact]
    public void Remote_call_is_refused_for_a_closed_or_uninitialized_project()
    {
        var closed = AddProject();
        closed.Store.SetConfig("remote", false);
        var bare = AddUninitialized();
        var actions = Actions("pause", "tick");

        foreach (var root in new[] { closed.Root, bare })
        {
            foreach (var action in new[] { "pause", "tick" })
            {
                AssertError(actions.Run(Body($$"""{"action": "{{action}}", "project": "{{PanelLinks.ProjectKey(root)}}"}"""), "remote:bob"),
                    404, "unknown_project");
            }
        }

        Assert.Empty(_calls);
        Assert.Equal(200, actions.Run(Body($$"""{"action": "pause", "project": "{{PanelLinks.ProjectKey(closed.Root)}}"}""")).Status);
    }

    [Theory]
    [InlineData("argument")]
    [InlineData("io")]
    [InlineData("aiflow")]
    public void Handler_errors_of_the_user_are_400_with_their_message(string kind)
    {
        Exception error = kind switch
        {
            "argument" => new ArgumentException("bad value"),
            "io" => new IOException("bad value"),
            _ => new AiflowError("bad value"),
        };
        var actions = new LocalActions(
            new Dictionary<string, ActionHandler> { ["tick"] = (_, _, _) => throw error },
            new LocalProjects(() => _roots, TimeProvider.System, NoPanel.Instance));

        AssertError(actions.Run(Body("""{"action": "tick"}""")), 400, "bad value");
    }

    [Fact]
    public void Russian_texts_follow_the_language()
    {
        Environment.SetEnvironmentVariable("AIFLOW_LANG", "ru");
        Lang.Forget();

        AssertError(Actions().Run(Body("""{"action": "tick"}""")), 400, "неизвестное действие");
        AssertError(Actions().Run(Body("""{"action": "pause"}""")), 400, "не указан проект");
    }
}
