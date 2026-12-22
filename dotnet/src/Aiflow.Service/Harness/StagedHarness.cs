using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;
using static Aiflow.Core.Lang;

namespace Aiflow.Service.Harness;

/// <summary>
/// An agent CLI whose aiflow plugin the app writes itself (<see cref="PluginStage"/>) and the CLI installs from that
/// folder: Codex, Gemini CLI, Qwen Code, opencode. The name of the harness is the id of the CLI in the catalogue; the
/// CLI is found as the «Инструменты» row finds it. The MCP entry comes with the plugin.
/// </summary>
public abstract class StagedHarness(HarnessEnv env) : IHarness
{
    /// <summary>The name of the plugin in every CLI.</summary>
    protected const string Plugin = "aiflow";

    // an install copies files and may download nothing: five minutes is plenty
    private const int Timeout = 300;

    /// <summary>The plugin row of the panel waits for a list call: as short as a probe of the tools card.</summary>
    protected const int ListTimeout = 10;

    public abstract string Name { get; }

    public virtual string Title => CliCatalog.Find(Name)?.Name ?? Name;

    public bool SupportsPluginUpdate => true;

    public bool SupportsPluginInstall => true;

    public virtual bool SupportsMcpInstall => false;

    protected HarnessEnv Env => env;

    /// <summary>The staged folder of this CLI (<see cref="PluginStage.Root"/>).</summary>
    protected string StagedRoot => PluginStage.Root(env.AiflowHome(), Name);

    /// <summary>The staged plugin folder of this CLI (<see cref="PluginStage.PluginFolder"/>).</summary>
    protected string StagedPlugin => PluginStage.PluginFolder(env.AiflowHome(), Name);

    public bool IsInstalled() => Exe() is not null;

    public abstract HarnessStep InstallPlugin();

    public abstract HarnessStep UpdatePlugin();

    public abstract PluginEntry? InstalledPlugin();

    public virtual HarnessStep InstallMcp() => HarnessStep.Failed([McpWithPlugin(Title, Name)], []);

    /// <summary>The refusal of a separate MCP install: the MCP of this CLI comes with the plugin.</summary>
    public static string McpWithPlugin(string title, string name) =>
        L($"MCP aiflow для {title} ставится вместе с плагином: aiflow plugin install --harness {name}",
            $"the aiflow MCP for {title} comes with the plugin: aiflow plugin install --harness {name}");

    /// <summary>The program of the CLI, or null: the catalogue exes on PATH.</summary>
    protected virtual string? Exe() => CliCatalog.Find(Name)?.Exes.Select(env.Which).FirstOrDefault(p => p is not null);

    /// <summary>The program name in the lines and the manual commands.</summary>
    protected string Program => CliCatalog.Find(Name)?.Exes[0] ?? Name;

    /// <summary>The step when the CLI is not found: the commands to run once it is installed.</summary>
    protected HarnessStep NotFound(IReadOnlyList<string> manual) =>
        HarnessStep.Failed([L($"{Title} не найден на этом компьютере", $"{Title} is not found on this machine")], manual);

    /// <summary>
    /// Writes the plugin of this CLI (a new app version, or a folder without its stamp); adds its line to
    /// <paramref name="lines"/>. Null: done; else the failed step.
    /// </summary>
    protected HarnessStep? Stage(List<string> lines)
    {
        JsonObject? mcp;
        try
        {
            mcp = env.McpEntry();
        }
        catch (AiflowError)
        {
            mcp = null; // no installed binary (a development run): the overlay keeps `aiflow` on PATH
        }

        try
        {
            var (folder, written) = PluginStage.Stage(env.AiflowHome(), Name, env.AppVersion, mcp);
            lines.Add(written
                ? L($"плагин {env.AppVersion} записан: {folder}", $"plugin {env.AppVersion} written: {folder}")
                : L($"плагин {env.AppVersion} уже записан: {folder}", $"plugin {env.AppVersion} is already written: {folder}"));
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            lines.Add(L($"плагин не записан в {StagedRoot}: {e.Message}", $"the plugin is not written to {StagedRoot}: {e.Message}"));
            return HarnessStep.Failed(lines, []);
        }
    }

