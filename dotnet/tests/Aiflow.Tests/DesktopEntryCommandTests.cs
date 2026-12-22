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
        var children = new List<DesktopChild>();
        var exe = Path.Combine(Tmp, "app", "aiflow.exe");
        DesktopVerb = DesktopVerb with
        {
            Spawn = child =>
            {
                children.Add(child);
                return 3;
            },
            Home = () => Env.AiflowHome,
            Variable = _ => null,
            Exe = () => exe,
        };
        RepoRoot = () => throw new AiflowError("not a git repository");

        var (code, stdout, stderr) = Run("desktop", "url", "aiflow://panel");

        Assert.Equal(3, code);
        Assert.Equal(string.Empty, stdout + stderr);
        Assert.Equal([exe, "url", "aiflow://panel"], Assert.Single(children).Args);
    }

    [Fact]
    public void Desktop_cli_is_an_unknown_mode()
    {
        DesktopVerb = DesktopVerb with { Spawn = _ => throw new InvalidOperationException("nothing starts"), Exe = () => "aiflow.exe" };

        var (code, _, stderr) = Run("desktop", "cli", "--help");

        Assert.Equal(2, code);
        Assert.StartsWith("usage: aiflow desktop {service|open|url <address>|mcp}", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Mcp_config_prints_the_entry_of_the_binary()
    {
        var exe = Path.Combine(Tmp, "aiflow.exe");
        Desktop = Desktop with { Exe = () => exe };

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
                    ["args"] = new JsonArray("mcp"),
                },
            },
        };
        Assert.Equal(AiflowJson.Indented(expected, 2) + "\n", stdout);
    }

    [Fact]
    public void Mcp_config_on_macos_says_there_is_no_build()
    {
        Desktop = Desktop with { Platform = "macos", Exe = () => Path.Combine(Tmp, "aiflow.exe") };

        var (code, stdout, stderr) = Run("mcp", "--config");

        Assert.Equal(1, code);
        Assert.Equal(string.Empty, stdout);
        Assert.Equal("aiflow: no .NET build for macOS\n", stderr);
    }
}
