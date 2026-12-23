using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Queue.Dispatch;
using Aiflow.Testing;

namespace Aiflow.Tests;

/// <summary>
/// The commands at the stage "interface design": <c>serve</c> runs the preview only, <c>report</c> refuses what would
/// lose the design, <c>enqueue</c> and <c>model</c> take the settings of the designer. Real git and a real process.
/// </summary>
public sealed class DesignCommandTests : CliCase
{
    private readonly string _tree;
    private string? _folder;

    public DesignCommandTests()
    {
        _tree = Path.Combine(Root, ".claude", "worktrees", "a");
        SetPreview(FakeServer.Listen("{port}"));
        Add("a", new JsonObject { ["state"] = "designing", ["design"] = true });
        Add("b");
        Directory.CreateDirectory(Path.Combine(_tree, "web"));
    }

    protected override string CurrentFolder => _folder ?? _tree;

    public override void Dispose()
    {
        ServeProcesses.Stop(Store, "a");
        ServeProcesses.Stop(Store, "b");
        base.Dispose();
    }

    private void SetPreview(string command) =>
        SetConfig(new JsonObject { ["ui_preview"] = new JsonObject { ["command"] = command, ["dir"] = "web", ["notes"] = "" } });

    private static void Git(string dir, params string[] args)
    {
        var p = ProcessRunner.Run(["git", "-C", dir, .. args]);
        Assert.True(p.ExitCode == 0, p.Stderr);
    }

    // -- serve

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Serve_runs_the_preview_of_the_project_in_the_worktree(bool fromTheWorktree)
    {
        _folder = fromTheWorktree ? null : Tmp;

        var (code, output, err) = Run("serve", "a", "--wait", "20");

        Assert.True(code == 0, err);
        Assert.StartsWith("preview: http://localhost:", output, StringComparison.Ordinal);
        var (name, entry) = Assert.Single(ServeFile.Entries(Store, "a"));
        Assert.Equal("preview", name);
        Assert.True(RealPath.Same(Path.Combine(_tree, "web"), JsonRead.Str(entry!["cwd"])));
        Assert.StartsWith("preview: ", Run("serve", "a", "--list").Out, StringComparison.Ordinal);
        Assert.Equal("Остановлены: preview\n", Run("serve", "a", "--stop").Out);
    }

    [Theory]
    [InlineData("serve", "a", "--", "npm run dev")]
    [InlineData("serve", "a", "--dir", "api")]
    [InlineData("serve", "a", "--name", "dev")]
    [InlineData("serve", "b", "--", "npm run dev")] // the id of another task, from the worktree of this one
    [InlineData("serve", "b")]
    public void Serve_refuses_everything_else_with_the_correct_call(params string[] args)
    {
        var (code, _, err) = Run(args);

        Assert.Equal(1, code);
        Assert.Contains("aiflow serve a", err, StringComparison.Ordinal);
        Assert.Empty(ServeFile.Entries(Store, "a"));
        Assert.Empty(ServeFile.Entries(Store, "b"));
    }

    [Fact]
    public void Serve_of_another_task_from_elsewhere_is_not_limited()
    {
        _folder = Tmp;
        Assert.Equal(0, Run("serve", "b", "--wait", "20", "--", FakeServer.Listen("{port}")).Code);
        Assert.Equal("dev", Assert.Single(ServeFile.Entries(Store, "b")).Key);
    }

    [Fact]
    public void Serve_says_that_the_setting_or_the_folder_is_missing()
    {
        SetPreview(string.Empty);
        Assert.Contains("ui_preview", Run("serve", "a").Err, StringComparison.Ordinal);
        SetPreview("npm run storybook");
        Directory.Delete(Path.Combine(_tree, "web"));
        Assert.Contains("ui_preview.dir", Run("serve", "a").Err, StringComparison.Ordinal);
    }

    // -- report

    private void MakeRepo()
    {
        Runner.Answer = call => ProcessRunner.Default(call.Cmd, call.Cwd, call.Timeout, call.Env);
        Git(_tree, "init", "-q", "-b", "master");
        Git(_tree, "config", "user.name", "t");
        Git(_tree, "config", "user.email", "t@example.com");
        Git(_tree, "commit", "-q", "--allow-empty", "-m", "base");
        File.WriteAllText(Path.Combine(Tmp, "note.md"), "Decided: a two-column card.");
    }

    private (int Code, string Out, string Err) Designed(string? note) => Run([
        "report", "a", "--role", "designer", "--status", "designed", "--summary", "готово",
        .. note is null ? Array.Empty<string>() : ["--details-file", Path.Combine(Tmp, note)]]);

    [Fact]
    public void Designed_needs_the_task_branch_and_no_open_changes()
    {
        MakeRepo();
        Assert.Contains("ai/a", Designed("note.md").Err, StringComparison.Ordinal); // on master
        Git(_tree, "switch", "-q", "--detach");
        Assert.Contains("ai/a", Designed("note.md").Err, StringComparison.Ordinal);

        Git(_tree, "switch", "-q", "-c", "ai/a");
        File.WriteAllText(Path.Combine(_tree, "Card.svelte"), "<div/>");
        Assert.Contains("Card.svelte", Designed("note.md").Err, StringComparison.Ordinal);
        Assert.Null(Store.Report("a"));

        Git(_tree, "add", ".");
        Git(_tree, "commit", "-q", "-m", "card");
        var (code, _, err) = Designed("note.md");
        Assert.True(code == 0, err);
        Assert.Equal("Decided: a two-column card.", JsonRead.Str(Store.Report("a")!["details"]));
    }

