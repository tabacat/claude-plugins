using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;
using static Aiflow.Core.Lang;

namespace Aiflow.Service.Harness;

/// <summary>
/// opencode: no plugin package (its hooks need a JS plugin), so the global config points at the staged folder:
/// <c>mcp.aiflow</c> (a local server), the staged skills in <c>skills.paths</c> and the agent <c>aiflow</c> with
/// <c>AIFLOW.md</c> as its prompt. The config is <c>OPENCODE_CONFIG</c>, else <c>~/.config/opencode/opencode.json</c>
/// (<c>.jsonc</c> when only that exists). A file with comments or not JSON is not edited. An update writes the new
/// version into the same folder; the config already points there.
/// </summary>
public sealed class OpenCodeHarness(HarnessEnv env) : StagedHarness(env)
{
    private static readonly JsonSerializerOptions Write = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly JsonDocumentOptions Lenient = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public override string Name => CliCatalog.Opencode;

    public override bool SupportsMcpInstall => true;

    /// <summary>The global config file of opencode, existing or not.</summary>
    public string ConfigFile()
    {
        if (Env.Variable("OPENCODE_CONFIG") is { Length: > 0 } chosen)
        {
            return chosen;
        }

        var folder = Path.Combine(Env.UserHome, ".config", "opencode");
        var json = Path.Combine(folder, "opencode.json");
        var jsonc = Path.Combine(folder, "opencode.jsonc");
        return !File.Exists(json) && File.Exists(jsonc) ? jsonc : json;
    }

    public override HarnessStep InstallPlugin() => Install();

    public override HarnessStep UpdatePlugin() => Install();

    public override HarnessStep InstallMcp()
    {
        if (Exe() is null)
        {
            return NotFound([Manual("mcp.aiflow", McpServer())]);
        }

        return Merge([], [("mcp", Plugin, McpServer())], null,
            L("Перезапустите opencode, чтобы он увидел MCP.", "Restart opencode so that it sees the MCP."));
    }

    public override PluginEntry? InstalledPlugin()
    {
        if (Exe() is null)
        {
            return null;
        }

        var installed = Read(ConfigFile()) is { } config && SkillPaths(config["skills"]).Contains(SkillsPath)
            && PluginStage.Version(StagedPlugin) is not null;
        return installed
            ? new PluginEntry(true, PluginStage.Version(StagedPlugin), Env.AppVersion)
            : new PluginEntry(false, null, Env.AppVersion);
    }

    protected override string? Exe() => Env.OpencodeExe();

    // the staged skills folder as opencode reads it: forward slashes on every OS
    private string SkillsPath => Slashes(Path.Combine(StagedPlugin, "skills"));

    private HarnessStep Install()
    {
        var lines = new List<string>();
        if (Stage(lines) is { } failed)
        {
            return failed;
        }

        var agent = Agent();
        if (Exe() is null)
        {
            return NotFound([Manual("mcp.aiflow", McpServer()), Manual("skills.paths", new JsonArray(SkillsPath)), Manual("agent.aiflow", agent)]);
        }

        return Merge(lines, [("mcp", Plugin, McpServer()), ("agent", Plugin, agent)], SkillsPath,
            L("Откройте новую сессию opencode: агент aiflow, навыки и MCP подключаются при запуске.",
                "Open a new opencode session: the aiflow agent, the skills and the MCP load at start."));
    }

    /// <summary>The MCP server of aiflow in the format of opencode: the installed binary with <c>mcp</c>.</summary>
    private JsonObject McpServer()
    {
        var command = new JsonArray("aiflow", "mcp");
        try
        {
            var entry = Env.McpEntry();
            command = [JsonRead.Str(entry["command"]), .. entry["args"] is JsonArray a ? a.Select(x => (JsonNode?)JsonRead.Str(x)) : []];
        }
        catch (AiflowError)
        {
            // no installed binary (a development run): aiflow on PATH
        }

        return new JsonObject { ["type"] = "local", ["command"] = command };
    }

