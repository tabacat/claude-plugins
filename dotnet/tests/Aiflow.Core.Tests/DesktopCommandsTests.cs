namespace Aiflow.Core.Tests;

/// <summary>The command lines of the desktop entries and the platforms that have them.</summary>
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
    [InlineData("windows", true)]
    [InlineData("linux", true)]
    [InlineData("macos", false)]
    public void Entries_run_the_binary_everywhere_but_macos(string platform, bool expected) =>
        Assert.Equal(expected, DesktopCommands.UsesBinary(platform));
}
