namespace Aiflow.Core.Tests;

/// <summary>GitHub addresses and commit SHAs (<c>VersionInfo</c>).</summary>
public sealed class VersionInfoTests
{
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
}
