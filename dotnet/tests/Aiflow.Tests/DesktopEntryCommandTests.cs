using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Service.Desktop;

namespace Aiflow.Tests;

/// <summary>The two commands of the desktop entries: <c>aiflow desktop …</c> and <c>aiflow mcp --config</c>.</summary>
public sealed class DesktopEntryCommandTests() : CliCase("en")
{
    [Fact]
    public void Desktop_goes_past_the_parser_with_every_argument()
    {
        var cache = Path.Combine(Tmp, "claude", "plugins", "cache", "mkt", "aiflow");
        var install = Path.Combine(cache, "1.2.3");
        PyJson.Write(Path.Combine(install, ".claude-plugin", "plugin.json"), new JsonObject { ["name"] = "aiflow" });
        var children = new List<DesktopChild>();
        DesktopVerb = DesktopVerb with
        {
            Spawn = child =>
            {
                children.Add(child);
                return 3;
            },
            Home = () => Env.AiflowHome,
            Variable = _ => null,
            Windows = true,
        };
        var exe = Path.Combine(Env.AiflowHome, "bin", "1.2.3", "aiflow.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.WriteAllText(exe, string.Empty);
        RepoRoot = () => throw new AiflowError("not a git repository");

        var (code, stdout, stderr) = Run("desktop", "--cache", cache, "cli", "--help", "--bogus");

        Assert.Equal(3, code);
        Assert.Equal(string.Empty, stdout + stderr);
        Assert.Equal([exe, "--help", "--bogus"], Assert.Single(children).Args);
    }

    [Fact]
    public void Mcp_config_prints_the_entry_of_the_binary()
    {
        var root = Path.Combine(Tmp, "claude", "plugins", "cache", "mkt", "aiflow", "1.2.3");
        var exe = Path.Combine(Tmp, "aiflow.exe");
        Desktop = Desktop with { Exe = () => exe, PluginRoot = root };

        var (code, stdout, stderr) = Run("mcp", "--config");

        Assert.Equal(0, code);
        Assert.Equal(string.Empty, stderr);
        var expected = new JsonObject
        {
            ["mcpServers"] = new JsonObject
            {
                ["aiflow"] = new JsonObject
                {
                    ["command"] = exe,
                    ["args"] = new JsonArray("desktop", "--cache", Path.GetDirectoryName(root), "--root", root, "mcp"),
                },
            },
        };
        Assert.Equal(PyJson.Indented(expected, 2) + "\n", stdout);
    }

    [Fact]
    public void Mcp_config_on_macos_says_there_is_no_build()
    {
        Desktop = Desktop with { Platform = "macos", Exe = () => Path.Combine(Tmp, "aiflow.exe"), PluginRoot = Path.Combine(Tmp, "plugin") };

        var (code, stdout, stderr) = Run("mcp", "--config");

        Assert.Equal(1, code);
        Assert.Equal(string.Empty, stdout);
        Assert.Equal("aiflow: no .NET build for macOS\n", stderr);
    }
}
