using Aiflow.Core;

namespace Aiflow.Core.Tests;

/// <summary>The app version: <c>MAJOR.MINOR.PATCH</c> of a release, <c>0.0.0-dev</c> of a local build.</summary>
public sealed class BuildTests
{
    [Theory]
    [InlineData("1.0.57", "1.0.57")]
    [InlineData("1.0.57+abcdef1", "1.0.57")]
    [InlineData(" 0.0.0-dev+abcdef1 ", "0.0.0-dev")]
    [InlineData("", BuildInfo.DevVersion)]
    [InlineData(null, BuildInfo.DevVersion)]
    public void TheVersionDropsTheBuildMetadata(string? informational, string expected) =>
        Assert.Equal(expected, BuildInfo.Of(informational));

    [Theory]
    [InlineData("1.0.57", "1.0.57")]
    [InlineData("0.0.0-dev", "0.0.0")]
    [InlineData("1.2.3-rc.1", "1.2.3")]
    public void TheNumericPartIsForTheServiceThePanelAndTheNode(string version, string expected) =>
        Assert.Equal(expected, BuildInfo.Numeric(version));

    [Theory]
    [InlineData("0.0.0-dev", true)]
    [InlineData("0.0.0", true)]
    [InlineData("1.0.3-dev", true)]
    [InlineData("1.0.3", false)]
    [InlineData("2.3.0-1.gabc1234", false)]
    [InlineData("2.3.0-12.g1234567+meta", false)]
    public void ADevelopmentBuildHasTheDevPartOrTheZeroVersion(string version, bool dev) =>
        Assert.Equal(dev, BuildInfo.IsDevVersion(version));

    [Theory]
    [InlineData("2.3.0-12.gabc1234", true)]
    [InlineData("2.3.0", false)]
    [InlineData("1.0.3-dev", false)]
    [InlineData("0.0.0-dev", false)]
    public void AReleasedPreReleaseIsNotADevelopmentBuild(string version, bool prerelease) =>
        Assert.Equal(prerelease, BuildInfo.IsPrerelease(version));

    [Fact]
    public void ALocalBuildIsADevelopmentBuild()
    {
        // the tests run a local build: CI passes -p:Version only to the published app
        Assert.True(BuildInfo.IsDev);
        Assert.Equal(BuildInfo.DevVersion, BuildInfo.Current);
        Assert.Equal("0.0.0", BuildInfo.Version);
    }
}
