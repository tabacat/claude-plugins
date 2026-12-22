using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Testing;

namespace Aiflow.Tests;

/// <summary><c>aiflow start-pr</c> with real git: a bare origin, the main folder and the worktree of the task; gh is a fake.</summary>
public sealed class StartPrCommandTests : CliCase
{
    private readonly string _origin;
    private readonly string _tree;
    private readonly List<string[]> _gh = [];
    private string _open = "[]";
    private bool _ghFails;
    private string? _body;

    public StartPrCommandTests()
    {
        _origin = Path.Combine(Tmp, "origin.git");
        _tree = Path.Combine(Tmp, "tree");
        Git(Tmp, "init", "-q", "--bare", "-b", "master", _origin);
        Git(Root, "init", "-q", "-b", "master");
        Git(Root, "config", "user.name", "t");
        Git(Root, "config", "user.email", "t@example.com");
        Git(Root, "remote", "add", "origin", _origin);
        File.WriteAllText(Path.Combine(Root, "app.txt"), "old");
        Git(Root, "add", "app.txt");
        Git(Root, "commit", "-q", "-m", "old");
        Git(Root, "push", "-q", "origin", "master");
        Git(Root, "worktree", "add", "-q", "--detach", _tree);
        // the base branch went on after the worktree was made
        File.WriteAllText(Path.Combine(Root, "app.txt"), "new");
        Git(Root, "commit", "-q", "-am", "new");
        Git(Root, "push", "-q", "origin", "master");
        Runner.Answer = call => call.Cmd[0] == "git" ? ProcessRunner.Default(call.Cmd, call.Cwd, call.Timeout, call.Env) : FakeGhProgram(call);
        Add("a");
    }

    private JsonObject? Reported => AiflowJson.Read(Path.Combine(Store.Runs, "a", "report.json")) as JsonObject;

    protected override string CurrentFolder => _folder ?? _tree;

    private string? _folder;

    private ProcessResult FakeGhProgram(RecordedCall call)
    {
        _gh.Add([.. call.Cmd.Skip(1)]);
        if (call.Cmd.Contains("list"))
        {
            return RecordingRunner.Result(call, stdout: _open);
        }

        _body = File.ReadAllText(call.Cmd[^1]);
        return _ghFails
            ? RecordingRunner.Result(call, 1, stderr: "HTTP 403: no access\n")
            : RecordingRunner.Result(call, stdout: "https://github.com/acme/webshop/pull/12\n");
    }

    private static string Git(string dir, params string[] args)
    {
        var p = ProcessRunner.Run(["git", "-C", dir, .. args]);
        Assert.True(p.ExitCode == 0, p.Stderr);
        return p.Stdout.Trim();
    }

    [Theory]
    [InlineData("planner", "self_execute")]
    [InlineData("worker", "started")]
    public void One_call_makes_the_branch_the_draft_and_the_report(string role, string status)
    {
        var (code, stdout, stderr) = Run("start-pr", "a", "--role", role, "--title", "Fix it", "--body", "Two lines", "--summary", "чиню");

        Assert.True(code == 0, stderr);
        Assert.Contains("#12", stdout);
        Assert.Equal("ai/a", Git(_tree, "branch", "--show-current"));
        Assert.Equal("new", File.ReadAllText(Path.Combine(_tree, "app.txt")));
        Assert.Equal(["start: a", "new"], Git(_tree, "log", "-2", "--format=%s").Split('\n'));
        Assert.Equal(Git(_tree, "rev-parse", "HEAD"), Git(_origin, "rev-parse", "ai/a"));
        var create = _gh[^1];
        Assert.Equal(["pr", "create", "--draft", "--base", "master", "--head", "ai/a", "--title", "Fix it", "--body-file"], create[..^1]);
        Assert.Equal("Two lines", _body);
        Assert.Equal((role, status, 12L, "чиню"),
            (JsonRead.Str(Reported!["role"]), JsonRead.Str(Reported["status"]), JsonRead.Int(Reported["pr"]), JsonRead.Str(Reported["summary"])));
    }

    [Fact]
    public void A_call_after_a_failure_goes_on_from_what_is_there()
    {
        string[] args = ["start-pr", "a", "--role", "worker", "--title", "Fix it"];
        _ghFails = true;
        var (code, _, stderr) = Run(args);
        Assert.Equal(1, code);
        Assert.Contains("HTTP 403", stderr);
        Assert.Null(Reported);

        _ghFails = false;
        Assert.Equal(0, Run(args).Code);
        Assert.Equal("1", Git(_tree, "rev-list", "--count", "origin/master..HEAD")); // no second empty commit
        Assert.Equal(12, JsonRead.Int(Reported!["pr"]));

        // the PR is open already: it is used, not made again
        var made = _gh.Count(c => c[1] == "create");
        _open = """[{"number": 12, "url": "https://github.com/acme/webshop/pull/12"}]""";
        Assert.Equal(0, Run(args).Code);
        Assert.Equal(made, _gh.Count(c => c[1] == "create"));
    }

    [Fact]
    public void A_branch_that_only_origin_has_is_continued()
    {
        Git(Root, "switch", "-q", "-c", "ai/a");
        Git(Root, "commit", "-q", "--allow-empty", "-m", "earlier work");
        Git(Root, "push", "-q", "origin", "ai/a");
        Git(Root, "switch", "-q", "master");
        Git(Root, "branch", "-q", "-D", "ai/a");

        Assert.Equal(0, Run("start-pr", "a", "--role", "worker", "--title", "Fix it").Code);
        Assert.Equal("earlier work", Git(_tree, "log", "-1", "--format=%s"));
    }

    [Fact]
    public void A_plan_releases_the_branch_and_leaves_the_report_to_the_planner()
    {
        var file = Path.Combine(_tree, "plan.md");
        File.WriteAllText(file, "## Goal\n");

        var (code, _, stderr) = Run("start-pr", "a", "--role", "planner", "--plan", "--title", "Plan", "--body-file", file);

        Assert.True(code == 0, stderr);
        Assert.Equal("", Git(_tree, "branch", "--show-current"));
        Assert.Equal("plan: a", Git(_origin, "log", "-1", "--format=%s", "ai/a"));
        Assert.Equal("## Goal\n", _body);
        Assert.Null(Reported);
    }

    [Fact]
    public void A_refused_call_changes_nothing()
    {
        string[] args = ["start-pr", "a", "--role", "worker", "--title", "Fix it"];
        Assert.Equal(1, Run([.. args, "--plan"]).Code);
        Assert.Equal(1, Run([.. args, "--body", "x", "--body-file", "y"]).Code);
        Assert.Equal(1, Run("start-pr", "missing", "--role", "worker", "--title", "Fix it").Code);
        _folder = Root; // the user works here
        Assert.Contains("основная папка", Run(args).Err);

        Assert.Equal("", Git(Root, "branch", "--list", "ai/*"));
        Assert.Empty(_gh);
        Assert.Null(Reported);
    }
}
