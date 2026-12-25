using System.Diagnostics;
using Aiflow.Core;

namespace Aiflow.Service.Tests;

/// <summary>The download of an update: its progress, its end without data, and the start of the new version.</summary>
public sealed class UpdateDownloadTests
{
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(5);

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 400 && !done(); i++)
        {
            await Task.Delay(5);
        }

        Assert.True(done());
    }

    [Fact]
    public void The_whole_package_is_measured_by_the_file_on_the_disk()
    {
        long received = 0;
        var told = new List<UpdateProgress>();
        new UpdateDownload("2.0.0", Full: 1000, Deltas: 0, () => Volatile.Read(ref received)).Run(async (_, _) =>
        {
            Volatile.Write(ref received, 333);
            await Until(() => told.Count == 2);
        }, told.Add, Tick, TimeSpan.FromSeconds(30));

        Assert.Equal([new UpdateProgress("2.0.0", 1000, 0), new UpdateProgress("2.0.0", 1000, 33)], told);
    }

    [Fact]
    public void Differences_that_do_not_fit_turn_into_the_whole_package()
    {
        var told = new List<UpdateProgress>();
        new UpdateDownload("2.0.0", Full: 1000, Deltas: 50, () => 0).Run(async (percent, _) =>
        {
            percent(70);
            await Until(() => told.Count == 2);
            percent(4);
            await Until(() => told.Count == 3);
        }, told.Add, Tick, TimeSpan.FromSeconds(30));

        Assert.Equal([(50, 0, false), (1000, 0, true), (1000, 4, false)], told.Select(p => (p.Size, p.Percent, p.Preparing)));
    }

    [Fact]
    public void The_whole_package_instead_of_too_many_differences_stays_a_download()
    {
        long received = 0;
        var told = new List<UpdateProgress>();
        new UpdateDownload("2.0.0", Full: 1000, Deltas: 50, () => Volatile.Read(ref received)).Run(async (percent, _) =>
        {
            Volatile.Write(ref received, 30);
            await Until(() => told.Count == 2);
            Volatile.Write(ref received, 800);
            await Until(() => told.Count == 3);
            percent(90);
            await Until(() => told.Count == 4);
        }, told.Add, Tick, TimeSpan.FromSeconds(30));

        Assert.Equal([(50, 0, false), (1000, 3, false), (1000, 80, false), (1000, 90, false)], told.Select(p => (p.Size, p.Percent, p.Preparing)));
    }

    [Fact]
    public void A_file_that_a_stopped_update_has_left_is_not_progress()
    {
        long received = 900;
        var told = new List<UpdateProgress>();
        new UpdateDownload("2.0.0", Full: 1000, Deltas: 50, () => Volatile.Read(ref received)).Run(async (percent, _) =>
        {
            percent(35);
            await Until(() => told.Count == 2);
            percent(70);
            await Until(() => told.Count == 3);
            Volatile.Write(ref received, 100);
            await Until(() => told.Count == 4);
        }, told.Add, Tick, TimeSpan.FromSeconds(30));

        Assert.Equal([(50, 0, false), (50, 50, false), (1000, 0, true), (1000, 10, true)], told.Select(p => (p.Size, p.Percent, p.Preparing)));
    }

    [Fact]
    public void Putting_the_package_together_from_the_differences_is_measured_by_its_file()
    {
        long received = 0;
        var told = new List<UpdateProgress>();
        new UpdateDownload("2.0.0", Full: 1000, Deltas: 50, () => Volatile.Read(ref received)).Run(async (percent, _) =>
        {
            percent(35);
            await Until(() => told.Count == 2);
            percent(70);
            await Until(() => told.Count == 3);
            Volatile.Write(ref received, 600);
            await Until(() => told.Count == 4);
            Volatile.Write(ref received, 0); // the complete package has got its name
            percent(100);
            await Until(() => told.Count == 5);
        }, told.Add, Tick, TimeSpan.FromSeconds(30));

        Assert.Equal([(50, 0, false), (50, 50, false), (1000, 0, true), (1000, 60, true), (1000, 60, true)],
            told.Select(p => (p.Size, p.Percent, p.Preparing)).Take(5));
    }

    [Fact]
    public void A_download_without_data_is_given_up_and_a_failed_one_tells_why()
    {
        var download = new UpdateDownload("2.0.0", 1000, 0, () => 0);
        Assert.Throws<AiflowError>(() => download.Run((_, stop) => Task.Delay(Timeout.Infinite, stop), _ => { }, Tick, TimeSpan.FromMilliseconds(50)));
        Assert.Throws<IOException>(() => download.Run((_, _) => throw new IOException("no space"), _ => { }, Tick, TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public async Task The_new_version_starts_after_the_updater_has_ended_and_without_a_window()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var folder = Directory.CreateTempSubdirectory("it's an update ").FullName;
        try
        {
            var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
            var file = Path.Combine(folder, "started.txt");
            var app = Path.Combine(folder, "app.cmd");
            await File.WriteAllTextAsync(app, $"@echo %* > \"{file}\"\r\n");
            using var updater = Process.Start(new ProcessStartInfo(Path.Combine(system, "PING.EXE"), "-n 30 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
            var start = AppUpdate.Restart(app, updater.Id);
            Assert.True(start.CreateNoWindow);
            using var helper = Process.Start(start)!;
            await Task.Delay(1500);
            Assert.False(File.Exists(file));

            updater.Kill();
            await helper.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal("up --open", (await File.ReadAllTextAsync(file)).Trim());
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
