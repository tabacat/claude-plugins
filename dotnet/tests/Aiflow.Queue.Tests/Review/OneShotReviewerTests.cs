using System.Text.Json.Nodes;
using Aiflow.Core.CliTools;
using Aiflow.Queue.Review;
using Aiflow.Tools;

namespace Aiflow.Queue.Tests.Review;

/// <summary>
/// The reviewer on a CLI other than OpenCode: the command line of each CLI, one non-interactive run with the whole
/// prompt, the repair in a new run, and which CLI the reviewer resolves to. Scripted runs: no CLI is started.
/// </summary>
[Collection(ProcessStateCollection.Name)]
public sealed class OneShotReviewerTests : RussianTests
{
    private const string Prompt = "PROMPT";
    private readonly TempEnv _env = new(); // the service config of the tools lives in the aiflow home
    private readonly TempProject _p = new();
    private readonly JsonObject _task;

    public OneShotReviewerTests() =>
        _task = Probe.AddTask(_p.Store, "a", new JsonObject { ["state"] = "in_review", ["pr"] = 7 });

    public override void Dispose()
    {
        _p.Dispose();
        _env.Dispose();
        base.Dispose();
    }

    private static ReviewerTool Tool(string id, string effort = "", CustomCli? custom = null) =>
        new(id, id, "/bin/" + id, effort, custom);

    [Fact]
    public void Each_cli_gets_a_read_only_non_interactive_command()
    {
        var claude = OneShotCommand.Build(Tool("claude", "high"), Prompt, "sonnet", "/tmp/p.md");
        Assert.Equal(["/bin/claude", "-p", OneShotCommand.Instruction, "--output-format", "text", "--permission-mode", "dontAsk",
            "--allowedTools", OneShotCommand.ClaudeTools, "--model", "sonnet", "--effort", "high"], claude.Argv);
        Assert.Equal((Prompt, false), (claude.Stdin, claude.UsesFile));
        Assert.DoesNotContain("Edit", OneShotCommand.ClaudeTools, StringComparison.Ordinal);

        // codex: one turn in aiflow-holder once, its launch and event log beside the prompt file
        var homes = new List<string>();
        var codex = OneShotCommand.Build(Tool("codex", "xhigh"), Prompt, "gpt-5.5", Path.Combine(_p.Tmp, "p.md"), "/home/aiflow", "/work/repo",
            home =>
            {
                homes.Add(home);
                return ("/fake/aiflow-holder", null);
            });
        var launchFile = Path.Combine(_p.Tmp, "p-launch.json");
        Assert.Equal(["/fake/aiflow-holder", "once", "--launch", launchFile, "--log", Path.Combine(_p.Tmp, "p-events.jsonl")], codex.Argv);
        Assert.Equal((Prompt, false, launchFile), (codex.Stdin, codex.UsesFile, codex.LaunchFile));
        Assert.Equal(["/home/aiflow"], homes);
        var launch = codex.Launch!;
        Assert.Equal(("codex", "/work/repo"), (Py.AsString(launch["harness"]), Py.AsString(launch["cwd"])));
        Assert.Equal(["/bin/codex", "app-server"], ((JsonArray)launch["serve_argv"]!).Select(a => Py.Str(a)));
        var thread = launch["codex"]!["thread"]!;
        Assert.Equal(("read-only", "never", "gpt-5.5"),
            (Py.AsString(thread["sandbox"]), Py.AsString(thread["approvalPolicy"]), Py.AsString(thread["model"])));
        Assert.Equal("xhigh", Py.AsString(launch["codex"]!["turn"]!["effort"]));
        var missing = Assert.Throws<ReviewError>(() =>
            OneShotCommand.Build(Tool("codex"), Prompt, string.Empty, "/tmp/p.md", "/h", "/w", _ => (null, "no holder")));
        Assert.Equal("no holder", missing.Message);

        var cursor = OneShotCommand.Build(Tool("cursor"), Prompt, string.Empty, "/tmp/p.md");
        Assert.Equal(["/bin/cursor", "-p", "--output-format", "text"], cursor.Argv.Take(4));
        Assert.Contains("/tmp/p.md", cursor.Argv[^1], StringComparison.Ordinal);
        Assert.DoesNotContain("--force", cursor.Argv);
        Assert.Equal((string.Empty, true), (cursor.Stdin, cursor.UsesFile));
    }

