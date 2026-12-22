using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Velopack;
using Velopack.Exceptions;
using Velopack.Locators;
using Velopack.Sources;

namespace Aiflow.Service;

/// <summary>
/// The updates of the app from the GitHub releases <c>&lt;version&gt;</c> (<c>app-v&lt;version&gt;</c> before 2.0) and, on the
/// <c>prerelease</c> update channel (<c>update_channel</c>), the one pre-release (its tag is its version). A check reads the release list; an
/// update on Windows downloads the Velopack package, or only its differences from the installed one, and restarts the app
/// with it (a hidden helper starts the new <c>aiflow up --open</c> when Update.exe has ended; the update hook cannot start
/// the service, Update.exe kills it after the hook); on Linux it gives the <c>install.sh</c> command. Never silent: only the user starts it.
/// </summary>
public static class AppUpdate
{
    /// <summary>The GitHub repository of the releases.</summary>
    public const string Repo = "tabacat/claude-plugins";

    /// <summary>
    /// The arguments the new version is started with after the update: the service starts, the window opens again
    /// (Update.exe killed the old one with the rest of the install folder) and the command exits.
    /// </summary>
    public static readonly string[] RestartArgs = ["up", "--open"];

    /// <summary>
    /// The tag prefix of the app releases before 2.0 (<c>app-v1.0.397</c>); from 2.0 the tag is the bare version
    /// (<c>2.0.0</c>). Not <c>v*</c>: that one publishes the hub image.
    /// </summary>
    public const string LegacyTagPrefix = "app-v";

    /// <summary>
    /// The fixed tag that the pre-release had before it got a version tag; such a release is still read by its title
    /// (<c>name</c>) until the next push deletes it. A pre-release now has its version as the tag.
    /// </summary>
    public const string PrereleaseTag = "prerelease";

    /// <summary>The address of the repository.</summary>
    public static string RepoUrl => $"https://github.com/{Repo}";

    /// <summary>The Linux install and update command of the update channel of this machine.</summary>
    public static string LinuxCommand => LinuxCommandOf(Channel());

    /// <summary>The Linux install and update command of <paramref name="channel"/>.</summary>
    public static string LinuxCommandOf(string channel) => channel == GlobalSettings.PrereleaseChannel
        ? $"curl -fsSL https://raw.githubusercontent.com/{Repo}/master/dotnet/install.sh | AIFLOW_CHANNEL=prerelease sh"
        : $"curl -fsSL {RepoUrl}/releases/latest/download/install.sh | sh";

    /// <summary>The update channel of this machine: <c>update_channel</c> of <c>&lt;home&gt;/config.json</c>.</summary>
    public static string Channel() => GlobalSettings.Read().UpdateChannel;

    /// <summary>
    /// The release tag of <paramref name="version"/>: the version itself (also for a pre-release), <c>app-v</c> before 2.0.
    /// </summary>
    public static string Tag(string version) =>
        int.TryParse(version.Split('.')[0], out var major) && major < 2 ? LegacyTagPrefix + version : version;

    /// <summary>The page of the release of <paramref name="version"/>.</summary>
    public static string ReleaseUrl(string version) => $"{RepoUrl}/releases/tag/{Tag(version)}";

    /// <summary>
    /// Why this app cannot update itself, or null: a development build, Linux (rerun <c>install.sh</c>), or a copy not
    /// installed by the installer.
    /// </summary>
    public static string? Unavailable()
    {
        if (BuildInfo.IsDev)
        {
            return Lang.L("сборка для разработки, не установленное приложение", "a development build, not the installed app");
        }

        if (!OperatingSystem.IsWindows())
        {
            return Lang.L("на Linux обновление — повторный запуск install.sh: ", "on Linux, update by running install.sh again: ") + LinuxCommand;
        }

        return IsInstalled() ? null
            : Lang.L("приложение запущено не из установки (Setup.exe)", "the app does not run from its install (Setup.exe)");
    }

    /// <summary>This process runs from a Velopack install (Setup.exe).</summary>
    public static bool IsInstalled() => Manager().IsInstalled;

    /// <summary>
    /// The version for the panel: <c>{build, release_url, can_update, reason, channel}</c>. Never throws: when the install
    /// cannot be read, the error is the reason and the panel still shows the version.
    /// </summary>
    public static JsonObject Info()
    {
        string? reason;
        try
        {
            reason = Unavailable();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            reason = Lang.L($"не удалось прочитать установку: {e.Message}", $"could not read the install: {e.Message}");
        }

        return new JsonObject
        {
            ["build"] = BuildInfo.Current,
            ["release_url"] = BuildInfo.IsDev ? null : ReleaseUrl(BuildInfo.Current),
            ["can_update"] = reason is null,
            ["reason"] = reason ?? string.Empty,
            ["channel"] = Channel(),
        };
    }

