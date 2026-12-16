using System.Text.Json.Nodes;

namespace Aiflow.Service.Tests;

/// <summary>The release list of GitHub and the comparison with this app's version.</summary>
public sealed class AppUpdateTests
{
    [Fact]
    public void Latest_is_the_highest_published_app_release()
    {
        var releases = JsonNode.Parse("""
            [
              {"tag_name": "app-v1.0.9", "draft": false, "prerelease": false},
              {"tag_name": "app-v1.0.10", "draft": false, "prerelease": false},
              {"tag_name": "app-v1.0.11", "draft": true, "prerelease": false},
              {"tag_name": "app-v1.1.0", "draft": false, "prerelease": true},
              {"tag_name": "v2.0.0", "draft": false, "prerelease": false},
              {"tag_name": "build-abc", "draft": false, "prerelease": false},
              {"tag_name": "app-v1.2", "draft": false, "prerelease": false},
              {"tag_name": "app-v1.2.x", "draft": false, "prerelease": false}
            ]
            """);

        Assert.Equal("1.0.10", AppUpdate.Latest(releases));
    }

    [Fact]
    public void Latest_reads_bare_version_tags_next_to_the_old_app_v_ones()
    {
        var releases = JsonNode.Parse("""
            [
              {"tag_name": "app-v1.0.397", "draft": false, "prerelease": false},
              {"tag_name": "2.0.3", "draft": false, "prerelease": false},
              {"tag_name": "2.0.10", "draft": false, "prerelease": false},
              {"tag_name": "2.1.0", "draft": true, "prerelease": false},
              {"tag_name": "v3.0.0", "draft": false, "prerelease": false}
            ]
            """);

        Assert.Equal("2.0.10", AppUpdate.Latest(releases));
    }

    [Theory]
    [InlineData("2.0.0", "2.0.0")]
    [InlineData("10.1.5", "10.1.5")]
    [InlineData("1.0.397", "app-v1.0.397")]
    public void Release_tag_is_the_version_and_app_v_before_2(string version, string tag)
    {
        Assert.Equal(tag, AppUpdate.Tag(version));
        Assert.Equal($"https://github.com/{AppUpdate.Repo}/releases/tag/{tag}", AppUpdate.ReleaseUrl(version));
    }

    [Fact]
    public void No_app_release_is_null()
    {
        Assert.Null(AppUpdate.Latest(JsonNode.Parse("""[{"tag_name": "v1.0.0"}]""")));
        Assert.Null(AppUpdate.Latest(JsonNode.Parse("""{"message": "rate limited"}""")));
        Assert.Null(AppUpdate.Latest(null));
    }

    [Fact]
    public void Install_check_works_without_VelopackApp_Run()
    {
        // the service never calls VelopackApp.Build().Run(): the update manager must find the install by itself
        // (only Windows asks: Linux updates with install.sh)
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Assert.False(AppUpdate.IsInstalled());
    }

    [Theory]
    [InlineData("1.0.4", "1.0.10", true)]
    [InlineData("1.0.10", "1.0.10", false)]
    [InlineData("1.0.11", "1.0.10", false)]
    [InlineData("0.0.0-dev", "1.0.10", false)]
    [InlineData("1.0.4", null, false)]
    public void Compare_offers_only_a_newer_release_to_an_installed_app(string current, string? latest, bool update)
    {
        var check = AppUpdate.Compare(current, latest);

        Assert.Equal(update, (bool)check["update"]!);
        Assert.Equal(current, (string?)check["current"]);
        Assert.Equal(latest is null ? null : $"https://github.com/{AppUpdate.Repo}/releases/tag/{AppUpdate.Tag(latest)}", (string?)check["latest_url"]);
    }
}
