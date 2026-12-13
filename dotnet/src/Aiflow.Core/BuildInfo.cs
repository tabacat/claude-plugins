using System.Text.Json;

namespace Aiflow.Core;

/// <summary>
/// What to show a person as the version (<c>BUILD</c> of <c>aiflow_core.py</c>): the number from
/// <c>.claude-plugin/plugin.json</c> of the plugin root, or the commit SHA (the name of the install folder in the
/// plugin cache), or <c>dev</c>.
/// </summary>
public static class BuildInfo
{
    /// <summary>The plugin root given by the wrappers in <c>bin/</c>.</summary>
    public const string PluginRootVariable = "AIFLOW_PLUGIN_ROOT";

    public const string Dev = "dev";

    private static readonly Lazy<string> CurrentBuild = new(() =>
        Of(FindPluginRoot(Environment.GetEnvironmentVariable(PluginRootVariable), AppContext.BaseDirectory)));

    /// <summary><c>BUILD</c> of this executable. Reads only the plugin manifest: no aiflow home, no network.</summary>
    public static string Current => CurrentBuild.Value;

    /// <summary><c>BUILD</c> for a plugin root; no root is <c>dev</c>.</summary>
    public static string Of(string? root)
    {
        if (string.IsNullOrEmpty(root))
        {
            return Dev;
        }

        var version = ManifestVersion(root);
        if (version.Length > 0)
        {
            return version;
        }

        return InPluginCache(root) ? Path.GetFileName(Normalize(root)) : Dev;
    }

    /// <summary><c>version</c> of <c>&lt;root&gt;/.claude-plugin/plugin.json</c>, or empty (<c>_manifest_version</c>).</summary>
    public static string ManifestVersion(string root)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(ManifestPath(root)));
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("version", out var version))
            {
                return string.Empty;
            }

            return version.ValueKind switch
            {
                JsonValueKind.String => version.GetString()!,
                JsonValueKind.Number => version.GetRawText(),
                JsonValueKind.True => "True",
                _ => string.Empty,
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException
            or NotSupportedException)
        {
            return string.Empty;
        }
    }

    /// <summary>The folder is an install of a Claude Code plugin: <c>…/plugins/cache/&lt;marketplace&gt;/aiflow/&lt;version&gt;</c>.</summary>
    public static bool InPluginCache(string root)
    {
        var grandGrandParent = new DirectoryInfo(Normalize(root)).Parent?.Parent?.Parent;
        return grandGrandParent is not null && grandGrandParent.Name == "cache";
    }

    /// <summary>
    /// The plugin root: <paramref name="fromEnvironment"/> when set, else the nearest folder from
    /// <paramref name="start"/> up that holds <c>.claude-plugin/plugin.json</c>, else none.
    /// </summary>
    public static string? FindPluginRoot(string? fromEnvironment, string start)
    {
        if (!string.IsNullOrEmpty(fromEnvironment))
        {
            return fromEnvironment;
        }

        for (var dir = new DirectoryInfo(Normalize(start)); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(ManifestPath(dir.FullName)))
            {
                return dir.FullName;
            }
        }

        return null;
    }

    private static string ManifestPath(string root) => Path.Combine(root, ".claude-plugin", "plugin.json");

    private static string Normalize(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}