    /// <summary>
    /// The newest release of the update channel of this machine: <c>{current, latest, update, latest_url, channel}</c>.
    /// Throws <see cref="AiflowError"/> when GitHub does not answer.
    /// </summary>
    public static JsonObject Check()
    {
        var channel = Channel();
        var answer = Compare(BuildInfo.Current, Latest(Releases(), channel));
        answer["channel"] = channel;
        return answer;
    }

    /// <summary>
    /// The answer of a check for <paramref name="current"/> and the newest release <paramref name="latest"/>: the full
    /// versions compare, so a pre-release <c>2.3.0-12.g…</c> updates to <c>2.3.0</c> and to <c>2.3.0-13.g…</c>.
    /// </summary>
    public static JsonObject Compare(string current, string? latest) => new()
    {
        ["current"] = current,
        ["latest"] = latest,
        ["update"] = latest is not null && !BuildInfo.IsDevVersion(current) && ServiceClient.CompareVersions(latest, current) > 0,
        ["latest_url"] = latest is null ? null : ReleaseUrl(latest),
    };

    /// <summary>
    /// The newest app version among GitHub releases (the JSON of <c>/repos/…/releases</c>) for
    /// <paramref name="channel"/>, not drafts; null: none. A stable release has the tag <c>X.Y.Z</c> or
    /// <see cref="LegacyTagPrefix"/><c>X.Y.Z</c>. A pre-release counts only on the <c>prerelease</c> channel; its version
    /// is its tag, or its title for the tag <see cref="PrereleaseTag"/>, and must be <c>X.Y.Z</c> or
    /// <c>X.Y.Z-&lt;identifiers&gt;</c> (else it is skipped). The higher version wins.
    /// </summary>
    public static string? Latest(JsonNode? releases, string channel = GlobalSettings.StableChannel)
    {
        string? best = null;
        foreach (var r in (releases as JsonArray ?? []).OfType<JsonObject>())
        {
            if (JsonRead.Truthy(r["draft"]) || JsonRead.AsString(r["tag_name"]) is not { } tag)
            {
                continue;
            }

            string? version;
            if (JsonRead.Truthy(r["prerelease"]))
            {
                if (channel != GlobalSettings.PrereleaseChannel)
                {
                    continue;
                }

                version = tag == PrereleaseTag ? JsonRead.AsString(r["name"])?.Trim() : tag;
                if (version is null || !IsReleaseVersion(version, allowPrerelease: true))
                {
                    continue;
                }
            }
            else
            {
                version = tag.StartsWith(LegacyTagPrefix, StringComparison.Ordinal) ? tag[LegacyTagPrefix.Length..] : tag;
                if (!IsReleaseVersion(version, allowPrerelease: false))
                {
                    continue;
                }
            }

            if (best is null || ServiceClient.CompareVersions(version, best) > 0)
            {
                best = version;
            }
        }

        return best;
    }

