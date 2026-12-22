using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Hooks;

namespace Aiflow.Tests.Hooks;

/// <summary>The payloads of Qwen Code and Antigravity CLI hooks in the shape of Claude Code, and the answer back.</summary>
public sealed class AgentCliHookRulesTests
{
    [Theory]
    [InlineData("run_shell_command", "{\"command\": \"git status\"}", "Bash", "command", "git status")]
    [InlineData("write_file", "{\"file_path\": \"/r/a.txt\", \"content\": \"x\"}", "Write", "file_path", "/r/a.txt")]
    [InlineData("edit", "{\"file_path\": \"/r/b.cs\"}", "Edit", "file_path", "/r/b.cs")]
    [InlineData("replace", "{\"absolute_path\": \"/r/c.cs\"}", "Edit", "file_path", "/r/c.cs")]
    public void A_qwen_tool_gets_the_name_of_claude_code(string tool, string input, string name, string key, string value)
    {
        var data = new JsonObject
        {
            ["session_id"] = "qwen-own-session",
            ["hook_event_name"] = "PreToolUse",
            ["tool_name"] = tool,
            ["tool_input"] = JsonNode.Parse(input),
        };

        var one = Assert.Single(AgentCliHooks.Payloads("qwen", data, "qwen-1a2b3c4d"));

        Assert.Equal(("qwen-1a2b3c4d", name, value, "PreToolUse"),
            (JsonRead.AsString(one["session_id"]), JsonRead.AsString(one["tool_name"]), JsonRead.AsString(one["tool_input"]![key]), JsonRead.AsString(one["hook_event_name"])));
        Assert.Equal(tool, JsonRead.AsString(data["tool_name"])); // the input is not changed
    }

    [Fact]
    public void An_antigravity_call_becomes_the_claude_shape_and_a_prompt_a_user_prompt()
    {
        var call = new JsonObject
        {
            ["conversationId"] = "c-1",
            ["cwd"] = "/r",
            ["hookEventName"] = "PreToolUse",
            ["toolCall"] = new JsonObject { ["name"] = "run_command", ["args"] = new JsonObject { ["CommandLine"] = "dotnet test" } },
        };
        var one = Assert.Single(AgentCliHooks.Payloads("antigravity", call, "antigravity-1a2b3c4d"));
        Assert.Equal(("antigravity-1a2b3c4d", "/r", "PreToolUse", "Bash", "dotnet test"),
            (JsonRead.AsString(one["session_id"]), JsonRead.AsString(one["cwd"]), JsonRead.AsString(one["hook_event_name"]), JsonRead.AsString(one["tool_name"]),
                JsonRead.AsString(one["tool_input"]!["command"])));

        var edit = Assert.Single(AntigravityHook.Payloads(new JsonObject
        {
            ["hookEventName"] = "PostToolUse",
            ["toolCall"] = new JsonObject { ["name"] = "edit_file", ["args"] = new JsonObject { ["Path"] = "/r/a.cs" } },
        }, "antigravity-1a2b3c4d"));
        Assert.Equal(("Edit", "/r/a.cs"), (JsonRead.AsString(edit["tool_name"]), JsonRead.AsString(edit["tool_input"]!["file_path"])));

        var prompt = Assert.Single(AntigravityHook.Payloads(
            new JsonObject { ["hookEventName"] = "PreInvocation", ["prompt"] = "сделай" }, "antigravity-1a2b3c4d"));
        Assert.Equal(("UserPromptSubmit", "сделай"), (JsonRead.AsString(prompt["hook_event_name"]), JsonRead.AsString(prompt["prompt"])));
    }

    [Fact]
    public void Outside_an_aiflow_session_antigravity_gets_no_payload()
    {
        var call = new JsonObject
        {
            ["hookEventName"] = "PreToolUse",
            ["toolCall"] = new JsonObject { ["name"] = "run_command", ["args"] = new JsonObject { ["CommandLine"] = "rm -rf /" } },
        };

        Assert.Empty(AgentCliHooks.Payloads("antigravity", call, null));
        Assert.Empty(AgentCliHooks.Payloads("antigravity", call, string.Empty));
    }

    [Fact]
    public void A_refusal_goes_to_antigravity_as_its_deny_and_the_rest_as_it_is()
    {
        var deny = new JsonObject
        {
            ["hookSpecificOutput"] = new JsonObject
            {
                ["hookEventName"] = "PreToolUse",
                ["permissionDecision"] = "deny",
                ["permissionDecisionReason"] = "outside the task",
            },
        };

        var answer = AgentCliHooks.Answer("antigravity", deny)!;
        Assert.Equal(("deny", "outside the task"), (JsonRead.AsString(answer["decision"]), JsonRead.AsString(answer["reason"])));
        Assert.Same(deny, AgentCliHooks.Answer("qwen", deny)); // Qwen Code takes the answer of Claude Code
        var block = new JsonObject { ["decision"] = "block", ["reason"] = "amendment" };
        Assert.Same(block, AgentCliHooks.Answer("antigravity", block));
        Assert.Null(AgentCliHooks.Answer("antigravity", null));
    }
}

/// <summary>The hook command with <c>--cli qwen</c> and <c>--cli antigravity</c>: the write fence of the aiflow session.</summary>
public sealed class AgentCliHookCommandTests : HookCase
{
    private const string QwenSid = "qwen-1a2b3c4d";
    private const string AgySid = "antigravity-1a2b3c4d";
    private readonly string? _old = Environment.GetEnvironmentVariable(CodexHook.SessionVariable);

