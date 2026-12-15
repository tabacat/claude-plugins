using Aiflow.Commands;
using Aiflow.Core;

namespace Aiflow.Tests;

/// <summary><c>aiflow doctor --hook --min-version</c>: the plugin asks for an app version.</summary>
public sealed class DoctorMinVersionTests : CliCase
{
    [Theory]
    [InlineData("1.0.5", "1.0.4", "1.0.5")]
    [InlineData("1.1.0", "1.0.40", "1.1.0")]
    [InlineData("1.0.4", "1.0.4", null)]
    [InlineData("1.0.3", "1.0.4", null)]
    [InlineData("1.0.5", "0.0.0-dev", null)]
    [InlineData("1.0.5", "0.0.0", null)]
    [InlineData("", "1.0.4", null)]
    [InlineData(null, "1.0.4", null)]
    public void Older_app_names_the_needed_version_and_a_dev_build_never_is(string? needed, string own, string? older)
    {
        Assert.Equal(older, DoctorCommand.OlderThan(needed, own));
    }

    [Fact]
    public void Hook_of_this_build_is_silent_outside_a_repository()
    {
        // the tests run a development build: it never asks for an update, whatever the plugin needs
        RepoRoot = () => throw new AiflowError("not a git repository");

        Assert.Equal((0, string.Empty, string.Empty), Run("doctor", "--hook", "--min-version", "99.0.0"));
    }
}
