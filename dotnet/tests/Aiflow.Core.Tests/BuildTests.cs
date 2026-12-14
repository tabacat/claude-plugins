using Aiflow.Core;

namespace Aiflow.Core.Tests;

/// <summary><c>BUILD</c> of <c>aiflow_core.py</c>: manifest version, install folder in the plugin cache, <c>dev</c>.</summary>
public sealed class BuildTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "aiflow-build-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_temp))
        {
            Directory.Delete(_temp, recursive: true);
        }
    }

    [Fact]
    public void ManifestVersionWins()
    {
        var root = Plugin(Path.Combine(_temp, "plugins", "cache", "market", "aiflow", "3f2a9c1"), "{\"version\": \"0.4.1\"}");
        Assert.Equal("0.4.1", BuildInfo.Of(root));
    }

    [Fact]
    public void InstallFolderInThePluginCacheWithoutVersion()
    {
        var root = Plugin(Path.Combine(_temp, "plugins", "cache", "market", "aiflow", "3f2a9c1"), "{\"name\": \"aiflow\"}");
        Assert.True(BuildInfo.InPluginCache(root));
        Assert.Equal("3f2a9c1", BuildInfo.Of(root));
        Assert.Equal("3f2a9c1", BuildInfo.Of(root + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void DevOutsideTheCache()
    {
        var root = Plugin(Path.Combine(_temp, "repo", "plugins", "aiflow"), "{\"name\": \"aiflow\"}");
        Assert.False(BuildInfo.InPluginCache(root));
        Assert.Equal("dev", BuildInfo.Of(root));
        Assert.Equal("dev", BuildInfo.Of(null));
    }

    [Fact]
    public void BrokenManifestIsNoVersion()
    {
        var root = Plugin(Path.Combine(_temp, "repo", "aiflow"), "{broken");
        Assert.Equal(string.Empty, BuildInfo.ManifestVersion(root));
        Assert.Equal(string.Empty, BuildInfo.ManifestVersion(Path.Combine(_temp, "missing")));
        Assert.Equal("dev", BuildInfo.Of(root));
    }

    [Fact]
    public void PluginRootFromTheEnvironmentOrTheNearestManifest()
    {
        var root = Plugin(Path.Combine(_temp, "plugin"), "{\"version\": \"1.0.0\"}");
        var deep = Directory.CreateDirectory(Path.Combine(root, "dotnet", "bin", "Release")).FullName;

        Assert.Equal("/given", BuildInfo.FindPluginRoot("/given", deep));
        Assert.Equal(Path.GetFullPath(root), BuildInfo.FindPluginRoot(null, deep));
        Assert.Equal(Path.GetFullPath(root), BuildInfo.FindPluginRoot(string.Empty, deep + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void NoManifestAboveIsNoRoot()
    {
        var plain = Directory.CreateDirectory(Path.Combine(_temp, "plain", "bin")).FullName;
        // The temp folder itself has no plugin manifest above it on a test machine.
        Assert.Null(BuildInfo.FindPluginRoot(null, plain));
    }

    private static string Plugin(string root, string manifest)
    {
        Directory.CreateDirectory(Path.Combine(root, ".claude-plugin"));
        File.WriteAllText(Path.Combine(root, ".claude-plugin", "plugin.json"), manifest);
        return root;
    }
}
