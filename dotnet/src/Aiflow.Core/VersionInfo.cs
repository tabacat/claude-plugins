using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Aiflow.Core;

/// <summary>
/// Which install runs and where its commit is on GitHub (<c>version_info</c>, <c>marketplace_repo</c>,
/// <c>github_repo_of</c>, <c>known_marketplaces_file</c>, <c>GITHUB_REPO_RE</c>, <c>SHA_RE</c> of <c>aiflow_core.py</c>).
/// </summary>
public static partial class VersionInfo
{
    /// <summary><c>known_marketplaces_file</c>: the marketplaces Claude Code knows, <c>~/.claude/plugins/known_marketplaces.json</c>.</summary>
    public static string KnownMarketplacesFile() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude", "plugins",
            "known_marketplaces.json");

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

    /// <summary>
    /// <c>marketplace_repo</c>: <c>owner/repo</c> of the marketplace on GitHub by Claude Code's
    /// <c>known_marketplaces.json</c>; null when it cannot be told (no file, no entry, a source not on GitHub). A
    /// <c>directory</c> source asks git for the <c>origin</c> of the folder.
    /// </summary>
    public static string? MarketplaceRepo(string name, string? known = null)
    {
        var data = PyJson.Read(known ?? KnownMarketplacesFile());
        if ((data as JsonObject)?[name] is not JsonObject entry || Py.Or(entry, null)?["source"] is not JsonObject src)
        {
            return null;
        }

        var kind = Py.AsString(src["source"]);
        if (kind == "github" && Py.AsString(src["repo"]) is { } repo)
        {
            return GithubRepoOf("github.com/" + repo);
        }

        if (kind == "git" && Py.AsString(src["url"]) is { } url)
        {
            return GithubRepoOf(url);
        }

        if (kind == "directory" && Py.AsString(src["path"]) is { } path && Directory.Exists(path))
        {
            ProcessResult p;
            try
            {
                p = ProcessRunner.Run(["git", "-C", path, "remote", "get-url", "origin"], timeoutSeconds: 20);
            }
            catch (AiflowError)
            {
                return null;
            }

            return p.ExitCode == 0 ? GithubRepoOf(p.Stdout) : null;
        }

        return null;
    }

    /// <summary>
    /// <c>version_info</c>: <c>{build, marketplace, repo, commit_url, reason}</c>. <c>reason</c> says why an update
    /// cannot be checked (empty when it can). A run from a repository and an install by number have no link.
    /// <paramref name="root"/> defaults to the plugin root of this executable, <paramref name="build"/> to
    /// <see cref="BuildInfo.Current"/>.
    /// </summary>
    public static JsonObject Of(string? root = null, string? build = null, string? known = null)
    {
        root ??= BuildInfo.FindPluginRoot(Environment.GetEnvironmentVariable(BuildInfo.PluginRootVariable),
            AppContext.BaseDirectory);
        build ??= BuildInfo.Current;
        var output = new JsonObject
        {
            ["build"] = build,
            ["marketplace"] = null,
            ["repo"] = null,
            ["commit_url"] = null,
            ["reason"] = string.Empty,
        };
        if (root is null || !BuildInfo.InPluginCache(root))
        {
            output["reason"] = Lang.L("запуск из репозитория, не из установленного плагина",
                "running from a repository, not an installed plugin");
            return output;
        }

        var marketplace = new DirectoryInfo(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))).Parent!.Parent!.Name;
        output["marketplace"] = marketplace;
        if (!IsSha(build))
        {
            output["reason"] = Lang.L("версия установки — не коммит", "the install version is not a commit");
            return output;
        }

        var repo = MarketplaceRepo(marketplace, known);
        if (repo is null)
        {
            output["reason"] = Lang.L("репозиторий маркетплейса на GitHub не определён",
                "the marketplace's GitHub repository is unknown");
            return output;
        }

        output["repo"] = repo;
        output["commit_url"] = $"https://github.com/{repo}/commit/{build}";
        return output;
    }

    /// <summary><c>GITHUB_REPO_RE</c>: a github.com address (https, ssh, git or <c>user@host:</c>); groups owner and repo.</summary>
    [GeneratedRegex(@"^(?:(?:https?|ssh|git)://(?:[^/@]+@)?|[\w.-]+@)?(?:www\.)?github\.com[:/]([\w.-]+)/([\w.-]+?)(?:\.git)?/?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    public static partial Regex GithubRepoRegex();

    /// <summary><c>SHA_RE</c>: a commit SHA, 7 to 40 hex digits (not anchored, as in Python: see <see cref="IsSha"/>).</summary>
    [GeneratedRegex("[0-9a-f]{7,40}", RegexOptions.CultureInvariant)]
    public static partial Regex ShaRegex();
}
