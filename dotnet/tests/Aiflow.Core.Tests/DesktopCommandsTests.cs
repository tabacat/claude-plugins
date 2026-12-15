using System.Text.Json.Nodes;

namespace Aiflow.Core.Tests;

/// <summary>The command lines of the desktop entries of the <c>dotnet</c> engine and the choice of the engine.</summary>
public sealed class DesktopCommandsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("aiflow-desk-").FullName;

    private string Root => Path.Combine(_dir, "cache", "mkt", "aiflow", "1.2.3");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Protocol_command_runs_the_binary_through_conhost_with_the_address_last()
    {
        var cache = Path.Combine(_dir, "cache", "mkt", "aiflow");

        Assert.Equal(
            $"\"C:\\W\\conhost.exe\" --headless \"C:\\a b\\aiflow.exe\" desktop --cache \"{cache}\" --root \"{Root}\" url \"%1\"",
            DesktopCommands.ProtocolCommand(@"C:\W\conhost.exe", @"C:\a b\aiflow.exe", Root + Path.DirectorySeparatorChar));
        Assert.Equal(
            $"\"C:\\a b\\aiflow.exe\" desktop --cache \"{cache}\" --root \"{Root}\" service",
            DesktopCommands.ServiceLine(null, @"C:\a b\aiflow.exe", Root));
        Assert.Equal(["desktop", "--cache", cache, "--root", Root, "mcp"], DesktopCommands.Args(Root, "mcp"));
    }

    [Theory]
    [InlineData(null, "dotnet")]
    [InlineData("python", "python")]
    [InlineData("dotnet", "dotnet")]
    [InlineData("java", "dotnet")]
    public void Engine_of_the_entries_is_python_only_when_the_config_says_so(string? engine, string expected)
    {
        if (engine is not null)
        {
            PyJson.Write(Path.Combine(_dir, "config.json"), new JsonObject { ["engine"] = engine });
        }

        Assert.Equal(expected, DesktopCommands.Engine(_dir));
        Assert.Equal(expected == "dotnet", DesktopCommands.UsesBinary("linux", _dir));
        Assert.False(DesktopCommands.UsesBinary("macos", _dir));
    }
}
