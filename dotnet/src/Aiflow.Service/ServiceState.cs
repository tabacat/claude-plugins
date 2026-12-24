using System.Diagnostics;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;
using Aiflow.Tools;

namespace Aiflow.Service;

/// <summary>
/// The service process on this machine: the interface language, the installed versions, <c>service.lock</c> and
/// <c>service.json</c>, its start, stop and replacement by a newer version, and the panel window. The registry and the
/// tokens are <see cref="ServiceClient"/>.
/// </summary>
public sealed class ServiceState(ServiceSeams? seams = null)
{
    /// <summary>The marker file of a service stopped by the user.</summary>
    public const string DownMarker = "service.down";

    // the last Ensure: what it returned and the answer of ping (null: a service of 2.0.x)
    private JsonObject? _ensured;
    private JsonObject? _ping;

    public ServiceSeams Seams { get; } = seams ?? new ServiceSeams();

    public ServiceClient Client => new(clock: Seams.Clock);

    private static string Home => ServiceClient.Home();

    /// <summary>
    /// The language of an install made before the interface had a choice was Russian, so it stays Russian; a new
    /// install (no projects yet) gets English. Written once to <c>config.json</c> of the home.
    /// </summary>
    public string SettleLang()
    {
        var path = Path.Combine(Home, "config.json");
        var file = AiflowJson.Read(path);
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
            AiflowJson.Write(path, cfg);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // not written: asked again at the next start
        }

