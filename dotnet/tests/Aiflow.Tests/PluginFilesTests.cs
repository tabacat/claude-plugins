using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Tests;

/// <summary>
/// The plugin is text only: no binary, no scripts, no texts the app reads. Its hooks and its MCP server call the
/// installed <c>aiflow</c> from PATH.
/// </summary>
public sealed class PluginFilesTests
{
    private static readonly string Plugin = Path.Combine(RepoPaths.Root, "plugins", "aiflow");

    [Theory]
    [InlineData("bin")]
    [InlineData("lib")]
    [InlineData("prompts")]
    [InlineData("templates")]
    [InlineData("web")]
    [InlineData("protocol")]
    public void Plugin_has_no_folder_of_the_app(string folder)
    {
        Assert.False(Directory.Exists(Path.Combine(Plugin, folder)), folder);
    }

    [Fact]
    public void No_plugin_file_names_the_plugin_root_or_its_binary()
    {
        foreach (var file in Directory.EnumerateFiles(Plugin, "*", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("CLAUDE_PLUGIN_ROOT", text, StringComparison.Ordinal);
            Assert.DoesNotContain("bin/aiflow", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Mcp_server_is_the_installed_app()
    {
        var mcp = AiflowJson.Parse(File.ReadAllText(Path.Combine(Plugin, ".mcp.json")));

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"mcpServers": {"aiflow": {"command": "aiflow", "args": ["mcp"]}}}"""), mcp));
    }

    [Fact]
    public void Hooks_and_monitors_call_aiflow_from_path()
    {
        var commands = Commands(AiflowJson.Parse(File.ReadAllText(Path.Combine(Plugin, "hooks", "hooks.json"))))
            .Concat(Commands(AiflowJson.Parse(File.ReadAllText(Path.Combine(Plugin, "monitors", "monitors.json")))))
            .ToList();

        Assert.NotEmpty(commands);
        Assert.All(commands, c => Assert.StartsWith("aiflow ", c, StringComparison.Ordinal));
        Assert.Contains("aiflow hook search-guard", commands);
        Assert.Contains("aiflow hook prompt", commands);
        Assert.Contains("aiflow hook inbox", commands);
        Assert.Contains(commands, c => c.StartsWith("aiflow doctor --hook --min-version ", StringComparison.Ordinal));
        Assert.Contains("aiflow gh-env --hook", commands);
        Assert.Contains("aiflow run --events", commands);
    }

    [Theory]
    [InlineData("PreToolUse")]
    [InlineData("PostToolUse")]
    public void The_search_guard_sees_both_shells(string evt)
    {
        var hooks = AiflowJson.Parse(File.ReadAllText(Path.Combine(Plugin, "hooks", "hooks.json")));
        var group = Assert.Single(hooks!["hooks"]![evt]!.AsArray(), g => Commands(g).Contains("aiflow hook search-guard"));
        var tools = group!["matcher"]!.GetValue<string>().Split('|');

        Assert.Contains("Bash", tools);
        Assert.Contains("PowerShell", tools);
    }

    [Fact]
    public void The_message_guard_sees_SendMessage()
    {
        var hooks = AiflowJson.Parse(File.ReadAllText(Path.Combine(Plugin, "hooks", "hooks.json")));
        var group = Assert.Single(hooks!["hooks"]!["PreToolUse"]!.AsArray(), g => Commands(g).Contains("aiflow hook message-guard"));

        Assert.Equal("SendMessage", group!["matcher"]!.GetValue<string>());
    }

    // every "command" string in a JSON tree
    private static IEnumerable<string> Commands(JsonNode? node) => node switch
    {
        JsonObject o => o.SelectMany(p => p.Key == "command" && p.Value is JsonValue v && v.TryGetValue<string>(out var s)
            ? [s]
            : Commands(p.Value)),
        JsonArray a => a.SelectMany(Commands),
        _ => [],
    };
}
