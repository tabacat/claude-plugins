using System.Diagnostics;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;

namespace Aiflow.Service;

/// <summary>
/// The service process on this machine (<c>aiflow_service.py</c>): the interface language, the installed versions,
/// <c>service.lock</c> and <c>service.json</c>, its start, stop and replacement by a newer version, and the panel window.
/// The registry and the tokens are <see cref="ServiceClient"/>.
/// </summary>
public sealed class ServiceState(ServiceSeams? seams = null)
{
    /// <summary><c>DOWN</c>: the marker of a service stopped by the user.</summary>
    public const string DownMarker = "service.down";

    public ServiceSeams Seams { get; } = seams ?? new ServiceSeams();

    public ServiceClient Client => new(clock: Seams.Clock);

    private static string Home => ServiceClient.Home();

    /// <summary>
    /// <c>settle_lang</c>: the language of an install made before the interface had a choice was Russian, so it stays
    /// Russian; a new install (no projects yet) gets English. Written once to <c>config.json</c> of the home.
    /// </summary>
    public string SettleLang()
    {
        var path = Path.Combine(Home, "config.json");
        var file = PyJson.Read(path);
        if (file is not null and not JsonObject)
        {
            return Lang.Current;
        }

        var cfg = file as JsonObject ?? [];
        if (cfg["lang"] is JsonValue v && v.TryGetValue<string>(out var given) && Lang.All.Contains(given))
        {
            return Lang.Current;
        }

        var lang = Client.Projects().Count > 0 ? "ru" : "en";
        cfg["lang"] = lang;
        try
        {
            Directory.CreateDirectory(Home);
            PyJson.Write(path, cfg);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // not written: asked again at the next start
        }

        Lang.Forget();
        return lang;
    }

    /// <summary><c>set_lang</c>: the interface language (a panel setting).</summary>
    public static void SetLang(string value)
    {
        if (!Lang.All.Contains(value))
        {
            throw new AiflowError(Lang.L($"неизвестный язык '{value}': en или ru", $"unknown language '{value}': en or ru"));
        }

        var path = Path.Combine(Home, "config.json");
        var cfg = PyJson.Read(path) as JsonObject ?? [];
        cfg["lang"] = value;
        Directory.CreateDirectory(Home);
        PyJson.Write(path, cfg);
        Lang.Forget();
    }

    /// <summary><c>_version_tuple</c>: compares two versions as numbers between dots; one that is not is <c>(0,)</c>.</summary>
    public static int CompareVersions(string? a, string? b) => ServiceClient.CompareVersions(a ?? string.Empty, b ?? string.Empty);

