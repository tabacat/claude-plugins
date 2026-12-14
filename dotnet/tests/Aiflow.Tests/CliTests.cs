using Aiflow.Core;

namespace Aiflow.Tests;

/// <summary>The basics of <c>aiflow</c>: the version, the hub, the commands that are not ported, the usage errors.</summary>
public sealed class CliTests() : CliCase("en")
{
    [Fact]
    public void VersionPrintsTheBuild()
    {
        var (code, stdout, stderr) = Run("--version");
        Assert.Equal(0, code);
        Assert.Equal($"aiflow {BuildInfo.Current}\n", stdout);
        Assert.Equal(string.Empty, stderr);
        Assert.Empty(HubRuns);
    }

    [Fact]
    public void UpWithoutHubIsNotPorted()
    {
        var (code, stdout, stderr) = Run("up", "--foreground");
        Assert.Equal(1, code);
        Assert.Equal("\"aiflow up\" is not ported to .NET yet: run the Python version of aiflow\n", stderr);
        Assert.Equal(string.Empty, stdout);
        Assert.Empty(HubRuns);
    }

    [Fact]
    public void NotPortedSpeaksRussian()
    {
        SetLang("ru");
        var (code, _, stderr) = Run("up");
        Assert.Equal(1, code);
        Assert.Equal("«aiflow up» ещё не перенесена в .NET: запускайте Python-версию aiflow\n", stderr);
    }

    [Fact]
    public void OtherCommandsAreNotPorted()
    {
        var (code, _, stderr) = Run("init");
        Assert.Equal(1, code);
        Assert.Equal("\"aiflow init\" is not ported to .NET yet: run the Python version of aiflow\n", stderr);
    }

    [Fact]
    public void UpHubRunsTheHubWithTheRestOfTheArguments()
    {
        Assert.Equal(0, Run("up", "--foreground", "--hub", "--urls=http://127.0.0.1:5000").Code);
        Assert.Equal(["--urls=http://127.0.0.1:5000"], HubRuns[^1]);
        Assert.Equal(0, Run("up", "--hub").Code);
        Assert.Equal([], HubRuns[^1]);
    }

    [Fact]
    public void NoArgumentsIsAUsageError()
    {
        var (code, _, stderr) = Run();
        Assert.Equal(2, code);
        Assert.StartsWith("usage: aiflow", stderr);
        Assert.Contains("aiflow: error: the following arguments are required: cmd", stderr);
    }

    [Fact]
    public void ReviewWithoutPrIsAUsageError()
    {
        var (code, stdout, stderr) = Run("review");
        Assert.Equal(2, code);
        Assert.StartsWith("usage: aiflow review [-h] --pr PR", stderr);
        Assert.Contains("aiflow review: error: the following arguments are required: --pr", stderr);
        Assert.Equal(string.Empty, stdout);
    }
}
