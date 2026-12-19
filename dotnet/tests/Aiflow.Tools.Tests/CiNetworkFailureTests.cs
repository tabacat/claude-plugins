namespace Aiflow.Tools.Tests;

public sealed class CiNetworkFailureTests
{
    [Fact]
    public void IncidentLineIsANetworkError()
    {
        Assert.True(CiNetworkFailure.IsNetworkLine(
            "fatal: unable to access 'https://github.com/o/r/': Failed to connect to github.com port 443 after 133 ms"));
        Assert.True(CiNetworkFailure.IsNetworkLine("curl: (6) Could not resolve host: github.com"));
        Assert.True(CiNetworkFailure.IsNetworkLine("npm ERR! code ECONNRESET"));
    }

    [Fact]
    public void CompilerAndTestFailuresAreNot()
    {
        Assert.False(CiNetworkFailure.IsNetworkLine("error CS1002: ; expected"));
        Assert.False(CiNetworkFailure.IsNetworkLine("Failed Tests.Login_is_limited [12 ms]"));
    }

    [Fact]
    public void LinesAreTakenPerJobWithoutTheTimeStamp()
    {
        var log = "a\tCheckout\t2026-12-18T10:00:00.1Z Connection timed out\nb\tRun\t2026-12-18T10:00:00.1Z error CS1002\n";
        var lines = CiNetworkFailure.Lines(log);
        Assert.Equal("Connection timed out", lines["a"]);
        Assert.False(lines.ContainsKey("b"));
    }
}
