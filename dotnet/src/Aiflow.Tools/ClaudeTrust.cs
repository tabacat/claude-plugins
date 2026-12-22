using System.Text.Json.Nodes;

namespace Aiflow.Tools;

/// <summary>
/// The trust of Claude Code for a folder. Only an interactive <c>claude</c> shows the trust prompt; a session in a holder
/// would run without the permission rules of the project, so aiflow refuses to start one in a folder that is not trusted.
/// It reads the answer from the config of Claude Code and never writes it: trusting a folder is the decision of the user.
/// </summary>
public static class ClaudeTrust
{
    private const string Refusal = "workspace not trusted";

    /// <summary>The folder of the profile config instead of the user profile; for tests, so they never read the real one.</summary>
    public static string? ProfileDirectory { get; set; }

    /// <summary>The refusal to start a session of Claude Code for <paramref name="folder"/>.</summary>
    public static string Refused(string folder) => Refusal + ": " + Core.Lang.L($"откройте claude в {folder} и примите доверие",
        $"open claude in {folder} and accept the trust prompt");

    /// <summary>Whether the output of a refused launch says that the folder is not trusted.</summary>
    public static bool NotTrusted(string? output) =>
        output is not null && output.Contains(Refusal, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether the user accepted the trust prompt for exactly <paramref name="folder"/> (a trusted parent does not
    /// count) in the config of Claude Code: <c>$CLAUDE_CONFIG_DIR/.claude.json</c> and the one of the user profile.
    /// </summary>
    public static bool Accepted(string folder) => Accepted(folder, ConfigFiles());

    /// <summary>The same, in the given config files (a missing or malformed file counts as not trusted).</summary>
    public static bool Accepted(string folder, IEnumerable<string> files)
    {
        var want = Key(folder);
        foreach (var file in files)
        {
            if (Read(file) is not JsonObject projects)
            {
                continue;
            }

            foreach (var (key, value) in projects)
            {
                if (Key(key) == want && value is JsonObject p && p["hasTrustDialogAccepted"] is JsonValue v
                    && v.TryGetValue<bool>(out var accepted) && accepted)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static List<string> ConfigFiles()
    {
        var files = new List<string>();
        if (Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } dir)
        {
            files.Add(Path.Combine(dir, ".claude.json"));
        }

        files.Add(Path.Combine(ProfileDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude.json"));
        return files;
    }

    private static JsonObject? Read(string file)
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(file)) is JsonObject root ? root["projects"] as JsonObject : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    // separators as /, no trailing /, the case ignored on Windows
    private static string Key(string path)
    {
        var key = path.Replace('\\', '/').TrimEnd('/');
        return OperatingSystem.IsWindows() ? key.ToLowerInvariant() : key;
    }
}
