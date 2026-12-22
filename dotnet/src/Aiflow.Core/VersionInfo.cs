using System.Text.RegularExpressions;

namespace Aiflow.Core;

/// <summary>GitHub addresses and commit SHAs.</summary>
public static partial class VersionInfo
{
    /// <summary><c>owner/repo</c> of a github.com address (https or ssh); another host is null.</summary>
    public static string? GithubRepoOf(string? url)
    {
        var m = GithubRepoRegex().Match((url ?? string.Empty).Trim());
        return m.Success ? $"{m.Groups[1].Value}/{m.Groups[2].Value}" : null;
    }

    /// <summary>The text is a SHA: 7 to 40 lowercase hex digits and nothing else.</summary>
    public static bool IsSha(string s)
    {
        var m = ShaRegex().Match(s);
        return m.Success && m.Index == 0 && m.Length == s.Length;
    }

    /// <summary>A github.com address (https, ssh, git or <c>user@host:</c>); groups owner and repo.</summary>
    [GeneratedRegex(@"^(?:(?:https?|ssh|git)://(?:[^/@]+@)?|[\w.-]+@)?(?:www\.)?github\.com[:/]([\w.-]+)/([\w.-]+?)(?:\.git)?/?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    public static partial Regex GithubRepoRegex();

    /// <summary>A commit SHA, 7 to 40 hex digits (not anchored: see <see cref="IsSha"/>).</summary>
    [GeneratedRegex("[0-9a-f]{7,40}", RegexOptions.CultureInvariant)]
    public static partial Regex ShaRegex();
}
