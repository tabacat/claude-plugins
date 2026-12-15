using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>
/// The commands that the desktop entry points of the <c>dotnet</c> engine run (the autostart, the <c>aiflow://</c>
/// handler, the terminal command, the MCP entry of the Claude app): the .NET binary with <c>desktop --cache &lt;dir&gt;
/// --root &lt;dir&gt; &lt;mode&gt;</c>, no Python. The service writes them and <see cref="PanelLinksProvider"/> compares
/// with them, so both build them here. With the <c>python</c> engine (or on macOS, which has no binary) the Python
/// launchers stay.
/// </summary>
public static class DesktopCommands
{
    /// <summary>The verb of the binary that replaces <c>launcher.py</c>.</summary>
    public const string Verb = "desktop";

    /// <summary>
    /// The engine of the entries that are written: <c>"engine"</c> of <c>config.json</c> in <paramref name="home"/>;
    /// only an explicit <c>python</c> is python, a missing or unknown value is <c>dotnet</c>. <c>AIFLOW_ENGINE</c> is not
    /// read: the entries run later, without the environment of the writer.
    /// </summary>
    public static string Engine(string home) =>
        (PyJson.Read(Path.Combine(home, "config.json")) as JsonObject)?["engine"] is JsonValue v && v.TryGetValue<string>(out var s)
            && s == "python"
            ? "python"
            : "dotnet";

    /// <summary>The entries run the binary: not macOS (no binary is released for it) and not the <c>python</c> engine.</summary>
    public static bool UsesBinary(string platform, string home) => platform != "macos" && Engine(home) == "dotnet";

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

    /// <summary>The folder of the installs: the parent of the plugin root (the <c>CACHE</c> of <c>launcher.py</c>).</summary>
    public static string Cache(string root) => Path.GetDirectoryName(Full(root)) ?? Full(root);

    /// <summary>The arguments of the binary for <paramref name="mode"/>: <c>desktop --cache … --root … mode</c>.</summary>
    public static List<string> Args(string root, params string[] mode) => [Verb, "--cache", Cache(root), "--root", Full(root), .. mode];

    /// <summary>
    /// A Windows command line: <c>"&lt;conhost&gt;" --headless "&lt;exe&gt;" desktop --cache "…" --root "…" &lt;tail&gt;</c>;
    /// without <paramref name="conhost"/> the binary first. <paramref name="tail"/> is written as it is.
    /// </summary>
    public static string WindowsLine(string? conhost, string exe, string root, string tail) =>
        (conhost is null ? string.Empty : $"\"{conhost}\" --headless ")
        + $"\"{exe}\" {Verb} --cache \"{Cache(root)}\" --root \"{Full(root)}\" {tail}";

    /// <summary>The service at sign-in (the <c>Run</c> value, the WMI start).</summary>
    public static string ServiceLine(string? conhost, string exe, string root) => WindowsLine(conhost, exe, root, "service");

    /// <summary>The command of <c>aiflow://</c>: the address goes as <c>url "%1"</c>.</summary>
    public static string ProtocolCommand(string? conhost, string exe, string root) => WindowsLine(conhost, exe, root, "url \"%1\"");

    /// <summary>
    /// The command that the service of this executable registers for <c>aiflow://</c>: the binary's when the engine of
    /// the home is <c>dotnet</c> on Windows, else the Python launcher's (<see cref="PanelLinks.ProtocolCommand"/>).
    /// </summary>
    public static string? ExpectedProtocolCommand()
    {
        var home = AiflowPaths.Home();
        if (OperatingSystem.IsWindows() && UsesBinary("windows", home) && Environment.ProcessPath is { } exe
            && AiflowPaths.PluginRoot() is { } root)
        {
            return ProtocolCommand(Conhost(), exe, root);
        }

        return PanelLinks.ProtocolCommand();
    }

    /// <summary>The plugin root as the entries name it: full, without a separator at the end.</summary>
    public static string Root(string root) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

    private static string Full(string root) => Root(root);
}
