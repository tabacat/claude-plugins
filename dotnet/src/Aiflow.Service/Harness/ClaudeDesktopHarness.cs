using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;
using static Aiflow.Core.Lang;

namespace Aiflow.Service.Harness;

/// <summary>
/// The Claude app (Claude Desktop): no aiflow plugin; the MCP entry goes into <c>mcpServers.aiflow</c> of every
/// <c>claude_desktop_config.json</c> found. Windows has two places: <c>%APPDATA%\Claude</c> (the regular installer) and
/// the virtualized copy of the Microsoft Store (MSIX) install under <c>%LOCALAPPDATA%\Packages\&lt;package&gt;</c>,
/// which the app reads first; the package folder is found by listing, its family name is not documented.
/// </summary>
public sealed class ClaudeDesktopHarness(HarnessEnv env) : IHarness
{
    private const string FileName = "claude_desktop_config.json";

    private static readonly string[] PackagePrefixes = ["Claude", "AnthropicPBC.Claude", "Anthropic.Claude"];

    private static readonly JsonSerializerOptions Write = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string Name => "claude-desktop";

    public string Title => "Claude Desktop";

    public bool SupportsPluginUpdate => false;

    public bool IsInstalled() => Candidates().Any(File.Exists);

    public HarnessStep UpdatePlugin() => HarnessStep.Failed(
        [L($"у харнесса '{Name}' нет операции «{Harnesses.PluginUpdate}»", $"harness '{Name}' has no operation \"{Harnesses.PluginUpdate}\"")], []);

    public HarnessStep InstallMcp()
    {
        var files = Candidates().Where(File.Exists).ToList();
        if (files.Count == 0)
        {
            var searched = Searched();
            return HarnessStep.Failed(
                [L($"{FileName} не найден; искал:", $"{FileName} is not found; searched:"), .. searched.Select(p => "  " + p)],
                [L("откройте приложение Claude: Settings → Developer → Edit Config, затем повторите команду",
                    "open the Claude app: Settings → Developer → Edit Config, then run the command again")]);
        }

        JsonObject entry;
        try
        {
            entry = env.McpEntry();
        }
        catch (AiflowError e)
        {
            return HarnessStep.Failed([e.Message], []);
        }

        var lines = new List<string>();
        var ok = true;
        var changed = false;
        foreach (var file in files)
        {
            var (fileOk, fileChanged, line) = Put(file, entry);
            ok &= fileOk;
            changed |= fileChanged;
            lines.Add(line);
        }

        if (changed)
        {
            lines.Add(L("Перезапустите приложение Claude: работающее приложение перезаписывает файл своими настройками.",
                "Restart the Claude app: a running app overwrites the file with its own settings."));
        }

        return ok ? new HarnessStep(true, changed, lines, []) : HarnessStep.Failed(lines, ["aiflow mcp --config"]);
    }

    /// <summary>The config files the app may read, existing or not; Windows lists the package folders that exist.</summary>
    public List<string> Candidates()
    {
        var output = new List<string>();
        switch (env.Platform)
        {
            case "windows":
                if (Folder("APPDATA") is { } appData)
                {
                    output.Add(Path.Combine(appData, "Claude", FileName));
                }

                if (Folder("LOCALAPPDATA") is { } local && Directory.Exists(Path.Combine(local, "Packages")))
                {
                    try
                    {
                        output.AddRange(Directory.EnumerateDirectories(Path.Combine(local, "Packages"))
                            .Where(d => PackagePrefixes.Any(p => Path.GetFileName(d).StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                            .Order(StringComparer.OrdinalIgnoreCase)
                            .Select(d => Path.Combine(d, "LocalCache", "Roaming", "Claude", FileName)));
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        // the packages cannot be listed: the regular place only
                    }
                }

                break;
            case "macos":
                output.Add(Path.Combine(env.UserHome, "Library", "Application Support", "Claude", FileName));
                break;
            default:
                output.Add(Path.Combine(env.UserHome, ".config", "Claude", FileName));
                break;
        }

        return output;
    }

    /// <summary>The places named in the error when no file is found: the candidates and the pattern of the MSIX ones.</summary>
    private List<string> Searched()
    {
        var output = Candidates();
        if (env.Platform == "windows")
        {
            var local = Folder("LOCALAPPDATA") ?? "%LOCALAPPDATA%";
            output.Add(Path.Combine(local, "Packages", "<Claude*|AnthropicPBC.Claude*|Anthropic.Claude*>", "LocalCache", "Roaming", "Claude", FileName));
            if (Folder("APPDATA") is null)
            {
                output.Insert(0, Path.Combine("%APPDATA%", "Claude", FileName));
            }
        }

        return output;
    }

    private string? Folder(string name) => env.Variable(name) is { Length: > 0 } value ? value : null;

    /// <summary>Sets <c>mcpServers.aiflow</c> in one file; the file is written only when the value differs.</summary>
    private static (bool Ok, bool Changed, string Line) Put(string file, JsonObject entry)
    {
        string text;
        JsonNode? root;
        try
        {
            text = File.ReadAllText(file, Encoding.UTF8);
            root = JsonNode.Parse(text);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return (false, false, $"{file}: {L("не прочитан, не изменён", "not read, left untouched")}: {e.Message}");
        }

        if (root is not JsonObject config)
        {
            return (false, false, $"{file}: {L("не объект JSON, не изменён", "not a JSON object, left untouched")}");
        }

        if (config["mcpServers"] is null)
        {
            config["mcpServers"] = new JsonObject();
        }

        if (config["mcpServers"] is not JsonObject servers)
        {
            return (false, false, $"{file}: {L("mcpServers не объект, файл не изменён", "mcpServers is not an object, left untouched")}");
        }

        if (JsonNode.DeepEquals(servers["aiflow"], entry))
        {
            return (true, false, $"{file}: {L("mcpServers.aiflow уже такой", "mcpServers.aiflow is already set")}");
        }

        var replaced = servers["aiflow"] is not null;
        servers["aiflow"] = entry.DeepClone();
        var output = config.ToJsonString(Write).ReplaceLineEndings("\n");
        if (text.EndsWith('\n'))
        {
            output += "\n";
        }

        try
        {
            File.WriteAllText(file, output, new UTF8Encoding(false));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (false, false, $"{file}: {L("не записан", "not written")}: {e.Message}");
        }

        return (true, true, $"{file}: " + (replaced
            ? L("mcpServers.aiflow заменён", "mcpServers.aiflow replaced")
            : L("mcpServers.aiflow добавлен", "mcpServers.aiflow added")));
    }
}
