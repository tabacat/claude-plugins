namespace Aiflow.Core.Tests;

/// <summary>The command lines of the desktop entries and the platforms that have them.</summary>
public sealed class DesktopCommandsTests
{
    [Fact]
    public void Protocol_command_runs_the_binary_through_conhost_with_the_address_last()
    {
        Assert.Equal(
            "\"C:\\W\\conhost.exe\" --headless \"C:\\a b\\aiflow.exe\" desktop url \"%1\"",
            DesktopCommands.ProtocolCommand(@"C:\W\conhost.exe", @"C:\a b\aiflow.exe"));
        Assert.Equal("\"C:\\a b\\aiflow.exe\" desktop service", DesktopCommands.ServiceLine(null, @"C:\a b\aiflow.exe"));
        Assert.Equal(["desktop", "mcp"], DesktopCommands.Args("mcp"));
    }

    [Theory]
    [InlineData("windows", true)]
    [InlineData("linux", true)]
    [InlineData("macos", false)]
    public void Entries_run_the_binary_everywhere_but_macos(string platform, bool expected) =>
        Assert.Equal(expected, DesktopCommands.UsesBinary(platform));
}
