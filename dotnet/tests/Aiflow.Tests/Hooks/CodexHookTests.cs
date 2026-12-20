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
            (Py.AsString(one["session_id"]), Py.AsString(one["tool_name"]), Py.AsString(one["tool_input"]!["command"])));
        Assert.Equal("0199-thread-of-codex", Py.AsString(data["session_id"])); // the input is not changed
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
            Assert.All(list, p => Assert.Equal("Edit", Py.AsString(p["tool_name"])));
            Assert.Equal(files, list.Select(p => Py.Str(p["tool_input"]!["file_path"])));
        }
    }

    [Fact]
    public void Another_tool_passes_as_it_is()
    {
        var one = Assert.Single(CodexHook.Payloads(new JsonObject { ["tool_name"] = "mcp__aiflow__aiflow_tasks", ["prompt"] = "x" }, "codex-1a2b3c4d"));
        Assert.Equal("mcp__aiflow__aiflow_tasks", Py.AsString(one["tool_name"]));
        Assert.Equal("codex-1a2b3c4d", Py.AsString(one["session_id"]));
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
        var (code, output, err) = RunWithInput(PyJson.Line(payload), "hook", name, "--cli", "codex");
        Assert.Equal((0, string.Empty), (code, err));
        return output.Length > 0 ? (JsonObject)PyJson.Parse(output)! : null;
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
        Assert.Equal("deny", Py.Str(output["permissionDecision"]));
        Assert.Contains("`docker run --rm t {args}`", Py.Str(output["permissionDecisionReason"]));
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