    /// <summary>
    /// <c>newest_install</c> for the service: the newest installed plugin version next to this one and its <c>bin/aiflow</c>
    /// wrapper (<c>aiflow.cmd</c> on Windows), not its <c>scripts/aiflow.py</c> as in
    /// <see cref="ServiceClient.NewestInstall(string?, string?)"/>: the service runs through the wrapper. Installs lie
    /// side by side, <c>…/aiflow/&lt;version&gt;/</c>, ordered by <see cref="BuildInfo.InstallRank"/>, of this install
    /// too. Without a plugin root the rank is <see cref="BuildInfo.Version"/> and the script this executable. The
    /// service must be one and the newest, whoever starts it.
    /// </summary>
    public (string Rank, string Script) NewestInstall()
    {
        var root = Seams.PluginRoot ?? BuildInfo.FindPluginRoot(
            Environment.GetEnvironmentVariable(BuildInfo.PluginRootVariable), AppContext.BaseDirectory);
        var wrapper = OperatingSystem.IsWindows() ? "aiflow.cmd" : "aiflow";
        if (string.IsNullOrEmpty(root))
        {
            return (BuildInfo.Version, Environment.ProcessPath ?? "aiflow");
        }

        var best = (Rank: BuildInfo.InstallRank(root), Script: Path.Combine(root, "bin", wrapper));
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)));
        if (parent is null || !Directory.Exists(parent))
        {
            return best;
        }

        foreach (var dir in Directory.EnumerateDirectories(parent).Order(StringComparer.Ordinal))
        {
            var script = Path.Combine(dir, "bin", wrapper);
            if (!File.Exists(script))
            {
                continue;
            }

            var rank = BuildInfo.InstallRank(dir);
            if (CompareVersions(rank, best.Rank) > 0)
            {
                best = (rank, script);
            }
        }

        return best;
    }

    /// <summary><c>build_of</c>: the version of a running service for a person: the SHA or the number.</summary>
    public static string BuildOf(JsonObject? data)
    {
        if (data is null)
        {
            return "?";
        }

        return Py.Truthy(data["build"]) ? Py.Str(data["build"]) : Py.Truthy(data["version"]) ? Py.Str(data["version"]) : "?";
    }

    /// <summary><c>_lock</c>: <c>service.lock</c> of the home.</summary>
    public FileLock Lock() => new(Path.Combine(Home, "service.lock"), staleMinutes: 0, Seams.Clock);

    /// <summary><c>info</c>: the running service (<c>service.lock</c> with <c>service.json</c> of the same pid), or null.</summary>
    public static JsonObject? Info() => PanelLinks.ServiceInfo();

    /// <summary><c>panel_url</c>: the address of the service panel, or <c>""</c>.</summary>
    public static string PanelUrl(JsonObject? data) => PanelLinks.PanelUrl(data);

    /// <summary>
    /// <c>spawn</c>: starts the service as a separate process. <paramref name="viaHelper"/>: through the newest
    /// installed wrapper with <c>service --spawn</c>, which starts its own executable and exits at once, so the service
    /// has no living parent; otherwise this executable's <c>service</c>, detached.
    /// </summary>
    public void Spawn(bool viaHelper = true)
    {
        Directory.CreateDirectory(Home);
        var exe = Seams.Executable ?? throw new AiflowError(Lang.L("не найден исполняемый файл aiflow", "the aiflow executable is not found"));
        var command = viaHelper ? $"\"{NewestInstall().Script}\" service --spawn" : $"\"{exe}\" service";
        var env = new SortedDictionary<string, string>(ClaudeEnv.Env(), StringComparer.OrdinalIgnoreCase)
        {
            ["PYTHONUTF8"] = "1",
        };
        Seams.Start(command, Home, Path.Combine(Home, "service.log"), env);
    }

    /// <summary><c>stopped_by_user</c>: <c>aiflow down</c> stopped the service.</summary>
    public static bool StoppedByUser() => File.Exists(Path.Combine(Home, DownMarker));

    /// <summary>
    /// <c>stop</c>: stops the service. <paramref name="markDown"/>: the user stopped it, so monitors do not start it
    /// again, and its children (reviewers) stop too; a newer service replacing it kills only the process.
    /// </summary>
    public bool Stop(bool markDown = true)
    {
        if (markDown)
        {
            Directory.CreateDirectory(Home);
            File.WriteAllText(Path.Combine(Home, DownMarker), Time.Iso(Seams.Clock));
        }

        var data = Info();
        if (data is null)
        {
            return false;
        }

        var pid = Py.Int(data["pid"]) ?? 0;
        var ok = Seams.Kill(pid, markDown);
        if (ok)
        {
            foreach (var name in new[] { "service.json", "service.lock" })
            {
                var path = Path.Combine(Home, name);
                if ((Py.Int((PyJson.Read(path) as JsonObject)?["pid"]) ?? 0) == pid)
                {
                    File.Delete(path); // not the files of a new service
                }
            }
        }

        return ok;
    }

    /// <summary><c>outdated</c>: the running service is older than the newest installed plugin version.</summary>
    public bool Outdated(JsonObject? data) =>
        data is not null && Py.Truthy(data["version"]) && CompareVersions(Py.Str(data["version"]), NewestInstall().Rank) < 0;

    /// <summary>
    /// <c>ensure</c>: the service runs and is not older than the newest installed version, else it is (re)started. An
    /// explicit request of the user: removes the "stopped by the user" marker.
    /// </summary>
    public JsonObject Ensure(double wait = 20)
    {
        File.Delete(Path.Combine(Home, DownMarker));
        var data = Info();
        if (data is not null && Outdated(data))
        {
            Stop(markDown: false);
            data = null;
        }

        if (data is null)
        {
            Spawn();
        }

        var deadline = Seams.Clock.GetUtcNow().AddSeconds(wait);
        while (true)
        {
            data = Info();
            var late = Seams.Clock.GetUtcNow() >= deadline;
            if (data is not null && Py.Truthy(data["version"]) && (data.ContainsKey("port") || late))
            {
                return data; // port appears when the service finished its start (with the panel or without)
            }

            if (late)
            {
                var log = Path.Combine(Home, "service.log");
                throw new AiflowError(Lang.L($"служба aiflow не запустилась, см. {log}", $"the aiflow service did not start, see {log}"));
            }

            Seams.Sleep(TimeSpan.FromMilliseconds(200));
        }
    }

    /// <summary><c>_foreign_monitor</c>: the pid of a session monitor of an older version that holds the project, or 0.</summary>
    public static long ForeignMonitor(Store store)
    {
        var pid = new FileLock(Path.Combine(store.Runs, "monitor.lock")).Owner();
        var svc = Info();
        return pid != 0 && pid != Environment.ProcessId && (svc is null || pid != (Py.Int(svc["pid"]) ?? 0)) ? pid : 0;
    }

    /// <summary>
    /// <c>autostart_enabled</c> (read only): the service starts at sign-in. Windows: the <c>Run</c> value or the startup
    /// shortcut; macOS: the launch agent; elsewhere: the autostart desktop file.
    /// </summary>
    public static bool AutostartEnabled()
    {
        var userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            var startup = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Startup", "aiflow service.lnk");
            return key?.GetValue("aiflow") is not null || File.Exists(startup);
        }

        return OperatingSystem.IsMacOS()
            ? File.Exists(Path.Combine(userHome, "Library/LaunchAgents/dev.aiflow.service.plist"))
            : File.Exists(Path.Combine(userHome, ".config/autostart/aiflow.desktop"));
    }

    /// <summary><c>_kill</c>: <paramref name="tree"/> false kills only the process: its children finish without it.</summary>
    public static bool KillProcess(long pid, bool tree)
    {
        if (!ProcessInfo.PidAlive(pid))
        {
            return false;
        }

        try
        {
            using var process = Process.GetProcessById((int)pid);
            process.Kill(entireProcessTree: tree);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception
            or NotSupportedException)
        {
            return false;
        }

        for (var i = 0; i < 20; i++)
        {
            if (!ProcessInfo.PidAlive(pid))
            {
                return true;
            }

            Thread.Sleep(250);
        }

        return !ProcessInfo.PidAlive(pid);
    }

    /// <summary><c>_browser</c>: Edge or Chrome for an app window (the command before its arguments), or null.</summary>
    public static List<string>? Browser()
    {
        if (OperatingSystem.IsWindows())
        {
            var candidates = new List<string?> { ProcessRunner.Which("msedge"), ProcessRunner.Which("chrome") };
            foreach (var name in new[] { "ProgramFiles(x86)", "ProgramFiles", "LOCALAPPDATA" })
            {
                if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } dir)
                {
                    candidates.Add(Path.Combine(dir, "Microsoft", "Edge", "Application", "msedge.exe"));
                    candidates.Add(Path.Combine(dir, "Google", "Chrome", "Application", "chrome.exe"));
                }
            }

            return candidates.FirstOrDefault(c => c is not null && File.Exists(c)) is { } exe ? [exe] : null;
        }

        if (OperatingSystem.IsMacOS())
        {
            foreach (var app in new[] { "Google Chrome", "Microsoft Edge", "Chromium" })
            {
                if (Directory.Exists($"/Applications/{app}.app"))
                {
                    return ["open", "-na", app, "--args"];
                }
            }

            return null;
        }

        foreach (var name in new[] { "google-chrome", "chromium", "chromium-browser", "microsoft-edge" })
        {
            if (ProcessRunner.Which(name) is { } exe)
            {
                return [exe];
            }
        }

        return null;
    }

    /// <summary>
    /// <c>open_window</c>: the panel in an app window of Edge or Chrome, else in the default browser; → how it opened.
    /// The installed app (PWA) is <c>dotnet-service-app</c>.
    /// </summary>
    public static string OpenWindow(string url)
    {
        if (Browser() is { } browser)
        {
            try
            {
                var info = new ProcessStartInfo(browser[0]) { UseShellExecute = false };
                foreach (var arg in browser.Skip(1).Concat([$"--app={url}", "--window-size=1320,900"]))
                {
                    info.ArgumentList.Add(arg);
                }

                Process.Start(info)?.Dispose();
                return Lang.L("окно приложения", "an app window");
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException)
            {
                // the browser did not start: the default one
            }
        }

        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            // nothing opens addresses here
        }

        return Lang.L("браузер", "the browser");
    }
}
