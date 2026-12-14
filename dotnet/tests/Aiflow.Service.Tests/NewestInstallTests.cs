using System.Text;

namespace Aiflow.Service.Tests;

/// <summary>
/// <c>newest_install</c> (<c>ServiceVersion</c> of <c>test_dispatcher.py</c>): the service is one and the newest, whoever
/// starts it.
/// </summary>
public sealed class NewestInstallTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "aiflow-svc-" + Guid.NewGuid().ToString("N"));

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
    public void NewestInstalledVersionIsFoundNextToThisOne()
    {
        var cache = Install("0.2.9", "0.2.18", "0.2.46", "0.10.1", "not-a-version");
        var (version, script) = ServiceClient.NewestInstall(Path.Combine(cache, "0.2.18"), "0.2.18");
        Assert.Equal("0.10.1", version); // by numbers, not by letters
        Assert.Equal(Script(cache, "0.10.1"), script);
    }

    [Fact]
    public void OwnVersionWinsWhenNothingNewerIsInstalled()
    {
        var cache = Install("0.2.18", "0.2.9");
        Assert.Equal(("0.2.18", Script(cache, "0.2.18")), ServiceClient.NewestInstall(Path.Combine(cache, "0.2.18"), "0.2.18"));
        // a run from a repository: no versions next to it
        var repo = Path.Combine(_tmp, "repo", "plugins", "aiflow");
        Directory.CreateDirectory(repo);
        Assert.Equal(("0.3.0", Path.Combine(repo, "scripts", "aiflow.py")), ServiceClient.NewestInstall(repo, "0.3.0"));
    }

    [Fact]
    public void InstallsNamedByCommitAreOrderedByInstallTime()
    {
        var cache = Path.Combine(_tmp, "plugins", "cache", "market", "aiflow");
        var old = ShaInstall(cache, "bbbbbbbbbbbb", 1_800_000_000);
        var fresh = ShaInstall(cache, "aaaaaaaaaaaa", 1_800_000_600);
        File.WriteAllText(Path.Combine(old, ".orphaned_at"), string.Empty); // the old install folder changes after it
        Assert.Equal("0.3.1800000600", Aiflow.Core.BuildInfo.InstallRank(fresh));
        var (version, script) = ServiceClient.NewestInstall(old, Aiflow.Core.BuildInfo.InstallRank(old));
        Assert.Equal(("0.3.1800000600", Path.Combine(fresh, "scripts", "aiflow.py")), (version, script));
    }

    [Fact]
    public void InstallByCommitIsNewerThanAnyNumberedOne()
    {
        // a 0.2.x service leaves a service without a number alone: "0.3.…" is newer than any of its installs
        var cache = Path.Combine(_tmp, "plugins", "cache", "market", "aiflow");
        Directory.CreateDirectory(Path.Combine(cache, "0.2.223", "scripts"));
        File.WriteAllText(Path.Combine(cache, "0.2.223", "scripts", "aiflow.py"), string.Empty);
        var fresh = ShaInstall(cache, "aaaaaaaaaaaa", 1_800_000_000);
        Assert.Equal(Path.Combine(fresh, "scripts", "aiflow.py"), ServiceClient.NewestInstall(Path.Combine(cache, "0.2.223"), "0.2.223").Script);
        Assert.True(ServiceClient.CompareVersions(Aiflow.Core.BuildInfo.InstallRank(fresh), "0.2.223") > 0);
    }

    [Theory]
    [InlineData("0.10.1", "0.2.46", 1)]
    [InlineData("1.2", "1.2.0", -1)]
    [InlineData("1.2.0", "1.2.0", 0)]
    [InlineData("x.1", "0", 0)]
    [InlineData("0.0.1", "x.1", 1)]
    public void VersionsCompareAsNumberTuples(string a, string b, int sign) =>
        Assert.Equal(sign, Math.Sign(ServiceClient.CompareVersions(a, b)));

    private static string Script(string cache, string version) => Path.Combine(cache, version, "scripts", "aiflow.py");

    private string Install(params string[] versions)
    {
        var cache = Path.Combine(_tmp, "cache", "aiflow");
        foreach (var v in versions)
        {
            Directory.CreateDirectory(Path.Combine(cache, v, "scripts"));
            File.WriteAllText(Script(cache, v), string.Empty);
        }

        return cache;
    }

    private static string ShaInstall(string cache, string name, long at)
    {
        var d = Path.Combine(cache, name);
        Directory.CreateDirectory(Path.Combine(d, "scripts"));
        File.WriteAllText(Path.Combine(d, "scripts", "aiflow.py"), string.Empty);
        Directory.CreateDirectory(Path.Combine(d, ".claude-plugin"));
        var manifest = Path.Combine(d, ".claude-plugin", "plugin.json");
        File.WriteAllText(manifest, "{\"name\": \"aiflow\"}", new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(manifest, DateTime.UnixEpoch.AddSeconds(at));
        return d;
    }
}
