using Aiflow.Core;
using Aiflow.Service;

namespace Aiflow.Tests;

/// <summary><c>aiflow update [--check]</c>: what it says and when it installs.</summary>
public sealed class UpdateCommandTests : CliCase
{
    private int _applied;

    public UpdateCommandTests()
    {
        ApplyUpdate = _ =>
        {
            _applied++;
            return "installing";
        };
    }

    [Fact]
    public void Check_names_the_newer_release_and_installs_nothing()
    {
        CheckUpdate = () => AppUpdate.Compare("1.0.4", "1.0.9");

        var (code, stdout, stderr) = Run("update", "--check");

        Assert.Equal((0, string.Empty), (code, stderr));
        Assert.Equal($"aiflow 1.0.4 → 1.0.9: {AppUpdate.ReleaseUrl("1.0.9")}\n", stdout);
        Assert.Equal(0, _applied);
    }

    [Fact]
    public void Update_installs_a_newer_release()
    {
        CheckUpdate = () => AppUpdate.Compare("1.0.4", "1.0.9");

        var (code, stdout, _) = Run("update");

        Assert.Equal(0, code);
        Assert.EndsWith("installing\n", stdout, StringComparison.Ordinal);
        Assert.Equal(1, _applied);
    }

    [Fact]
    public void The_download_and_the_putting_together_are_told_every_ten_percent()
    {
        CheckUpdate = () => AppUpdate.Compare("1.0.4", "1.0.9");
        ApplyUpdate = report =>
        {
            report(new UpdateProgress("1.0.9", 5_000_000, 0));
            report(new UpdateProgress("1.0.9", 5_000_000, 4));
            report(new UpdateProgress("1.0.9", 300_000_000, 0, Preparing: true)); // the same percentage, another step
            report(new UpdateProgress("1.0.9", 300_000_000, 57, Preparing: true));
            report(new UpdateProgress("1.0.9", 300_000_000, 59, Preparing: true));
            report(new UpdateProgress("1.0.9", 300_000_000, 100, Installing: true));
            return "installing";
        };

        var (_, stdout, _) = Run("update");

        Assert.Equal(["скачиваю 5 МБ: 0%", "собираю новую версию из изменений: 0%", "собираю новую версию из изменений: 50%", "installing"],
            stdout.TrimEnd('\n').Split('\n')[1..]);
    }

    [Theory]
    [InlineData("1.0.9", "1.0.9", "aiflow 1.0.9 — последняя версия\n")]
    [InlineData("0.0.0-dev", "1.0.9", "aiflow 0.0.0-dev — сборка для разработки; последний выпуск: 1.0.9\n")]
    [InlineData("1.0.9", null, "aiflow 1.0.9: выпусков приложения на GitHub нет\n")]
    public void Nothing_to_install_is_said_and_nothing_runs(string current, string? latest, string said)
    {
        CheckUpdate = () => AppUpdate.Compare(current, latest);

        Assert.Equal((0, said, string.Empty), Run("update"));
        Assert.Equal(0, _applied);
    }

    [Fact]
    public void Channel_is_saved_before_the_check()
    {
        string? seen = null;
        CheckUpdate = () =>
        {
            seen = GlobalSettings.Read().UpdateChannel;
            return AppUpdate.Compare("2.3.0", "2.3.0");
        };

        var (code, stdout, stderr) = Run("update", "--channel", "prerelease", "--check");

        Assert.Equal((0, string.Empty), (code, stderr));
        Assert.StartsWith("канал обновлений: prerelease\n", stdout, StringComparison.Ordinal);
        Assert.Equal("prerelease", seen);
        Assert.Equal("prerelease", GlobalSettings.Read().UpdateChannel);
    }

    [Theory]
    [InlineData("nightly")]
    [InlineData("")]
    public void Unknown_channel_is_an_error_and_saves_nothing(string channel)
    {
        CheckUpdate = () => throw new InvalidOperationException("no check");

        var (code, _, stderr) = Run("update", "--channel", channel);

        Assert.Equal(1, code);
        Assert.Contains("stable", stderr, StringComparison.Ordinal);
        Assert.Equal("stable", GlobalSettings.Read().UpdateChannel);
    }

    [Fact]
    public void A_failed_check_is_an_error()
    {
        CheckUpdate = () => throw new AiflowError("GitHub did not answer");

        Assert.Equal((1, string.Empty, "aiflow: GitHub did not answer\n"), Run("update"));
    }
}
