using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Service.Desktop;
using Aiflow.Tools;

namespace Aiflow.Service.Harness;

/// <summary>
/// A program that runs aiflow's plugin or its MCP server (Claude Code, the Claude app, Codex, Gemini CLI, Qwen Code,
/// opencode). Every command that changes one
/// names it explicitly (<c>--harness &lt;name&gt;</c>); the commands and the panel know harnesses only through
/// <see cref="Harnesses"/>.
/// </summary>
public interface IHarness
{
    /// <summary>The name of <c>--harness</c>: <c>claude-code</c>, <c>claude-desktop</c>.</summary>
    string Name { get; }

    /// <summary>The name a user reads: <c>Claude Code</c>.</summary>
    string Title { get; }

    /// <summary>The harness is on this machine.</summary>
    bool IsInstalled();

    /// <summary>The harness has an aiflow plugin that <see cref="UpdatePlugin"/> updates.</summary>
    bool SupportsPluginUpdate { get; }

    /// <summary>aiflow installs the plugin of this harness itself (<see cref="InstallPlugin"/>).</summary>
    bool SupportsPluginInstall => false;

    /// <summary>The MCP entry of aiflow is added on its own (<see cref="InstallMcp"/>), not only with the plugin.</summary>
    bool SupportsMcpInstall => true;

    /// <summary>Updates the aiflow plugin of this harness (Claude Code: from its marketplace; the staged harnesses: to this app's version).</summary>
    HarnessStep UpdatePlugin();

    /// <summary>Installs the aiflow plugin of this harness; reached only with <see cref="SupportsPluginInstall"/>.</summary>
    HarnessStep InstallPlugin() => HarnessStep.Failed(
        [Lang.L($"у харнесса '{Name}' нет операции «{Harnesses.PluginInstall}»", $"harness '{Name}' has no operation \"{Harnesses.PluginInstall}\"")], []);

    /// <summary>
    /// The installed aiflow plugin of this harness: installed or not, and its version; null when the harness has no
    /// plugin or its list cannot be read.
    /// </summary>
    PluginEntry? InstalledPlugin() => null;

    /// <summary>Adds the MCP entry of aiflow (<see cref="Autostart.DesktopEntry"/>) to this harness.</summary>
    HarnessStep InstallMcp();
}

/// <summary>
/// The aiflow plugin of a harness: <see cref="Installed"/>, its version as the harness lists it (a short SHA, or the app
/// version of a staged plugin), and <see cref="Latest"/>: the version an update would install (the app version for a
/// staged plugin; null when it is not known).
/// </summary>
public sealed record PluginEntry(bool Installed, string? Version, string? Latest = null);

/// <summary>
/// What one harness operation did: <see cref="Ok"/>, whether something <see cref="Changed"/>, the lines to show and, on a
/// failure, the commands to run by hand.
/// </summary>
public sealed record HarnessStep(bool Ok, bool Changed, IReadOnlyList<string> Lines, IReadOnlyList<string> Manual)
{
    public static HarnessStep Done(bool changed, params string[] lines) => new(true, changed, lines, []);

    public static HarnessStep Failed(IReadOnlyList<string> lines, IReadOnlyList<string> manual) => new(false, false, lines, manual);

    /// <summary>The text the CLI prints and the panel shows: the lines, then the commands to run by hand.</summary>
    public string Text()
    {
        var lines = new List<string>(Lines);
        if (!Ok && Manual.Count > 0)
        {
            lines.Add(Lang.L("Выполните вручную:", "Run by hand:"));
            lines.AddRange(Manual.Select(m => "  " + m));
        }

        return string.Join('\n', lines);
    }
}

/// <summary>
/// What the harnesses take from outside: programs, the environment, the platform, the home and the MCP entry. The
/// defaults are the real ones; tests give a fake runner and temporary folders, so no test starts the real
/// <c>claude</c> or touches the real config of the Claude app.
/// </summary>
public sealed record HarnessEnv
{
    /// <summary>How programs run.</summary>
    public RunProcess Run { get; init; } = ProcessRunner.Default;

    /// <summary>Finds a program on <c>PATH</c>, or null.</summary>
    public Func<string, string?> Which { get; init; } = ProcessRunner.Which;

    /// <summary>A variable of the environment (<c>APPDATA</c>, <c>LOCALAPPDATA</c>), or null.</summary>
    public Func<string, string?> Variable { get; init; } = Environment.GetEnvironmentVariable;

    /// <summary>The operating system: <c>windows</c>, <c>macos</c> or <c>linux</c>.</summary>
    public string Platform { get; init; } = Launcher.CurrentPlatform;

    /// <summary>The home folder of the user.</summary>
    public string UserHome { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>The MCP entry of aiflow: the same record that <c>aiflow mcp --config</c> prints.</summary>
    public Func<JsonObject> McpEntry { get; init; } = () => Autostart.DesktopEntry(new DesktopPlaces());

    /// <summary>The environment of the <c>claude</c> calls (<see cref="ClaudeEnv.Env"/>).</summary>
    public Func<IReadOnlyDictionary<string, string>> ClaudeEnvironment { get; init; } = () => ClaudeEnv.Env();

    /// <summary>The opencode that aiflow runs (<see cref="Opencode.Exe"/>: the service file, OpenCode Desktop, PATH), or null.</summary>
    public Func<string?> OpencodeExe { get; init; } = () => Opencode.Exe();

    /// <summary>The aiflow home: the staged plugins live in <c>&lt;home&gt;/plugins/&lt;tool&gt;</c>.</summary>
    public Func<string> AiflowHome { get; init; } = AiflowPaths.Home;

    /// <summary>The version of the app: the version of the staged plugins.</summary>
    public string AppVersion { get; init; } = BuildInfo.Current;
}
