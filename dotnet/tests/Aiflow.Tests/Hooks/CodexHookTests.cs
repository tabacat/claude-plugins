using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Hooks;

namespace Aiflow.Tests.Hooks;

/// <summary>The payload of a Codex hook in the shape of Claude Code (<c>aiflow hook &lt;name&gt; --cli codex</c>).</summary>
public sealed class CodexHookRulesTests
{
    [Fact]
    public void A_shell_call_becomes_bash_with_one_command_and_the_aiflow_session()
    {
        var data = new JsonObject
        {
            ["session_id"] = "0199-thread-of-codex",
            ["tool_name"] = "shell",
            ["tool_input"] = new JsonObject { ["command"] = new JsonArray("bash", "-lc", "git grep -n Foo -- src") },
        };

        var one = Assert.Single(CodexHook.Payloads(data, "codex-1a2b3c4d"));

        Assert.Equal(("codex-1a2b3c4d", "Bash", "git grep -n Foo -- src"),
            (JsonRead.AsString(one["session_id"]), JsonRead.AsString(one["tool_name"]), JsonRead.AsString(one["tool_input"]!["command"])));
        Assert.Equal("0199-thread-of-codex", JsonRead.AsString(data["session_id"])); // the input is not changed
    }

    [Theory]
    [InlineData("[\"git\", \"status\"]", "git status")]
    [InlineData("\"ls -la\"", "ls -la")]
    [InlineData("[\"pwsh\", \"-Command\", \"dotnet test\"]", "dotnet test")]
    public void The_command_is_one_line(string command, string line) =>
        Assert.Equal(line, CodexHook.Command(new JsonObject { ["command"] = JsonNode.Parse(command) }));

    [Fact]
    public void A_patch_is_one_edit_for_each_file()
    {
        const string Patch = "*** Begin Patch\n*** Update File: src/A.cs\n@@\n-a\n+b\n*** Add File: docs/new.md\n+x\n"
            + "*** Update File: src/Old.cs\n*** Move to: src/New.cs\n*** Delete File: tmp/x.txt\n*** End Patch\n";

        var direct = CodexHook.Payloads(new JsonObject
        {
            ["tool_name"] = "apply_patch",
            ["tool_input"] = new JsonObject { ["input"] = Patch },
        }, "codex-1a2b3c4d");
        var viaShell = CodexHook.Payloads(new JsonObject
        {
            ["tool_name"] = "shell",
            ["tool_input"] = new JsonObject { ["command"] = new JsonArray("bash", "-lc", "apply_patch <<'EOF'\n" + Patch + "EOF") },
        }, null);

        string[] files = ["src/A.cs", "docs/new.md", "src/Old.cs", "src/New.cs", "tmp/x.txt"];
        foreach (var list in new[] { direct, viaShell })
        {
            Assert.All(list, p => Assert.Equal("Edit", JsonRead.AsString(p["tool_name"])));
            Assert.Equal(files, list.Select(p => JsonRead.Str(p["tool_input"]!["file_path"])));
        }
    }

    [Fact]
    public void Another_tool_passes_as_it_is()
    {
        var one = Assert.Single(CodexHook.Payloads(new JsonObject { ["tool_name"] = "mcp__aiflow__aiflow_tasks", ["prompt"] = "x" }, "codex-1a2b3c4d"));
        Assert.Equal("mcp__aiflow__aiflow_tasks", JsonRead.AsString(one["tool_name"]));
        Assert.Equal("codex-1a2b3c4d", JsonRead.AsString(one["session_id"]));
    }
}

/// <summary>The hook command with <c>--cli codex</c>: the guard of the aiflow session judges the call of Codex.</summary>
public sealed class CodexHookCommandTests : HookCase
{
    private const string HostedSid = "codex-1a2b3c4d";
    private readonly string? _old = Environment.GetEnvironmentVariable(CodexHook.SessionVariable);