    [Fact]
    public void An_added_cli_runs_its_template_and_drops_the_model_flag_without_a_model()
    {
        var aider = new CustomCli("custom-aider", "Aider", "aider --yes --model {model} --message-file {prompt}", null, true);
        var tool = Tool("custom-aider", custom: aider);

        Assert.Equal(["/bin/custom-aider", "--yes", "--model", "gpt-5", "--message-file", "/tmp/p.md"],
            OneShotCommand.Build(tool, Prompt, "gpt-5", "/tmp/p.md").Argv);
        var none = OneShotCommand.Build(tool, Prompt, string.Empty, "/tmp/p.md");
        Assert.Equal(["/bin/custom-aider", "--yes", "--message-file", "/tmp/p.md"], none.Argv);
        Assert.True(none.UsesFile);
    }

    [Fact]
    public void The_reviewer_on_another_cli_gets_the_whole_prompt_and_is_repaired_in_a_new_run()
    {
        var calls = new List<(IReadOnlyList<string> Cmd, string Input, double Idle)>();
        var answers = new Queue<string>(["I looked, it is fine.", """{"verdict": "approve", "summary": "ок", "comments": []}"""]);
        StreamEventsCall stream = (cmd, env, cwd, input, timeout, idle, onEvent, cancel) =>
        {
            calls.Add((cmd, input, idle));
            return new StreamResult(0, [], answers.Dequeue(), string.Empty);
        };
        var ctx = new ReviewContext { Root = _p.Root, Task = _task, Pr = 7, Round = 1, Tool = Tool("claude") };
        var tmp = Directory.CreateDirectory(Path.Combine(_p.Tmp, "call")).FullName;

        var data = Reviewer.CallReviewer(new FakeRunner(_p.Tmp), ctx, 7, 1, 5, "sonnet", "THE BRIEF", tmp, stream: stream,
            templates: FakeOpencode.Templates);

        Assert.Equal("ок", Py.Str(data["summary"]));
        Assert.Equal(2, calls.Count);
        Assert.All(calls, c => Assert.Equal("/bin/claude", c.Cmd[0]));
        Assert.All(calls, c => Assert.Equal(0, c.Idle)); // a one-shot CLI prints nothing until its answer
        Assert.Contains(Reviewer.OneShotRules, calls[0].Input, StringComparison.Ordinal);
        Assert.Contains("THE BRIEF", calls[0].Input, StringComparison.Ordinal);
        Assert.Contains("Review pull request #7, round 1 of 5", calls[0].Input, StringComparison.Ordinal);
        Assert.Contains("I looked, it is fine.", calls[1].Input, StringComparison.Ordinal);
        Assert.Contains(Reviewer.RepairMessage("comments", true), calls[1].Input, StringComparison.Ordinal);
        Assert.Null(ctx.ReviewerSession); // no session to continue next round
        var runs = Usage.ReviewerRuns(_p.Store, "a");
        Assert.Equal(["claude", "claude"], runs.Select(r => Py.Str(r["tool"])));
        Assert.True((bool)runs[1]["repair"]!);
    }

    [Fact]
    public void A_reviewer_that_never_answers_in_the_schema_fails_with_its_output()
    {
        var argvs = new List<IReadOnlyList<string>>();
        StreamEventsCall stream = (cmd, env, cwd, input, timeout, idle, onEvent, cancel) =>
        {
            argvs.Add(cmd);
            return new StreamResult(1, [], string.Empty, "boom");
        };
        var ctx = new ReviewContext
        {
            Root = _p.Root,
            Task = _task,
            Pr = 7,
            Round = 1,
            Tool = Tool("codex"),
            Holder = _ => ("/fake/aiflow-holder", null),
        };
        var tmp = Directory.CreateDirectory(Path.Combine(_p.Tmp, "fail")).FullName;

        var e = Assert.Throws<ReviewError>(() => Reviewer.CallReviewer(new FakeRunner(_p.Tmp), ctx, 7, 1, 5, string.Empty, "b", tmp,
            stream: stream, templates: FakeOpencode.Templates));

        // the codex reviewer ran in the holder, with its launch written before the run
        Assert.All(argvs, a => Assert.Equal(["/fake/aiflow-holder", "once"], a.Take(2)));
        var launch = (JsonObject)PyJson.Read(Path.Combine(tmp, "aiflow-reviewer-prompt-launch.json"))!;
        Assert.Equal(("read-only", PyPath.Pure(new FakeRunner(_p.Tmp).Cwd)),
            (Py.AsString(launch["codex"]!["thread"]!["sandbox"]), PyPath.Pure(Py.Str(launch["cwd"]))));

        Assert.Contains("ревьюер codex не вернул валидный JSON", e.Message, StringComparison.Ordinal);
        Assert.Contains("stderr codex: boom", e.Message, StringComparison.Ordinal);
        Assert.Equal(Reviewer.ParseAttempts, Usage.ReviewerRuns(_p.Store, "a").Count);
    }