    /// <summary>The agent of the staged <c>agent.json</c>, its prompt pointing at the staged <c>AIFLOW.md</c>.</summary>
    private JsonObject Agent()
    {
        var agent = Read(Path.Combine(StagedRoot, "agent.json")) ?? [];
        agent["prompt"] = "{file:" + Slashes(Path.Combine(StagedPlugin, "AIFLOW.md")) + "}";
        return agent;
    }

    /// <summary>
    /// Sets <c>&lt;section&gt;.&lt;key&gt;</c> of every entry and adds <paramref name="skills"/> to <c>skills.paths</c> in the
    /// config; the file is written only when something changed. A file that is not plain JSON is left untouched.
    /// </summary>
    private HarnessStep Merge(List<string> lines, IReadOnlyList<(string Section, string Key, JsonObject Value)> entries, string? skills, string note)
    {
        var file = ConfigFile();
        var manual = entries.Select(e => Manual($"{e.Section}.{e.Key}", e.Value)).ToList();
        if (skills is not null)
        {
            manual.Add(Manual("skills.paths", new JsonArray(skills)));
        }

        var text = string.Empty;
        JsonObject config = [];
        if (File.Exists(file))
        {
            try
            {
                text = File.ReadAllText(file, Encoding.UTF8);
                config = JsonNode.Parse(text) as JsonObject ?? throw new JsonException(L("не объект JSON", "not a JSON object"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                lines.Add($"{file}: {L("не изменён (не JSON без комментариев)", "left untouched (not JSON without comments)")}: {e.Message}");
                return HarnessStep.Failed(lines, manual);
            }
        }

        var changed = false;
        foreach (var (section, key, value) in entries)
        {
            config[section] ??= new JsonObject();
            if (config[section] is not JsonObject part)
            {
                lines.Add($"{file}: {L($"{section} не объект, файл не изменён", $"{section} is not an object, left untouched")}");
                return HarnessStep.Failed(lines, manual);
            }

            if (!JsonNode.DeepEquals(part[key], value))
            {
                part[key] = value.DeepClone();
                changed = true;
            }
        }

        if (skills is not null && !SkillPaths(config["skills"]).Contains(skills))
        {
            switch (config["skills"])
            {
                case null:
                    config["skills"] = new JsonObject { ["paths"] = new JsonArray(skills) };
                    break;
                case JsonArray list:
                    list.Add(skills);
                    break;
                case JsonObject o when o["paths"] is null or JsonArray:
                    o["paths"] ??= new JsonArray();
                    o["paths"]!.AsArray().Add(skills);
                    break;
                default:
                    lines.Add($"{file}: {L("skills не список путей, файл не изменён", "skills is not a list of paths, left untouched")}");
                    return HarnessStep.Failed(lines, manual);
            }

            changed = true;
        }

        if (!changed)
        {
            lines.Add($"{file}: {L("уже настроен", "already set")}");
            lines.Add(note);
            return new HarnessStep(true, false, lines, []);
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            var output = config.ToJsonString(Write).ReplaceLineEndings("\n");
            File.WriteAllText(file, text.Length == 0 || text.EndsWith('\n') ? output + "\n" : output, new UTF8Encoding(false));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            lines.Add($"{file}: {L("не записан", "not written")}: {e.Message}");
            return HarnessStep.Failed(lines, manual);
        }

        lines.Add($"{file}: {L("записан", "written")} ({string.Join(", ", entries.Select(e => $"{e.Section}.{e.Key}").Concat(skills is null ? [] : ["skills.paths"]))})");
        lines.Add(note);
        return new HarnessStep(true, true, lines, []);
    }

    // the paths of `skills`: a list, or an object with `paths` (opencode writes the list into that form)
    private static List<string> SkillPaths(JsonNode? skills) => (skills switch
    {
        JsonArray list => list,
        JsonObject { } o when o["paths"] is JsonArray paths => paths,
        _ => [],
    }).Select(p => p is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).OfType<string>().ToList();

    private string Manual(string key, JsonNode value) =>
        $"{ConfigFile()}: \"{key}\" = {value.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping })}";

    // the config as opencode reads it (comments and trailing commas allowed), or null
    private static JsonObject? Read(string file)
    {
        try
        {
            return File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file, Encoding.UTF8), null, Lenient) as JsonObject : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static string Slashes(string path) => path.Replace('\\', '/');
}