    public CodexHookCommandTests() => Environment.SetEnvironmentVariable(CodexHook.SessionVariable, HostedSid);

    public override void Dispose()
    {
        Environment.SetEnvironmentVariable(CodexHook.SessionVariable, _old);
        base.Dispose();
    }

    private JsonObject? Codex(string name, JsonObject payload)
    {
        var (code, output, err) = RunWithInput(AiflowJson.Line(payload), "hook", name, "--cli", "codex");
        Assert.Equal((0, string.Empty), (code, err));
        return output.Length > 0 ? (JsonObject)AiflowJson.Parse(output)! : null;
    }

    [Fact]
    public void A_direct_test_run_in_the_shell_is_refused_with_the_project_command()
    {
        Guard(new JsonObject
        {
            ["project"] = Root,
            ["task"] = "a",
            ["role"] = "worker",
            ["mode"] = "off",
            ["cli"] = "codex",
            ["test_command"] = "docker run --rm t {args}",
        }, HostedSid);

        var answer = Codex("search-guard", new JsonObject
        {
            ["session_id"] = "0199-thread-of-codex",
            ["hook_event_name"] = "PreToolUse",
            ["tool_name"] = "shell",
            ["tool_input"] = new JsonObject { ["command"] = new JsonArray("bash", "-lc", "timeout 5m dotnet test --filter A") },
        });

        var output = Specific(answer);
        Assert.Equal("deny", JsonRead.Str(output["permissionDecision"]));
        Assert.Contains("`docker run --rm t {args}`", JsonRead.Str(output["permissionDecisionReason"]));
    }

    // the same call as above, from the hook of the plugin or of a CLI without an adapter yet
    [Theory]
    [InlineData("--cli", "codex", "--plugin")]
    [InlineData("--cli", "gemini", "--plugin")]
    [InlineData("--cli", "qwen", "--plugin")]
    [InlineData("--cli", "cursor")]
    public void A_plugin_hook_in_an_aiflow_session_and_a_cli_without_an_adapter_do_nothing(params string[] flags)
    {
        Guard(new JsonObject
        {
            ["project"] = Root,
            ["task"] = "a",
            ["role"] = "worker",
            ["mode"] = "off",
            ["cli"] = "codex",
            ["test_command"] = "docker run --rm t {args}",
        }, HostedSid);
        var payload = new JsonObject
        {
            ["session_id"] = "0199-thread-of-codex",
            ["hook_event_name"] = "PreToolUse",
            ["tool_name"] = "shell",
            ["tool_input"] = new JsonObject { ["command"] = new JsonArray("bash", "-lc", "timeout 5m dotnet test --filter A") },
        };

        var (code, output, err) = RunWithInput(AiflowJson.Line(payload), ["hook", "search-guard", .. flags]);

        Assert.Equal((0, string.Empty, string.Empty), (code, output, err));
    }

    [Fact]
    public void A_plugin_hook_outside_an_aiflow_session_still_judges_the_call()
    {
        const string Thread = "0199-thread-of-codex"; // without the variable the hook keys the guard by the Codex thread
        Environment.SetEnvironmentVariable(CodexHook.SessionVariable, null);
        Guard(new JsonObject
        {
            ["project"] = Root,
            ["task"] = "a",
            ["role"] = "worker",
            ["mode"] = "off",
            ["cli"] = "codex",
            ["test_command"] = "docker run --rm t {args}",
        }, Thread);
        var payload = new JsonObject
        {
            ["session_id"] = Thread,
            ["hook_event_name"] = "PreToolUse",
            ["tool_name"] = "shell",
            ["tool_input"] = new JsonObject { ["command"] = new JsonArray("bash", "-lc", "timeout 5m dotnet test --filter A") },
        };

        var (code, output, err) = RunWithInput(AiflowJson.Line(payload), "hook", "search-guard", "--cli", "codex", "--plugin");

        Assert.Equal((0, string.Empty), (code, err));
        var answer = Specific((JsonObject)AiflowJson.Parse(output)!);
        Assert.Equal("deny", JsonRead.Str(answer["permissionDecision"]));
    }