    [Fact]
    public void The_reviewer_tool_resolves_to_a_found_enabled_cli_and_names_the_fix_otherwise()
    {
        Func<string, string?> which = name => name == "codex" ? "/usr/bin/codex" : null;
        Func<string?> oc = () => "/opt/oc";

        var (tool, error) = ReviewerTools.Resolve([], which, oc);
        Assert.Equal(("opencode", "/opt/oc", (string?)null), (tool!.Id, tool.Exe, error));

        (tool, error) = ReviewerTools.Resolve(new JsonObject { ["reviewer_tool"] = "qwen" }, which, oc);
        Assert.Null(tool);
        Assert.Equal("ревьюер: Qwen Code не установлен — подключите его: Настройки → Инструменты", error);

        // Antigravity CLI has no read-only one-shot run: refused before it is looked for
        (tool, error) = ReviewerTools.Resolve(new JsonObject { ["reviewer_tool"] = "antigravity" }, _ => "/usr/bin/agy", oc);
        Assert.Null(tool);
        Assert.Contains("Antigravity CLI не может быть ревьюером", error, StringComparison.Ordinal);

        // found, but disabled by default
        (tool, error) = ReviewerTools.Resolve(new JsonObject { ["reviewer_tool"] = "codex" }, which, oc);
        Assert.Null(tool);
        Assert.Contains("Codex отключён", error, StringComparison.Ordinal);

        GlobalSettings.EditTools(tools =>
        {
            tools["codex"] = new JsonObject { ["enabled"] = true };
            return null;
        });
        (tool, _) = ReviewerTools.Resolve(new JsonObject { ["reviewer_tool"] = "codex", ["reviewer_effort"] = "max" }, which, oc);
        Assert.Equal(("/usr/bin/codex", string.Empty), (tool!.Exe, tool.Effort)); // max is not a Codex level
        (tool, _) = ReviewerTools.Resolve(new JsonObject { ["reviewer_tool"] = "codex", ["reviewer_effort"] = "high" }, which, oc);
        Assert.Equal("high", tool!.Effort);

        // an opencode without --variant gets no effort, so the run gets no --variant either
        var effort = new JsonObject { ["reviewer_effort"] = "high" };
        Assert.Equal(string.Empty, ReviewerTools.Resolve(effort, which, oc, _ => false).Tool!.Effort);
        Assert.Equal("high", ReviewerTools.Resolve(effort, which, oc, exe => exe == "/opt/oc").Tool!.Effort);
        Assert.True(Opencode.HelpNamesVariant("  -m, --model\n  --variant  reasoning variant"));
        Assert.False(Opencode.HelpNamesVariant("  --model\n  --no-variant-x"));
        // a fresh probe of the detector replaces the cached answer: the reviewer follows an opencode updated in place
        const string Updated = "/opt/oc-updated-in-place";
        Opencode.RememberVariant(Updated, false);
        Assert.False(Opencode.TakesVariant(Updated, (_, _, _, _) => throw new InvalidOperationException("cached")));
        Opencode.RememberVariant(Updated, true);
        Assert.True(Opencode.TakesVariant(Updated, (_, _, _, _) => throw new InvalidOperationException("cached")));

        (_, error) = ReviewerTools.Resolve(new JsonObject { ["reviewer_tool"] = "custom-nope" }, which, oc);
        Assert.Contains("нет такого CLI «custom-nope»", error, StringComparison.Ordinal);
    }
}