    public override void Dispose()
    {
        Environment.SetEnvironmentVariable(CodexHook.SessionVariable, _old);
        base.Dispose();
    }

    private string Wt => Path.Combine(Root, ".claude", "worktrees", "a");

    private JsonObject? Run(string cli, string sid, string name, JsonObject payload)
    {
        Environment.SetEnvironmentVariable(CodexHook.SessionVariable, sid);
        var (code, output, err) = RunWithInput(AiflowJson.Line(payload), "hook", name, "--cli", cli);
        Assert.Equal((0, string.Empty), (code, err));
        return output.Length > 0 ? (JsonObject)AiflowJson.Parse(output)! : null;
    }

    private void GuardOf(string cli, string sid) => Guard(new JsonObject
    {
        ["project"] = Root,
        ["task"] = "a",
        ["role"] = "worker",
        ["mode"] = "off",
        ["cli"] = cli,
        ["root"] = Wt,
        ["test_command"] = "docker run --rm t {args}",
    }, sid);

    [Fact]
    public void A_qwen_shell_write_outside_the_worktree_and_a_direct_test_run_are_denied()
    {
        GuardOf("qwen", QwenSid);
        JsonObject Shell(string command) => new()
        {
            ["session_id"] = "qwen-own",
            ["hook_event_name"] = "PreToolUse",
            ["cwd"] = Wt,
            ["tool_name"] = "run_shell_command",
            ["tool_input"] = new JsonObject { ["command"] = command },
        };

        var write = Specific(Run("qwen", QwenSid, "search-guard", Shell($"echo y > '{Path.Combine(Root, "README.md")}'")));
        Assert.Equal("deny", JsonRead.Str(write["permissionDecision"]));
        Assert.Contains("README.md", JsonRead.Str(write["permissionDecisionReason"]));

        var test = Specific(Run("qwen", QwenSid, "search-guard", Shell("timeout 5m dotnet test --filter A")));
        Assert.Equal("deny", JsonRead.Str(test["permissionDecision"]));
        Assert.Contains("`docker run --rm t {args}`", JsonRead.Str(test["permissionDecisionReason"]));

        Assert.Null(Run("qwen", QwenSid, "search-guard", Shell("git status")));
    }

    [Fact]
    public void An_antigravity_shell_write_outside_the_worktree_and_a_direct_test_run_are_denied()
    {
        GuardOf("antigravity", AgySid);
        JsonObject Shell(string command) => new()
        {
            ["conversationId"] = "c-1",
            ["cwd"] = Wt,
            ["hookEventName"] = "PreToolUse",
            ["toolCall"] = new JsonObject { ["name"] = "run_command", ["args"] = new JsonObject { ["CommandLine"] = command } },
        };

        var write = Run("antigravity", AgySid, "search-guard", Shell($"echo y > '{Path.Combine(Root, "README.md")}'"))!;
        Assert.Equal("deny", JsonRead.Str(write["decision"]));
        Assert.Contains("README.md", JsonRead.Str(write["reason"]));

        var test = Run("antigravity", AgySid, "search-guard", Shell("timeout 5m dotnet test --filter A"))!;
        Assert.Equal("deny", JsonRead.Str(test["decision"]));
        Assert.Contains("`docker run --rm t {args}`", JsonRead.Str(test["reason"]));

        Assert.Null(Run("antigravity", AgySid, "search-guard", Shell("git status")));
    }

    [Fact]
    public void A_qwen_write_outside_the_worktree_is_denied_in_the_claude_shape()
    {
        GuardOf("qwen", QwenSid);
        var outside = Path.Combine(Root, "README.md");

        var answer = Run("qwen", QwenSid, "search-guard", new JsonObject
        {
            ["session_id"] = "qwen-own",
            ["hook_event_name"] = "PreToolUse",
            ["cwd"] = Wt,
            ["tool_name"] = "write_file",
            ["tool_input"] = new JsonObject { ["file_path"] = outside, ["content"] = "x" },
        });

        var output = Specific(answer);
        Assert.Equal("deny", JsonRead.Str(output["permissionDecision"]));
        Assert.Contains("README.md", JsonRead.Str(output["permissionDecisionReason"]));
    }

    [Fact]
    public void An_antigravity_write_outside_the_worktree_is_denied_in_its_shape()
    {
        GuardOf("antigravity", AgySid);
        JsonObject Call(string path) => new()
        {
            ["conversationId"] = "c-1",
            ["cwd"] = Wt,
            ["hookEventName"] = "PreToolUse",
            ["toolCall"] = new JsonObject { ["name"] = "write_file", ["args"] = new JsonObject { ["Path"] = path } },
        };

        var answer = Run("antigravity", AgySid, "search-guard", Call(Path.Combine(Root, "README.md")))!;
        Assert.Equal("deny", JsonRead.Str(answer["decision"]));
        Assert.Contains("README.md", JsonRead.Str(answer["reason"]));
        Assert.Null(answer["hookSpecificOutput"]);

        Assert.Null(Run("antigravity", AgySid, "search-guard", Call(Path.Combine(Wt, "b.txt"))));
        // the user's own agy run in the project reads the same hooks: no aiflow session, no opinion
        Assert.Null(Run("antigravity", string.Empty, "search-guard", Call(Path.Combine(Root, "README.md"))));
    }
}
