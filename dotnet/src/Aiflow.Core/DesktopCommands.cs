namespace Aiflow.Core;

/// <summary>
/// The commands that the desktop entry points run (the autostart, the <c>aiflow://</c> handler, the Start menu
/// shortcut, the MCP entry of the Claude app): the installed binary with <c>desktop &lt;mode&gt;</c>. The service and
/// the install hook write them and <see cref="PanelLinksProvider"/> compares with them, so all build them here. macOS
/// has no binary and no entries.
/// </summary>
public static class DesktopCommands
{
    /// <summary>The verb of the binary that the desktop entries run.</summary>
    public const string Verb = "desktop";

    /// <summary>The entries run the binary: not on macOS, for which no binary is released.</summary>
    public static bool UsesBinary(string platform) => platform != "macos";

    /// <summary>
    /// Windows: <c>conhost.exe</c> of System32 when it starts a console program without a window
    /// (<c>--headless</c>, Windows 10 1809, build 17763, or newer); null: none, the binary is started as it is.
    /// </summary>
    public static string? Conhost()
    {
        if (!OperatingSystem.IsWindows() || Environment.OSVersion.Version.Build < 17763)
        {
            return null;
        }

        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "conhost.exe");
        return File.Exists(path) ? path : null;
    }

    /// <summary>The arguments of the binary for <paramref name="mode"/>: <c>desktop mode</c>.</summary>
    public static List<string> Args(params string[] mode) => [Verb, .. mode];

    /// <summary>
    /// A Windows command line: <c>"&lt;conhost&gt;" --headless "&lt;exe&gt;" desktop &lt;tail&gt;</c>; without
    /// <paramref name="conhost"/> the binary first. <paramref name="tail"/> is written as it is.
    /// </summary>
    public static string WindowsLine(string? conhost, string exe, string tail) =>
        (conhost is null ? string.Empty : $"\"{conhost}\" --headless ") + $"\"{exe}\" {Verb} {tail}";

    /// <summary>The service at sign-in (the <c>Run</c> value, the WMI start).</summary>
    public static string ServiceLine(string? conhost, string exe) => WindowsLine(conhost, exe, "service");

    /// <summary>The command of <c>aiflow://</c>: the address goes as <c>url "%1"</c>.</summary>
    public static string ProtocolCommand(string? conhost, string exe) => WindowsLine(conhost, exe, "url \"%1\"");

    /// <summary>The command that the service of this executable registers for <c>aiflow://</c> (Windows); null elsewhere.</summary>
    public static string? ExpectedProtocolCommand() =>
        OperatingSystem.IsWindows() && Environment.ProcessPath is { } exe ? ProtocolCommand(Conhost(), exe) : null;
}