    private string Wt => Path.Combine(Root, ".claude", "worktrees", "a");

    private void GuardOfTheWorktree() => Guard(new JsonObject
    {
        ["project"] = Root,
        ["task"] = "a",
        ["role"] = "worker",
        ["mode"] = "off",
        ["cli"] = "codex",
        ["root"] = Wt,
    }, HostedSid);

    private JsonObject Pre(string tool, JsonObject input) => new()
    {
        ["session_id"] = "0199-thread-of-codex",
        ["hook_event_name"] = "PreToolUse",
        ["cwd"] = Wt,
        ["tool_name"] = tool,
        ["tool_input"] = input,
    };

    [Fact]
    public void A_patch_or_a_shell_write_outside_the_worktree_is_denied()
    {
        GuardOfTheWorktree();
        var outside = Path.Combine(Root, "README.md");
        var patch = $"*** Begin Patch\n*** Update File: {Path.Combine(Wt, "a.txt")}\n+x\n*** Update File: {outside}\n+y\n*** End Patch\n";

        foreach (var payload in new[]
        {
            Pre("apply_patch", new JsonObject { ["input"] = patch }),
            Pre("shell", new JsonObject { ["command"] = new JsonArray("bash", "-lc", $"echo y > '{outside}'") }),
        })
        {
            var output = Specific(Codex("search-guard", payload));
            Assert.Equal("deny", JsonRead.Str(output["permissionDecision"]));
            Assert.Contains("README.md", JsonRead.Str(output["permissionDecisionReason"]));
        }

        var inside = $"*** Begin Patch\n*** Add File: {Path.Combine(Wt, "b.txt")}\n+x\n*** End Patch\n";
        Assert.Null(Codex("search-guard", Pre("apply_patch", new JsonObject { ["input"] = inside })));
    }

    [Fact]
    public void The_end_of_a_turn_wakes_the_project_by_the_aiflow_session_not_the_thread()
    {
        var monitor = new FileLock(Path.Combine(Store.Runs, "monitor.lock")); // the service runs the passes
        Assert.True(monitor.Acquire());
        try
        {
            Add("a", new JsonObject
            {
                ["state"] = "in_progress",
                ["sessions"] = new JsonObject
                {
                    ["worker"] = new JsonArray(new JsonObject { ["id"] = HostedSid, ["session_id"] = HostedSid, ["tool"] = "codex" }),
                },
            });
            var payload = new JsonObject
            {
                ["session_id"] = "0199-thread-of-codex",
                ["hook_event_name"] = "Stop",
                ["cwd"] = Path.Combine(Root, "docs"), // not the worktree: only the session id ties it to the task
            };

            var key = PanelLinks.ProjectKey(Root);
            Assert.Null(Codex("session-end", payload));
            Assert.Equal([key], Pokes);

            Environment.SetEnvironmentVariable(CodexHook.SessionVariable, null); // without the variable: the thread id
            Assert.Null(Codex("session-end", payload));
            Assert.Equal([key], Pokes);
        }
        finally
        {
            monitor.Release();
        }
    }

    [Fact]
    public void A_symbol_search_is_left_alone_on_codex()
    {
        Guard(new JsonObject { ["project"] = Root, ["task"] = "a", ["role"] = "worker", ["mode"] = "off", ["cli"] = "codex" }, HostedSid);

        Assert.Null(Codex("search-guard", new JsonObject
        {
            ["hook_event_name"] = "PostToolUse",
            ["tool_name"] = "shell",
            ["tool_input"] = new JsonObject { ["command"] = new JsonArray("bash", "-lc", "git grep -n IImageShrinker -- src") },
        }));
    }
}