    /// <summary>
    /// Runs the calls in order; the first failure ends the step with it and the rest as the commands to run by hand.
    /// <paramref name="note"/> closes a successful step.
    /// </summary>
    protected HarnessStep Calls(string exe, List<string> lines, IReadOnlyList<string[]> calls, string note)
    {
        for (var i = 0; i < calls.Count; i++)
        {
            var (ok, text) = Call(exe, calls[i], quiet: false, out _);
            lines.Add(Command(calls[i]) + (text.Length > 0 ? ": " + text : string.Empty));
            if (!ok)
            {
                return HarnessStep.Failed(lines, [.. calls.Skip(i).Select(Command)]);
            }
        }

        lines.Add(note);
        return new HarnessStep(true, true, lines, []);
    }

    /// <summary>A call as the user would type it.</summary>
    protected string Command(IReadOnlyList<string> args) => Program + " " + string.Join(' ', args.Select(Quote));

    /// <summary>Runs the CLI: ok and the output (with <paramref name="quiet"/> only stderr).</summary>
    protected (bool Ok, string Text) Call(string exe, IReadOnlyList<string> args, bool quiet, out string stdout, int timeout = Timeout)
    {
        stdout = string.Empty;
        try
        {
            var r = env.Run([exe, .. args], null, timeout, null);
            stdout = r.Stdout;
            var text = (quiet ? r.Stderr : r.Stdout + "\n" + r.Stderr).Trim();
            return (r.ExitCode == 0, r.ExitCode == 0 ? text : $"exit {r.ExitCode}" + (text.Length > 0 ? ": " + text : string.Empty));
        }
        catch (Exception e) when (e is IOException or RunTimeoutException or System.ComponentModel.Win32Exception
            or InvalidOperationException or UnauthorizedAccessException)
        {
            return (false, e.Message);
        }
    }

    private static string Quote(string s) => s.Length > 0 && !s.Any(c => char.IsWhiteSpace(c) || c is '"' or '\'') ? s : "\"" + s + "\"";
}

/// <summary>
/// Codex: the staged folder is a local marketplace <c>aiflow-local</c> with the plugin in <c>aiflow/</c>;
/// <c>codex plugin marketplace add</c> registers it and <c>codex plugin add aiflow@aiflow-local</c> installs the plugin.
/// An update writes the new version and installs it again the same way (<c>marketplace upgrade</c> serves Git
/// marketplaces only). The installed version comes from <c>codex plugin list --json</c>.
/// </summary>
public sealed class CodexHarness(HarnessEnv env) : StagedHarness(env)
{
    private const string Marketplace = "aiflow-local";

    public override string Name => CliCatalog.Codex;

    public override HarnessStep InstallPlugin() => Install();

    public override HarnessStep UpdatePlugin() => Install();

    public override PluginEntry? InstalledPlugin()
    {
        if (Exe() is not { } exe)
        {
            return null;
        }

        // Codex is found: the row is always there. A list that fails (an older Codex without `plugin list`, a
        // timeout) or has another shape reads as "not installed", so «Установить» stays reachable.
        var missing = new PluginEntry(false, null, Env.AppVersion);
        var (ok, _) = Call(exe, ["plugin", "list", "--json"], quiet: true, out var stdout, ListTimeout);
        if (!ok)
        {
            return missing;
        }

        try
        {
            if (JsonNode.Parse(stdout) is not JsonObject { } list || list["installed"] is not JsonArray items)
            {
                return missing;
            }

            var entry = items.OfType<JsonObject>().FirstOrDefault(o =>
                JsonRead.AsString(o["name"]) == Plugin && JsonRead.AsString(o["marketplaceName"]) == Marketplace);
            return entry is null ? missing : new PluginEntry(true, JsonRead.AsString(entry["version"]), Env.AppVersion);
        }
        catch (JsonException)
        {
            return missing;
        }
    }