        Lang.Forget();
        return lang;
    }

    /// <summary>Sets the interface language (a panel setting).</summary>
    public static void SetLang(string value)
    {
        if (!Lang.All.Contains(value))
        {
            throw new AiflowError(Lang.L($"неизвестный язык '{value}': en или ru", $"unknown language '{value}': en or ru"));
        }

        var path = Path.Combine(Home, "config.json");
        var cfg = AiflowJson.Read(path) as JsonObject ?? [];
        cfg["lang"] = value;
        Directory.CreateDirectory(Home);
        AiflowJson.Write(path, cfg);
        Lang.Forget();
    }

    /// <summary><see cref="ServiceClient.CompareVersions"/>, where null is an empty version.</summary>
    public static int CompareVersions(string? a, string? b) => ServiceClient.CompareVersions(a ?? string.Empty, b ?? string.Empty);

    /// <summary>
    /// A service of version <paramref name="other"/> is older than <paramref name="own"/> and is replaced. A
    /// development build (<c>0.0.0</c>) on either side never replaces and is never replaced.
    /// </summary>
    public static bool Older(string? other, string own) =>
        !string.IsNullOrEmpty(other) && !BuildInfo.IsDevVersion(other) && !BuildInfo.IsDevVersion(own)
        && CompareVersions(other, own) < 0;

    /// <summary>
    /// The running service of <paramref name="data"/> (<c>ping</c>, <c>service.json</c> or <c>service.lock</c>) is
    /// older than the full version <paramref name="own"/> (<see cref="Older"/>): its <c>build</c> (the full version)
    /// compares when it has one; a service without it (2.0.x) compares its numeric <c>version</c> with the numeric part
    /// of <paramref name="own"/>.
    /// </summary>
    public static bool OlderService(JsonObject? data, string own)
    {
        if (data is null)
        {
            return false;
        }

        return JsonRead.AsString(data["build"]) is { Length: > 0 } build
            ? Older(build, own)
            : Older(JsonRead.AsString(data["version"]), BuildInfo.Numeric(own));
    }

    /// <summary>The version of a running service for a person.</summary>
    public static string BuildOf(JsonObject? data)
    {
        if (data is null)
        {
            return "?";
        }

        return JsonRead.Truthy(data["build"]) ? JsonRead.Str(data["build"]) : JsonRead.Truthy(data["version"]) ? JsonRead.Str(data["version"]) : "?";
    }

    /// <summary>The lock <c>service.lock</c> of the home.</summary>
    public FileLock Lock() => new(Path.Combine(Home, "service.lock"), staleMinutes: 0, Seams.Clock);

    /// <summary>The running service (<c>service.lock</c> with <c>service.json</c> of the same pid), or null.</summary>
    public static JsonObject? Info() => PanelLinks.ServiceInfo();

    /// <summary>The address of the service panel, or <c>""</c>.</summary>
    public static string PanelUrl(JsonObject? data) => PanelLinks.PanelUrl(data);

    /// <summary>
    /// Starts the service as a separate process. <paramref name="viaHelper"/>: this executable with
    /// <c>service --spawn</c>, which starts the service and exits at once, so the service has no living parent;
    /// otherwise this executable's <c>service</c>, detached. On Windows the helper start goes through WMI first
    /// (<see cref="ServiceSeams.SpawnWmi"/>): the process is not in the job object of the caller.
    /// </summary>
    public void Spawn(bool viaHelper = true)
    {
        Directory.CreateDirectory(Home);
        if (viaHelper && OperatingSystem.IsWindows() && Seams.SpawnWmi())
        {
            return;
        }

        var exe = Seams.Executable ?? throw new AiflowError(Lang.L("не найден исполняемый файл aiflow", "the aiflow executable is not found"));
        var command = viaHelper ? $"\"{exe}\" service --spawn" : $"\"{exe}\" service";
        var env = new SortedDictionary<string, string>(ClaudeEnv.Env(), StringComparer.OrdinalIgnoreCase);
        Seams.Start(command, Home, Path.Combine(Home, "service.log"), env);
    }

    /// <summary>The user stopped the service (<c>aiflow down</c>).</summary>
    public static bool StoppedByUser() => File.Exists(Path.Combine(Home, DownMarker));

    /// <summary>
    /// Stops the service. <paramref name="markDown"/>: the user stopped it, so monitors do not start it
    /// again, and its children (reviewers) stop too; a newer service replacing it kills only the process. False: no
    /// service, or it did not stop; it then still runs (<see cref="Info"/>) and is not marked as stopped.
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

        var pid = JsonRead.Int(data["pid"]) ?? 0;
        var ok = Seams.Kill(pid, markDown);
        if (ok)
        {
            foreach (var name in new[] { "service.json", "service.lock" })
            {
                var path = Path.Combine(Home, name);
                if ((JsonRead.Int((AiflowJson.Read(path) as JsonObject)?["pid"]) ?? 0) == pid)
                {
                    File.Delete(path); // not the files of a new service
                }
            }
        }
        else if (markDown && Info() is not null)
        {
            File.Delete(Path.Combine(Home, DownMarker));
        }

        return ok;
    }

    /// <summary>The running service is older than this app (<see cref="Older"/>).</summary>
    public bool Outdated(JsonObject? data) =>
        data is not null && JsonRead.Truthy(data["version"]) && OlderService(data, Seams.OwnVersion);

    /// <summary>
    /// The service runs and is not older than this app, else it is (re)started. An explicit request of the user:
    /// removes the "stopped by the user" marker. Running: the guard of the home is held
    /// (<see cref="ServiceInstance"/>), or a service of 2.0.x holds a live <c>service.lock</c>. An older one of 2.0.x is
    /// stopped by its pid; an older one with the guard is replaced by the new service itself. The start gate keeps two
    /// clients from starting two services; the wait ends when <c>ping</c> answers.
    /// </summary>
    public JsonObject Ensure(double wait = 20)
    {
        File.Delete(Path.Combine(Home, DownMarker));
        _ping = null;
        using var gate = ServiceInstance.StartGate(Home, TimeSpan.FromSeconds(wait + 10));
        var spawned = false;
        if (!ServiceInstance.Held(Home))
        {
            var legacy = Info();
            if (legacy is not null && Outdated(legacy))
            {
                Stop(markDown: false);
                legacy = null;
            }

            if (legacy is not null)
            {
                return _ensured = WaitForLegacy(wait); // a service of 2.0.x of this version or newer: no pipe
            }

            Spawn();
            spawned = true;
        }

        var deadline = Seams.Clock.GetUtcNow().AddSeconds(wait);
        while (true)
        {
            if (ServiceInstance.Held(Home) && ServiceInstance.Ping(Home, TimeSpan.FromSeconds(1)) is { } ping)
            {
                if (!Outdated(ping))
                {
                    _ping = ping;
                    return _ensured = Running(ping);
                }

                if (!spawned)
                {
                    Spawn(); // an older service (it may answer late): the new service asks it to stop
                    spawned = true;
                }
            }

            if (Seams.Clock.GetUtcNow() >= deadline)
            {
                throw NotStarted();
            }

            Seams.Sleep(TimeSpan.FromMilliseconds(200));
        }
    }

    /// <summary>
    /// Opens the window of the service panel (or of <paramref name="url"/>), the service started when needed
    /// (<see cref="Ensure"/>): the running service opens it on a <c>show</c>, so the window is not a child of this
    /// process. A service of 2.0.x, a service in another Windows session (the window must open on this screen) or a
    /// <c>show</c> that failed: this process opens it. → how it opened; empty when the service has no panel.
    /// </summary>
    public string Show(string? url = null)
    {
        var data = _ensured ?? Ensure();
        var target = string.IsNullOrEmpty(url) ? PanelUrl(data) : url;
        if (target.Length == 0)
        {
            return string.Empty;
        }

        if (_ping is { } ping && (JsonRead.Int(ping["session"]) ?? -1) == ServiceInstance.Session())
        {
            // the service replies within ServiceHost.ShowWait, the window may still be starting
            var reply = ServiceInstance.Send(Home, new JsonObject { ["cmd"] = "show", ["url"] = target }, ShowTimeout);
            if (ServiceInstance.Ok(reply))
            {
                return JsonRead.Str(reply!["how"]);
            }
        }

        return Seams.OpenWindow(target);
    }

    /// <summary>
    /// The window of the running service of the home without a start (<c>aiflow desktop open</c>): a service with the
    /// guard, not older than <paramref name="ownVersion"/>, in this Windows session, opened it. False: start the long way.
    /// </summary>
    public static bool ShowRunning(string home, string ownVersion)
    {
        if (!ServiceInstance.Held(home) || ServiceInstance.Ping(home, TimeSpan.FromSeconds(1)) is not { } ping
            || OlderService(ping, ownVersion) || (JsonRead.Int(ping["session"]) ?? -1) != ServiceInstance.Session())
        {
            return false;
        }

        return ServiceInstance.Ok(ServiceInstance.Send(home, new JsonObject { ["cmd"] = "show" }, ShowTimeout));
    }

    // a show of a service that is busy for a moment; the service itself replies within ServiceHost.ShowWait
    private static readonly TimeSpan ShowTimeout = TimeSpan.FromSeconds(10);

    // the files of the service that answered (service.json carries panel_error), else what its answer says
    private static JsonObject Running(JsonObject ping)
    {
        if (Info() is { } info && JsonRead.Int(info["pid"]) == JsonRead.Int(ping["pid"]))
        {
            return info;
        }

        var data = new JsonObject { ["pid"] = ping["pid"]?.DeepClone(), ["version"] = ping["version"]?.DeepClone(), ["build"] = ping["build"]?.DeepClone() };
        if (Uri.TryCreate(JsonRead.AsString(ping["url"]), UriKind.Absolute, out var url))
        {
            data["port"] = url.Port;
        }

        return data;
    }

    // a service of 2.0.x: its files say when it finished its start
    private JsonObject WaitForLegacy(double wait)
    {
        var deadline = Seams.Clock.GetUtcNow().AddSeconds(wait);
        while (true)
        {
            var data = Info();
            var late = Seams.Clock.GetUtcNow() >= deadline;
            if (data is not null && JsonRead.Truthy(data["version"]) && (data.ContainsKey("port") || late))
            {
                return data; // port appears when the service finished its start (with the panel or without)
            }

            if (late)
            {
                throw NotStarted();
            }

            Seams.Sleep(TimeSpan.FromMilliseconds(200));
        }
    }

    private static AiflowError NotStarted()
    {
        var log = Path.Combine(Home, "service.log");
        return new AiflowError(Lang.L($"служба aiflow не запустилась, см. {log}", $"the aiflow service did not start, see {log}"));
    }

    /// <summary>The pid of a session monitor of an older version that holds the project, or 0.</summary>
    public static long ForeignMonitor(Store store)
    {
        var pid = new FileLock(Path.Combine(store.Runs, "monitor.lock")).Owner();
        var svc = Info();
        return pid != 0 && pid != Environment.ProcessId && (svc is null || pid != (JsonRead.Int(svc["pid"]) ?? 0)) ? pid : 0;
    }

    /// <summary>
    /// The service starts at sign-in (only a check). Windows: the <c>Run</c> value or the startup shortcut; macOS: the
    /// launch agent; elsewhere: the autostart desktop file.
    /// </summary>
    public static bool AutostartEnabled() => Desktop.Autostart.Enabled(new Desktop.DesktopPlaces());

    /// <summary>
    /// Kills a process; → true when it ended (false also when it did not run). <paramref name="tree"/> false kills only
    /// the process: its children finish without it. On Windows the tree is that of <see cref="ServiceTree"/>.
    /// </summary>
    public static bool KillProcess(long pid, bool tree)
    {
        if (!ProcessInfo.PidAlive(pid))
        {
            return false;
        }

        try
        {
            using var process = Process.GetProcessById((int)pid);
            if (tree && OperatingSystem.IsWindows())
            {
                ServiceTree.Kill(process);
            }
            else
            {
                process.Kill(entireProcessTree: tree);
            }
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

    /// <summary>Edge or Chrome for an app window (the command before its arguments), or null.</summary>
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
    /// The desktop shell installed with the app: <c>desktop\aiflow-desktop.exe</c> in <paramref name="baseDir"/> (the
    /// folder of the running executable by default), or null. A local build and Linux have none.
    /// </summary>
    public static string? DesktopShell(string? baseDir = null)
    {
        var path = Path.Combine(baseDir ?? AppContext.BaseDirectory, "desktop", "aiflow-desktop.exe");
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// Opens the panel: the desktop shell of aiflow, else the installed app (PWA) through its Start menu shortcut, else
    /// the panel in an app window of Edge or Chrome, else in the default browser; → how it opened. An address with
    /// <c>#…</c> (<c>#open=…</c>) goes to the shell but not to the app: its shortcut does not pass the address.
    /// <paramref name="installedApp"/> gives the shortcut, <paramref name="shellOpen"/> opens a file or an address,
    /// <paramref name="browser"/> finds the browser of the app window (<see cref="Browser"/> by default),
    /// <paramref name="desktop"/> finds the shell (none by default), <paramref name="aiflowExe"/> is the executable the
    /// shell runs again when it is started without an address, <paramref name="start"/> starts a command line (a test
    /// gives its own); a shell that does not start falls back to the rest without a word. <paramref name="startShell"/>
    /// starts the shell outside the process tree of the caller (the WMI start of Windows): <c>aiflow down</c> kills the
    /// tree of the service, the window stays; when it does not start the shell, <paramref name="start"/> does.
    /// <paramref name="signIn"/> makes the sign-in link of an address (<see cref="SignInLink"/>) for a browser; the shell
    /// gets the address as it is and asks the service for the link itself. A ready sign-in link goes on unchanged, and not
    /// to the app.
    /// </summary>
    public static string OpenWindow(string url, Func<string?> installedApp, Func<string, bool> shellOpen,
        Func<List<string>?>? browser = null, Func<string?>? desktop = null, string? aiflowExe = null,
        Func<List<string>, bool>? start = null, Func<List<string>, bool>? startShell = null, Func<string, string>? signIn = null)
    {
        start ??= StartCommand;
        if (desktop?.Invoke() is { } shell)
        {
            List<string> command = [shell, $"--url={url}"];
            if (!string.IsNullOrEmpty(aiflowExe))
            {
                command.Add($"--aiflow-exe={aiflowExe}");
            }

            command.Add($"--home={Home}");
            if ((startShell?.Invoke(command) ?? false) || start(command))
            {
                return Lang.L("окно aiflow", "the aiflow window");
            }
        }

        if (!url.Contains('#', StringComparison.Ordinal) && !PanelSignIn.IsLink(url) && installedApp() is { } app && shellOpen(app))
        {
            return Lang.L("приложение aiflow", "the aiflow app");
        }

        url = signIn?.Invoke(url) ?? url;
        if ((browser ?? Browser)() is { } browserCommand && start([.. browserCommand, $"--app={url}", "--window-size=1320,900"]))
        {
            return Lang.L("окно приложения", "an app window");
        }

        // not the program of the BROWSER variable: in a session of Claude Code it is `true`
        shellOpen(url);
        return Lang.L("браузер", "the browser");
    }

    /// <summary>
    /// The one-time sign-in link of the panel page of the running service (<c>/</c>, with or without <c>#…</c>); any other
    /// address comes back unchanged. Never logged.
    /// </summary>
    public static string SignInLink(string url)
    {
        var panel = PanelUrl(Info());
        return Uri.TryCreate(url, UriKind.Absolute, out var given) && Uri.TryCreate(panel, UriKind.Absolute, out var own) && given.Port == own.Port
            ? new PanelSignIn(ServiceClient.PanelToken()).Link(url)
            : url;
    }

    /// <summary>
    /// The Windows command line of a program and its arguments, each in quotes by the rules of <c>CommandLineToArgvW</c>
    /// (the backslashes before a quote doubled): what a WMI start passes to the program as it is.
    /// </summary>
    public static string CommandLine(IEnumerable<string> command) => string.Join(' ', command.Select(Quote));

    private static string Quote(string arg)
    {
        var quoted = new System.Text.StringBuilder("\"");
        var slashes = 0;
        foreach (var ch in arg)
        {
            if (ch == '\\')
            {
                slashes++;
                continue;
            }

            quoted.Append('\\', ch == '"' ? (slashes * 2) + 1 : slashes).Append(ch);
            slashes = 0;
        }

        return quoted.Append('\\', slashes * 2).Append('"').ToString();
    }

    private static bool StartCommand(List<string> command)
    {
        try
        {
            var info = new ProcessStartInfo(command[0]) { UseShellExecute = false };
            foreach (var arg in command.Skip(1))
            {
                info.ArgumentList.Add(arg);
            }

            Process.Start(info)?.Dispose();
            return true;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return false; // the program did not start: the next way
        }
    }
}