    [Fact]
    public void Designed_needs_the_note_for_the_planner()
    {
        MakeRepo();
        Git(_tree, "switch", "-q", "-c", "ai/a");
        Assert.Contains("--details-file", Designed(null).Err, StringComparison.Ordinal);
        Assert.Null(Store.Report("a"));
    }

    [Theory]
    [InlineData("designer", "plan_ready")]
    [InlineData("worker", "design")]
    [InlineData("planner", "designed")]
    public void A_status_of_another_role_is_refused(string role, string status)
    {
        Patch("a", new JsonObject { ["state"] = "planning" });
        Assert.Equal(1, Run("report", "a", "--role", role, "--status", status).Code);
        Assert.Null(Store.Report("a"));
    }

    [Fact]
    public void Design_is_refused_with_the_reason_and_accepted_while_the_planner_plans()
    {
        string[] args = ["report", "b", "--role", "planner", "--status", "design", "--summary", "сначала дизайн"];
        Patch("b", new JsonObject { ["state"] = "plan_check" });
        Assert.Contains("проверяет другая модель", Run(args).Err, StringComparison.Ordinal);
        Patch("b", new JsonObject { ["state"] = "planning" });
        SetPreview(string.Empty);
        Assert.Contains("ui_preview", Run(args).Err, StringComparison.Ordinal);
        Assert.Null(Store.Report("b"));

        SetPreview("npm run storybook");
        Assert.Equal(0, Run(args).Code);
        Assert.Equal("design", JsonRead.Str(Store.Report("b")!["status"]));
    }

    // -- enqueue, amend and model

    [Fact]
    public void Enqueue_keeps_the_request_of_an_ordinary_task_and_its_model()
    {
        var file = WriteTasks(new JsonObject { ["id"] = "c", ["text"] = "экран", ["design"] = true, ["designer_model"] = "sonnet" });
        var (code, output, _) = Run("enqueue", file);

        Assert.Equal(0, code);
        Assert.DoesNotContain("дизайн", output, StringComparison.Ordinal);
        Assert.True(JsonRead.Truthy(Task("c")["design"]));
        Assert.Equal("sonnet", JsonRead.Str(Task("c")["designer_model"]));
    }

    [Theory]
    [InlineData("ask", null, "kind: task")]
    [InlineData("task", "g", "цели")]
    [InlineData("task", null, "ui_preview")]
    public void Enqueue_says_why_there_is_no_design(string kind, string? goal, string reason)
    {
        if (reason == "ui_preview")
        {
            SetPreview(string.Empty);
        }

        Add("g", new JsonObject { ["kind"] = "goal", ["state"] = "goal_working", ["goal_round"] = 0 });
        var file = WriteTasks(new JsonObject { ["id"] = "c", ["text"] = "экран", ["kind"] = kind, ["design"] = true });
        var (code, output, err) = Run(goal is null ? ["enqueue", file] : ["enqueue", file, "--goal", goal]);

        Assert.True(code == 0, err);
        Assert.Contains(reason, Assert.Single(output.Split('\n'), x => x.StartsWith("Без этапа", StringComparison.Ordinal)), StringComparison.Ordinal);
        Assert.False(Task("c").ContainsKey("design"));
    }

    [Fact]
    public void The_parts_of_a_split_task_do_not_inherit_the_design()
    {
        Add("p", new JsonObject { ["design"] = true, ["designer_model"] = "sonnet", ["state"] = "planning" });
        Assert.Equal(0, Run("enqueue", WriteTasks(new JsonObject { ["id"] = "p2", ["text"] = "часть" }), "--split-of", "p").Code);
        Assert.False(Task("p2").ContainsKey("design"));
        Assert.Equal("p", JsonRead.Str(Task("p2")["split_of"]));
    }

    [Fact]
    public void Model_sets_the_designer_and_warns_that_it_works_already()
    {
        Patch("a", new JsonObject { ["sessions"] = new JsonObject { ["designer"] = new JsonArray(new JsonObject { ["id"] = "claude-00000009" }) } });
        var (code, output, _) = Run("model", "a", "--designer", "sonnet", "--designer-effort", "high", "--designer-context", "300k");

        Assert.Equal(0, code);
        Assert.StartsWith("a: designer_model = sonnet, designer_effort = high, designer_context = 300000\n", output, StringComparison.Ordinal);
        Assert.Contains("дизайнер этой задачи уже запущен", output, StringComparison.Ordinal);
    }

    [Fact]
    public void An_amendment_names_the_designer() =>
        Assert.Contains("дизайнер", Run("amend", "a", "кнопка", "красная").Out, StringComparison.Ordinal);
}