    private HarnessStep Install()
    {
        string[][] calls = [["plugin", "marketplace", "add", StagedRoot], ["plugin", "add", $"{Plugin}@{Marketplace}", "--json"]];
        var lines = new List<string>();
        if (Stage(lines) is { } failed)
        {
            return failed;
        }

        if (Exe() is not { } exe)
        {
            return NotFound([.. calls.Select(Command)]);
        }

        return Calls(exe, lines, calls, L(
            "Откройте новую сессию Codex. Хуки плагина Codex запускает после того, как вы им доверитесь в Codex.",
            "Open a new Codex session. Codex runs the plugin hooks after you trust them in Codex."));
    }
}

/// <summary>
/// An extension of Gemini CLI or Qwen Code: <c>extensions install &lt;staged folder&gt;</c> copies it into
/// <c>~/.&lt;cli&gt;/extensions/aiflow</c>, <c>extensions update aiflow</c> copies the staged folder again. The installed
/// version is the stamp of that copy.
/// </summary>
public abstract class ExtensionHarness(HarnessEnv env) : StagedHarness(env)
{
    /// <summary>The folder of the CLI in the user home: <c>.gemini</c>, <c>.qwen</c>.</summary>
    protected abstract string HomeFolder { get; }

    /// <summary>The arguments that accept the install without a question; empty: the CLI has none.</summary>
    protected abstract IReadOnlyList<string> Consent { get; }

    /// <summary>The installed copy of the extension.</summary>
    public string InstalledFolder => Path.Combine(Env.UserHome, HomeFolder, "extensions", Plugin);

    public override HarnessStep InstallPlugin() => Install();

    public override HarnessStep UpdatePlugin() => Install();

    public override PluginEntry? InstalledPlugin()
    {
        if (Exe() is null)
        {
            return null;
        }

        var manifest = Path.Combine(InstalledFolder, PluginStage.Manifest(Name)!);
        if (!File.Exists(manifest))
        {
            return new PluginEntry(false, null, Env.AppVersion);
        }

        return new PluginEntry(true, PluginStage.Version(InstalledFolder) ?? ManifestVersion(manifest), Env.AppVersion);
    }

    // installed: the copy is updated from the staged folder; else installed from it
    private HarnessStep Install()
    {
        var lines = new List<string>();
        if (Stage(lines) is { } failed)
        {
            return failed;
        }

        var installed = File.Exists(Path.Combine(InstalledFolder, PluginStage.Manifest(Name)!));
        string[] call = installed ? ["extensions", "update", Plugin] : ["extensions", "install", StagedPlugin, .. Consent];
        if (Exe() is not { } exe)
        {
            return NotFound([Command(call)]);
        }

        return Calls(exe, lines, [call], L($"Откройте новую сессию {Title}: расширение подключается при запуске.",
            $"Open a new {Title} session: extensions load at start."));
    }

    private static string? ManifestVersion(string path)
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(path)) is JsonObject o ? JsonRead.AsString(o["version"]) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// Gemini CLI: an extension; <c>--consent</c> accepts the install without a question. Gemini CLI is no longer in the
/// catalogue (no tools row, no roles), so the harness finds the program itself, for the users who still run it.
/// </summary>
public sealed class GeminiHarness(HarnessEnv env) : ExtensionHarness(env)
{
    public override string Name => "gemini";

    public override string Title => "Gemini CLI";

    protected override string? Exe() => Env.Which("gemini");

    protected override string HomeFolder => ".gemini";

    protected override IReadOnlyList<string> Consent => ["--consent"];
}

/// <summary>Qwen Code: an extension in the format of Gemini CLI; its install has no documented consent flag.</summary>
public sealed class QwenHarness(HarnessEnv env) : ExtensionHarness(env)
{
    public override string Name => "qwen";

    protected override string HomeFolder => ".qwen";

    protected override IReadOnlyList<string> Consent => [];
}
