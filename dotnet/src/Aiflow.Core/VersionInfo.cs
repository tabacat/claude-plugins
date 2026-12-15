using System.Text.RegularExpressions;

namespace Aiflow.Core;

/// <summary>GitHub addresses and commit SHAs (<c>github_repo_of</c>, <c>GITHUB_REPO_RE</c>, <c>SHA_RE</c> of <c>aiflow_core.py</c>).</summary>
public static partial class VersionInfo
{
    /// <summary><c>github_repo_of</c>: <c>owner/repo</c> of a github.com address (https or ssh); another host is null.</summary>
    public static string? GithubRepoOf(string? url)
    {
        var m = GithubRepoRegex().Match((url ?? string.Empty).Trim());
        return m.Success ? $"{m.Groups[1].Value}/{m.Groups[2].Value}" : null;
    }

    /// <summary><c>SHA_RE.fullmatch(s)</c>: 7 to 40 lowercase hex digits and nothing else.</summary>
    public static bool IsSha(string s)
    {
        var m = ShaRegex().Match(s);
        return m.Success && m.Index == 0 && m.Length == s.Length;
    }

    /// <summary><c>GITHUB_REPO_RE</c>: a github.com address (https, ssh, git or <c>user@host:</c>); groups owner and repo.</summary>
    [GeneratedRegex(@"^(?:(?:https?|ssh|git)://(?:[^/@]+@)?|[\w.-]+@)?(?:www\.)?github\.com[:/]([\w.-]+)/([\w.-]+?)(?:\.git)?/?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    public static partial Regex GithubRepoRegex();

    /// <summary><c>SHA_RE</c>: a commit SHA, 7 to 40 hex digits (not anchored, as in Python: see <see cref="IsSha"/>).</summary>
    [GeneratedRegex("[0-9a-f]{7,40}", RegexOptions.CultureInvariant)]
    public static partial Regex ShaRegex();
}
