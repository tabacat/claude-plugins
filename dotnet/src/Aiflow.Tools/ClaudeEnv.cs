using System.Text.RegularExpressions;

namespace Aiflow.Tools;

/// <summary>The environment of the <c>claude</c> calls.</summary>
public static partial class ClaudeEnv
{
    /// <summary>
    /// The settings of every queue session. Forks are off: a fork inherits the whole context of its parent and always runs
    /// on the parent's model.
    /// </summary>
    public const string SessionSettings = "{\"env\":{\"CLAUDE_CODE_FORK_SUBAGENT\":\"0\"}}";

    /// <summary>The variable of Claude Code with the lifetime of its prompt cache: <c>5m</c> or <c>1h</c>.</summary>
    public const string CacheTtlVariable = "CLAUDE_CODE_PROMPT_CACHE_TTL";

    /// <summary>
    /// Set beside <see cref="CacheTtlVariable"/>: aiflow gave the value to a session. A process that the session starts
    /// inherits both (<see cref="DropInheritedCacheTtl"/>).
    /// </summary>
    public const string CacheTtlMark = "AIFLOW_CACHE_TTL";

    /// <summary>
    /// Takes the cache lifetime of the session that started this <c>aiflow</c> out of its environment: the sessions and
    /// reviewers it starts, on any CLI, must not take it for their own. A value the user set has no mark and stays.
    /// </summary>
    public static void DropInheritedCacheTtl()
    {
        if (Environment.GetEnvironmentVariable(CacheTtlMark) is { Length: > 0 })
        {
            Environment.SetEnvironmentVariable(CacheTtlVariable, null);
            Environment.SetEnvironmentVariable(CacheTtlMark, null);
        }
    }

    /// <summary>The <c>bin</c> folder of an installed aiflow plugin.</summary>
    [GeneratedRegex(@"[\\/]plugins[\\/]cache[\\/][^\\/]+[\\/]aiflow[\\/][^\\/]+[\\/]bin[\\/]?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    public static partial Regex PluginBinRegex();

    /// <summary>
    /// PATH without repeats and empty parts; the order and spelling of the first one stay. Paths that differ only in
    /// case (Windows) or a trailing slash are the same.
    /// </summary>
    public static string DedupePath(string? path, string? sep = null)
    {
        sep ??= Path.PathSeparator.ToString();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var output = new List<string>();
        foreach (var x in (path ?? string.Empty).Split(sep))
        {
            if (x.Trim().Length == 0)
            {
                continue;
            }

            var key = NormCase(x.Trim().TrimEnd('\\', '/'));
            if (key.Length == 0)
            {
                key = x;
            }

            if (seen.Add(key))
            {
                output.Add(x);
            }
        }

        return string.Join(sep, output);
    }

    /// <summary>
    /// The environment for <c>claude</c>: PATH without the <c>bin</c> folders of the aiflow plugin and without
    /// repeats. Claude adds the <c>bin</c> of the current plugin version itself; an inherited old one would make
    /// <c>aiflow</c> in new sessions the old version.
    /// </summary>
    public static Dictionary<string, string> Env(IReadOnlyDictionary<string, string>? environ = null)
    {
        var env = environ is null
            ? Core.GhAccount.CurrentEnvironment()
            : new Dictionary<string, string>(environ, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var key = env.Keys.FirstOrDefault(k => k.ToUpperInvariant() == "PATH") ?? "PATH";
        var sep = Path.PathSeparator.ToString();
        var parts = env.GetValueOrDefault(key, string.Empty).Split(sep);
        env[key] = DedupePath(string.Join(sep, parts.Where(x => !PluginBinRegex().IsMatch(x))));
        return env;
    }

    /// <summary>Lower case and backslashes on Windows, the path as it is elsewhere.</summary>
    public static string NormCase(string path) =>
        OperatingSystem.IsWindows() ? path.Replace('/', '\\').ToLowerInvariant() : path;
}
