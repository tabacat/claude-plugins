using System.Text.Json.Nodes;

namespace Aiflow.Core.Tests;

/// <summary>Where the install's commit is on GitHub (<c>test_version_update.py</c>: <c>VersionInfo</c>, <c>GithubUrl</c>).</summary>
public sealed class VersionInfoTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "aiflow-version-" + Guid.NewGuid().ToString("N"));

    public VersionInfoTests() => Directory.CreateDirectory(_tmp);

    private string Known => Path.Combine(_tmp, "known.json");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tmp, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void GithubSourceGivesTheCommitLink()
    {
        var root = Install();
        WriteKnown(new JsonObject { ["source"] = "github", ["repo"] = "acme/webshop" });
        var info = VersionInfo.Of(root, "abcdef123456", Known);
        Assert.Equal("https://github.com/acme/webshop/commit/abcdef123456", (string)info["commit_url"]!);
        Assert.Equal("acme-market", (string)info["marketplace"]!);
        Assert.Equal("acme/webshop", (string)info["repo"]!);
        Assert.Equal("", (string)info["reason"]!);
    }

    [Fact]
    public void GitSourceBySsh()
    {
        var root = Install();
        WriteKnown(new JsonObject { ["source"] = "git", ["url"] = "git@github.com:acme/webshop.git" });
        Assert.Equal("acme/webshop", (string)VersionInfo.Of(root, "abcdef123456", Known)["repo"]!);
    }

    [Fact]
    public void RepositoryRunHasNoLink()
    {
        var root = Path.Combine(_tmp, "repo", "plugins", "aiflow");
        Directory.CreateDirectory(root);
        var info = VersionInfo.Of(root, "dev", Known);
        Assert.Equal("dev", (string)info["build"]!);
        Assert.Null(info["commit_url"]);
        Assert.Null(info["repo"]);
        Assert.NotEqual("", (string)info["reason"]!);
    }

    [Fact]
    public void UnknownMarketplaceHasNoLink()
    {
        var root = Install();
        var cases = new Action[]
        {
            () => File.Delete(Known),
            () => File.WriteAllText(Known, "not json"),
            () => PyJson.Write(Known, new JsonObject { ["other"] = new JsonObject() }),
            () => WriteKnown(new JsonObject { ["source"] = "git", ["url"] = "https://example.org/x/y.git" }),
        };
        foreach (var write in cases)
        {
            write();
            var info = VersionInfo.Of(root, "abcdef123456", Known);
            Assert.Null(info["commit_url"]);
            Assert.NotEqual("", (string)info["reason"]!);
        }

        Assert.NotEqual("", (string)VersionInfo.Of(root, "1.2.3", Known)["reason"]!);
    }

    [Fact]
    public void GithubAddressesAreRecognized()
    {
        foreach (var url in new[]
                 {
                     "https://github.com/acme/webshop", "https://github.com/acme/webshop.git", "git@github.com:acme/webshop.git",
                     "ssh://git@github.com/acme/webshop",
                 })
        {
            Assert.Equal("acme/webshop", VersionInfo.GithubRepoOf(url));
        }

        foreach (var url in new[] { "https://notgithub.com/acme/webshop", "https://example.org/github.com/acme/webshop", "", null })
        {
            Assert.Null(VersionInfo.GithubRepoOf(url));
        }
    }

    [Fact]
    public void ShaIsAFullMatch()
    {
        Assert.True(VersionInfo.IsSha("abcdef1"));
        Assert.False(VersionInfo.IsSha("abcdef"));
        Assert.False(VersionInfo.IsSha("abcdef1-dirty"));
        Assert.False(VersionInfo.IsSha("ABCDEF1"));
    }

    [Fact]
    public void InstallRankIsTheNumberOrTheInstallTime()
    {
        var root = Install();
        var stamp = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var manifest = Path.Combine(root, ".claude-plugin", "plugin.json");
        PyJson.Write(manifest, new JsonObject { ["name"] = "aiflow" });
        File.SetLastWriteTimeUtc(manifest, stamp);
        Assert.Equal($"0.3.{new DateTimeOffset(stamp).ToUnixTimeSeconds()}", BuildInfo.InstallRank(root));

        PyJson.Write(manifest, new JsonObject { ["name"] = "aiflow", ["version"] = "0.2.7" });
        Assert.Equal("0.2.7", BuildInfo.InstallRank(root));

        var numbered = Path.Combine(_tmp, "plugins", "cache", "acme-market", "aiflow", "0.2.9");
        Directory.CreateDirectory(numbered);
        Assert.Equal("0.2.9", BuildInfo.InstallRank(numbered));

        var repo = Path.Combine(_tmp, "repo", "plugins", "aiflow");
        Directory.CreateDirectory(repo);
        Assert.Equal("0.0.0", BuildInfo.InstallRank(repo));
    }

    private string Install()
    {
        var root = Path.Combine(_tmp, "plugins", "cache", "acme-market", "aiflow", "abcdef123456");
        Directory.CreateDirectory(root);
        return root;
    }

    private void WriteKnown(JsonObject source) =>
        PyJson.Write(Known, new JsonObject { ["acme-market"] = new JsonObject { ["source"] = source } });
}
