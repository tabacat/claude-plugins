using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;

namespace Aiflow.Service.Harness;

/// <summary>
/// The aiflow plugin of an agent CLI other than Claude Code, written from the files built into the app: the shared
/// skills (<c>plugin/skills/</c>), the overlay of the CLI (<c>plugin/&lt;tool&gt;/</c>), the context file
/// <c>AIFLOW.md</c> and the stamp <c>aiflow-version</c> (the app version), in <c>&lt;home&gt;/plugins/&lt;tool&gt;/</c>.
/// The CLI installs the plugin from there. The folder is written again only when the stamp is not the app version.
/// </summary>
public static class PluginStage
{
    /// <summary>The stamp file: the app version that wrote the plugin.</summary>
    public const string Stamp = "aiflow-version";

    private static readonly JsonSerializerOptions Write = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The staged folder of <paramref name="tool"/>: <c>&lt;home&gt;/plugins/&lt;tool&gt;</c> (for Codex the marketplace around the plugin).</summary>
    public static string Root(string home, string tool) => Path.Combine(home, "plugins", tool);

    /// <summary>The folder of the plugin itself: <c>aiflow/</c> of the Codex marketplace, else <see cref="Root"/>.</summary>
    public static string PluginFolder(string home, string tool) =>
        tool == CliCatalog.Codex ? Path.Combine(Root(home, tool), "aiflow") : Root(home, tool);

    /// <summary>The version in the stamp of a plugin folder, or null when there is none.</summary>
    public static string? Version(string folder)
    {
        try
        {
            var path = Path.Combine(folder, Stamp);
            return File.Exists(path) && File.ReadAllText(path, Encoding.UTF8).Trim() is { Length: > 0 } v ? v : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Writes the plugin of <paramref name="tool"/> unless its stamp is <paramref name="version"/> already; returns the
    /// plugin folder and whether it was written. <paramref name="mcp"/> (the entry of <c>aiflow mcp --config</c>)
    /// replaces <c>mcpServers.aiflow</c> of the overlay, so the CLI starts the installed binary. The stamp is written
    /// last: a write that stopped half way is written again next time. IO errors go to the caller.
    /// </summary>
    public static (string Folder, bool Written) Stage(string home, string tool, string version, JsonObject? mcp)
    {
        var root = Root(home, tool);
        var plugin = PluginFolder(home, tool);
        if (Version(plugin) == version)
        {
            return (plugin, false);
        }

        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }

        foreach (var (name, relative) in AppFiles.PluginFiles("skills"))
        {
            Put(Path.Combine([plugin, "skills", .. relative.Split('/')]), AppFiles.Text(name));
        }

        foreach (var (name, relative) in AppFiles.PluginFiles(tool))
        {
            Put(Path.Combine([root, .. relative.Split('/')]), AppFiles.Text(name));
        }

        Put(Path.Combine(plugin, "AIFLOW.md"), AppFiles.Text(AppFiles.PluginContext));
        if (Manifest(tool) is { } manifest)
        {
            Edit(Path.Combine(plugin, manifest), json => json["version"] = version);
        }

        if (McpFile(tool) is { } mcpFile && mcp is not null)
        {
            Edit(Path.Combine(plugin, mcpFile), json =>
            {
                if (json["mcpServers"] is JsonObject servers)
                {
                    servers["aiflow"] = mcp.DeepClone();
                }
            });
        }

        Put(Path.Combine(plugin, Stamp), version + "\n");
        return (plugin, true);
    }

    /// <summary>The manifest of the plugin that carries its version, relative to the plugin folder; null: none.</summary>
    public static string? Manifest(string tool) => tool switch
    {
        CliCatalog.Codex => Path.Combine(".codex-plugin", "plugin.json"),
        "gemini" => "gemini-extension.json",
        "qwen" => "qwen-extension.json",
        _ => null,
    };

    // the file with mcpServers.aiflow, relative to the plugin folder
    private static string? McpFile(string tool) => tool == CliCatalog.Codex ? "mcp.json" : Manifest(tool);

    private static void Edit(string path, Action<JsonObject> change)
    {
        if (JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8)) is JsonObject json)
        {
            change(json);
            Put(path, json.ToJsonString(Write).ReplaceLineEndings("\n") + "\n");
        }
    }

    private static void Put(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, new UTF8Encoding(false));
    }
}