    // X.Y.Z, or with allowPrerelease X.Y.Z-<identifiers> (SemVer: dot-separated, [0-9A-Za-z-], none empty)
    private static bool IsReleaseVersion(string version, bool allowPrerelease)
    {
        var dash = version.IndexOf('-', StringComparison.Ordinal);
        var core = dash >= 0 ? version[..dash] : version;
        if (core.Split('.') is not { Length: 3 } parts || !parts.All(p => p.Length > 0 && p.All(char.IsAsciiDigit)))
        {
            return false;
        }

        if (dash < 0)
        {
            return true;
        }

        return allowPrerelease && version[(dash + 1)..].Split('.')
            .All(id => id.Length > 0 && id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '-'));
    }

    /// <summary>
    /// Updates the app: Windows downloads the newest release and has Velopack apply it when this process exits (then
    /// the process exits in a second, so the panel still gets the answer); → what happens. Linux: → the
    /// <c>install.sh</c> command, nothing is changed. Throws <see cref="AiflowError"/> when it cannot update.
    /// <paramref name="report"/> gets the progress, from the moment an update is found.
    /// </summary>
    public static string Apply(Action<UpdateProgress> report) => Apply(report, exitAfter: TimeSpan.FromSeconds(1));

    /// <summary><see cref="Apply(Action{UpdateProgress})"/>; <paramref name="exitAfter"/> null: the caller exits itself.</summary>
    public static string Apply(Action<UpdateProgress> report, TimeSpan? exitAfter)
    {
        if (!OperatingSystem.IsWindows() && !BuildInfo.IsDev)
        {
            return Lang.L("На Linux обновите приложение командой: ", "On Linux, update the app with: ") + LinuxCommand;
        }

        if (Unavailable() is { } reason)
        {
            throw new AiflowError(reason);
        }

        var locator = VelopackLocator.CreateDefaultForPlatform();
        var manager = Manager(locator, Channel());
        UpdateInfo? update;
        try
        {
            update = manager.CheckForUpdates();
            if (update is null)
            {
                return Lang.L($"Установлена последняя версия: {BuildInfo.Current}", $"You have the latest version: {BuildInfo.Current}");
            }

            var target = update.TargetFullRelease;
            var name = target.Version.ToString();
            var partial = Path.Combine(locator.PackagesDir!, target.FileName + ".partial");
            new UpdateDownload(name, target.Size, update.DeltasToTarget.Sum(d => d.Size), () => new FileInfo(partial) is { Exists: true } f ? f.Length : 0)
                .Run((told, stop) => manager.DownloadUpdatesAsync(update, told, stop), report, TimeSpan.FromMilliseconds(500), UpdateDownload.Stall);
            report(new UpdateProgress(name, target.Size, 100, Installing: true));
            // not silent: while the window of aiflow is closed, Update.exe shows its own with the progress. It does not start
            // the new version itself: it would give this console program a console window.
            manager.WaitExitThenApplyUpdates(target, silent: false, restart: false);
            using var helper = Process.Start(Restart(Environment.ProcessPath!, UpdaterId(locator.UpdateExePath!)));
        }
        catch (AcquireLockFailedException)
        {
            throw new AiflowError(Lang.L("обновление уже идёт: дождитесь его конца", "an update is already running: wait for its end"));
        }
        catch (Exception e) when (e is not AiflowError and not OutOfMemoryException)
        {
            throw new AiflowError(Lang.L($"обновление не удалось: {e.Message}", $"the update failed: {e.Message}"));
        }

        if (exitAfter is { } delay)
        {
            new Thread(() =>
            {
                Thread.Sleep(delay);
                Environment.Exit(0);
            })
            { IsBackground = true }.Start();
        }

        var version = update.TargetFullRelease.Version.ToString();
        return Lang.L($"Устанавливаю aiflow {version}: приложение перезапустится само.",
            $"Installing aiflow {version}: the app restarts by itself.");
    }

    /// <summary>
    /// The hidden helper that waits for the end of <paramref name="updater"/> and starts the new version. It is a program of
    /// Windows: Update.exe kills everything that runs from the install folder. Its console has no window, and
    /// <paramref name="exe"/> gets the same one.
    /// </summary>
    internal static ProcessStartInfo Restart(string exe, int updater)
    {
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        return new ProcessStartInfo(Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            ArgumentList =
            {
                "-NoProfile", "-NonInteractive", "-Command",
                $"Wait-Process -Id {updater} -ErrorAction SilentlyContinue; & '{exe.Replace("'", "''", StringComparison.Ordinal)}' {string.Join(' ', RestartArgs)}",
            },
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = system,
        };
    }

    // The Update.exe that waits for the end of this process; without it this process
    private static int UpdaterId(string path)
    {
        var id = Environment.ProcessId;
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(path)))
        {
            using (process)
            {
                try
                {
                    if (string.Equals(process.MainModule?.FileName, path, StringComparison.OrdinalIgnoreCase))
                    {
                        id = process.Id;
                    }
                }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                    // a process of another user, or one that has ended
                }
            }
        }

        return id;
    }

    // The locator is explicit: VelopackApp.Build().Run() runs only for the installer hooks (Program.Main), and without
    // it or a locator the constructor throws "No VelopackLocator has been set". The prerelease channel also reads the
    // pre-release; Velopack takes the highest version and never goes down to a lower one.
    private static UpdateManager Manager(IVelopackLocator? locator = null, string channel = GlobalSettings.StableChannel) =>
        new(new GithubSource(RepoUrl, null, prerelease: channel == GlobalSettings.PrereleaseChannel), null,
            locator ?? VelopackLocator.CreateDefaultForPlatform());

    private static JsonNode? Releases()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("aiflow", BuildInfo.Version));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        try
        {
            var text = http.GetStringAsync(new Uri($"https://api.github.com/repos/{Repo}/releases?per_page=30")).GetAwaiter().GetResult();
            return JsonNode.Parse(text);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            throw new AiflowError(Lang.L($"GitHub не ответил: {e.Message}", $"GitHub did not answer: {e.Message}"));
        }
    }
}
