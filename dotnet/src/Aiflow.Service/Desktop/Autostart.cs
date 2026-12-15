using System.Collections;
using System.Security;
using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Service.Desktop;

/// <summary>
/// Where the start of the service lives on this machine: the home, the user folders, the registry keys (Windows) and
/// how programs run. The defaults are the real ones; tests give temporary folders, a test registry key and fakes, so no
/// test touches the autostart of the machine.
/// </summary>
public sealed record DesktopPlaces
{
    /// <summary><c>RUN_KEY</c>: the autostart programs of the user in <c>HKCU</c>.</summary>
    public const string WindowsRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>The operating system: <c>windows</c>, <c>macos</c> or <c>linux</c>.</summary>
    public string Platform { get; init; } = Launcher.CurrentPlatform;

    /// <summary>The aiflow home (<c>~/.aiflow</c>).</summary>
    public Func<string> Home { get; init; } = ServiceClient.Home;

    /// <summary>The home folder of the user (<c>Path.home()</c>).</summary>
    public string UserHome { get; init; } = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>The Start menu programs folder of the user (Windows): its <c>Startup</c> holds the shortcut.</summary>
    public Func<string> Programs { get; init; } = Tray.Programs;

    /// <summary>The key of the autostart programs under <c>HKCU</c>.</summary>
    public string RunKey { get; init; } = WindowsRunKey;

    /// <summary>The key of the <c>aiflow://</c> scheme under <c>HKCU</c>.</summary>
    public string ProtocolKey { get; init; } = PanelLinks.ProtocolKey;

    /// <summary>The key of the user environment under <c>HKCU</c> (its <c>Path</c>).</summary>
    public string EnvironmentKey { get; init; } = "Environment";

    /// <summary>The plugin root that the entries name; null: none.</summary>
    public string? PluginRoot { get; init; } =
        BuildInfo.FindPluginRoot(Environment.GetEnvironmentVariable(BuildInfo.PluginRootVariable), AppContext.BaseDirectory);

    /// <summary><c>shutil.which</c>: PowerShell.</summary>
    public Func<string, string?> Which { get; init; } = ProcessRunner.Which;

    /// <summary>Runs PowerShell (the startup shortcut, the WMI start).</summary>
    public RunProcess Run { get; init; } = ProcessRunner.Default;

    /// <summary><c>os.environ["PATH"]</c> of this process (<c>cli_on_path</c>).</summary>
    public Func<string?> PathVariable { get; init; } = () => Environment.GetEnvironmentVariable("PATH");

    /// <summary><c>os.environ.get</c>: <c>AIFLOW_HOME</c> of the WMI rule.</summary>
    public Func<string, string?> Variable { get; init; } = Environment.GetEnvironmentVariable;

    /// <summary>Tells the open programs that the user environment changed (<c>WM_SETTINGCHANGE</c>).</summary>
    public Action BroadcastEnvironment { get; init; } = TerminalCommand.Broadcast;

    /// <summary>The .NET binary that the entries run (this executable), or null.</summary>
    public Func<string?> Exe { get; init; } = () => Environment.ProcessPath;

    /// <summary>Windows: <c>conhost.exe</c> that starts the binary without a window (<see cref="DesktopCommands.Conhost"/>), or null.</summary>
    public Func<string?> Conhost { get; init; } = DesktopCommands.Conhost;

    /// <summary>The platform is Windows.</summary>
    public bool Windows => Platform == "windows";

    /// <summary>The binary the entries run: this executable outside macOS; null on macOS (no binary is released for it).</summary>
    public string? Binary() => DesktopCommands.UsesBinary(Platform) ? Exe() : null;

    /// <summary>The binary the entries run, or the error that says why there is none.</summary>
    public string NeedBinary() => Binary() ?? throw new AiflowError(Platform == "macos"
        ? Lang.L("нет сборки .NET для macOS", "no .NET build for macOS")
        : Lang.L("не найден исполняемый файл aiflow", "the aiflow executable is not found"));
}

/// <summary>
/// The start of the service at sign-in (<c>STARTUP_LNK</c>, <c>_write_startup_lnk</c>, <c>_remember_autostart</c>,
/// <c>autostart</c>, <c>autostart_missing</c>, <c>heal_autostart</c>, <c>autostart_enabled</c>, <c>_spawn_wmi</c>) and
/// the MCP entry of the Claude app. Every entry runs the binary with <c>desktop … &lt;mode&gt;</c>.
/// </summary>
public static class Autostart
{
    /// <summary><c>STARTUP_LNK</c>: not <c>aiflow.lnk</c>, the name of the shortcut of the installed app.</summary>
    public const string StartupLnkName = "aiflow service.lnk";

    /// <summary>
    /// <c>desktop_entry</c>: the entry of <c>mcpServers</c> in <c>claude_desktop_config.json</c>: the binary with
    /// <c>desktop … mcp</c>.
    /// </summary>
    public static JsonObject DesktopEntry(DesktopPlaces p) => new()
    {
        ["command"] = p.NeedBinary(),
        ["args"] = new JsonArray([.. DesktopCommands.Args(Root(p), "mcp").Select(a => (JsonNode?)a)]),
    };

    /// <summary><c>startup_lnk</c>: the autostart shortcut in the <c>Startup</c> folder of the user (Windows).</summary>
    public static string StartupLnk(DesktopPlaces p) => Path.Combine(p.Programs(), "Startup", StartupLnkName);

    /// <summary><c>_remember_autostart</c>: the choice of the user in <c>config.json</c> of the home.</summary>
    public static void Remember(DesktopPlaces p, bool enable)
    {
        var path = Path.Combine(p.Home(), "config.json");
        var file = PyJson.Read(path);
        if (file is not null and not JsonObject)
        {
            return;
        }

        var cfg = file as JsonObject ?? [];
        if (cfg["autostart"] is JsonValue v && v.TryGetValue<bool>(out var given) && given == enable)
        {
            return;
        }

        cfg["autostart"] = enable;
        try
        {
            Directory.CreateDirectory(p.Home());
            PyJson.Write(path, cfg);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // not remembered: the service does not bring it back
        }
    }

    /// <summary>
    /// <c>autostart</c>: starts (or no longer starts) the service at sign-in; → where. Windows: the <c>Run</c> value and
    /// the startup shortcut, both (other programs removed the <c>Run</c> value at sign-in); Linux: an autostart desktop
    /// file. Each runs the binary with <c>desktop … service</c> (on Windows through <c>conhost --headless</c>: no
    /// window). macOS has no binary: an error.
    /// </summary>
    public static string Enable(DesktopPlaces p, bool enable)
    {
        if (p.Platform == "macos")
        {
            p.NeedBinary();
        }

        var exe = enable ? p.NeedBinary() : null;
        Remember(p, enable);
        if (p.Windows)
        {
            SetRunValue(p, exe is not null ? ExpectedRunValue(p, exe) : null);
            if (exe is not null)
            {
                // the shortcut: the first program of the Run value as the target, the rest as its arguments
                var conhost = p.Conhost();
                var plain = DesktopCommands.ServiceLine(null, exe, Root(p));
                var (target, arguments) = conhost is null ? (exe, plain[(exe.Length + 3)..]) : (conhost, "--headless " + plain);
                WriteStartupLnk(p, arguments, target);
            }
            else
            {
                File.Delete(StartupLnk(p));
            }

            return $@"HKCU\{p.RunKey} → aiflow; {StartupLnk(p)}";
        }

        var desktop = DesktopFile(p);
        if (exe is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(desktop)!);
            File.WriteAllText(desktop, DesktopFileText(p, exe), new UTF8Encoding(false));
        }
        else
        {
            File.Delete(desktop);
        }

        return desktop;
    }

    /// <summary>
    /// The parts of the autostart that are there but run another command than the one written now (Windows: the
    /// <c>Run</c> value; Linux: the desktop file; the startup shortcut is not read back): an entry of an earlier
    /// install, an old binary path after an update. Empty when the expected command cannot be built (no binary, no
    /// plugin root).
    /// </summary>
    public static List<string> Stale(DesktopPlaces p)
    {
        if (p.Binary() is not { } exe)
        {
            return [];
        }

        string expected;
        try
        {
            expected = p.Windows ? ExpectedRunValue(p, exe) : DesktopFileText(p, exe);
        }
        catch (AiflowError)
        {
            return [];
        }

        if (p.Windows)
        {
            return RunValue(p) is { } value && value != expected ? [@"HKCU\" + p.RunKey] : [];
        }

        var desktop = DesktopFile(p);
        return File.Exists(desktop) && File.ReadAllText(desktop, Encoding.UTF8) != expected ? [desktop] : [];
    }

    /// <summary><c>autostart_missing</c>: the parts of the autostart that are not there.</summary>
    public static List<string> Missing(DesktopPlaces p)
    {
        if (!p.Windows)
        {
            return Enabled(p) ? [] : ["autostart"];
        }

        var missing = new List<string>();
        if (RunValue(p) is null)
        {
            missing.Add(@"HKCU\" + p.RunKey);
        }

        if (!File.Exists(StartupLnk(p)))
        {
            missing.Add(StartupLnk(p));
        }

        return missing;
    }

    /// <summary><c>autostart_enabled</c>: the service starts at sign-in (never on macOS).</summary>
    public static bool Enabled(DesktopPlaces p)
    {
        if (p.Windows)
        {
            return RunValue(p) is not null || File.Exists(StartupLnk(p));
        }

        return p.Platform != "macos" && File.Exists(DesktopFile(p));
    }

    /// <summary>
    /// <c>refresh_launchers</c>: at the start of the service, the terminal command of <c>aiflow app</c> is rewritten
    /// when it runs another command than the one written now. Only for an install in the plugin cache; → the names of
    /// those rewritten.
    /// </summary>
    public static List<string> RefreshLaunchers(DesktopPlaces p)
    {
        var done = new List<string>();
        if (p.PluginRoot is not { } root || !BuildInfo.InPluginCache(root))
        {
            return done;
        }

        if (TerminalCommand.Refresh(p) is { } wrapper)
        {
            done.Add(Path.GetFileName(wrapper));
        }

        return done;
    }

    /// <summary>
    /// <c>heal_autostart</c>: the user turned the autostart on (<c>autostart: true</c> in <c>config.json</c>) and a part
    /// of it is gone: it comes back. An autostart from before the choice was written is remembered as on. → the line of
    /// the log, or empty. Nothing on macOS, which has no autostart.
    /// </summary>
    public static string Heal(DesktopPlaces p)
    {
        if (p.Binary() is null)
        {
            return string.Empty;
        }

        var cfg = PyJson.Read(Path.Combine(p.Home(), "config.json"));
        if (cfg is not null and not JsonObject)
        {
            return string.Empty;
        }

        var want = (cfg as JsonObject)?["autostart"];
        var on = want is JsonValue v && v.TryGetValue<bool>(out var b) && b;
        if (want is null && Enabled(p))
        {
            on = true;
            Remember(p, true);
        }

        if (!on)
        {
            return string.Empty;
        }

        if (Missing(p) is { Count: > 0 } missing)
        {
            Enable(p, true);
            return "автозапуск восстановлен, не было: " + string.Join(", ", missing);
        }

        if (Stale(p) is { Count: > 0 } stale)
        {
            Enable(p, true);
            return "автозапуск обновлён: " + string.Join(", ", stale);
        }

        return string.Empty;
    }

    /// <summary>
    /// <c>_spawn_wmi</c>: Windows: starts the service through WMI (<c>Win32_Process.Create</c>): the WMI service creates
    /// the process, so it is not in the job object of the caller (the Claude app keeps its sessions in one, and a service
    /// started from there died with the app). WMI passes no environment: with <c>AIFLOW_HOME</c> set this way is not
    /// taken, because the service would lose that home. False: not started.
    /// </summary>
    public static bool SpawnWmi(DesktopPlaces p)
    {
        if (!string.IsNullOrEmpty(p.Variable("AIFLOW_HOME")) || (p.Which("powershell.exe") ?? p.Which("powershell")) is not { } ps
            || p.Binary() is not { } exe)
        {
            return false;
        }

        try
        {
            var env = Environ();
            env["AIFLOW_SPAWN_CMD"] = DesktopCommands.ServiceLine(p.Conhost(), exe, Root(p));
            env["AIFLOW_SPAWN_CWD"] = p.Home();
            const string script = "$r = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments "
                + "@{CommandLine=$env:AIFLOW_SPAWN_CMD; CurrentDirectory=$env:AIFLOW_SPAWN_CWD}; exit [int]$r.ReturnValue";
            return p.Run([ps, "-NoProfile", "-NonInteractive", "-Command", script], null, 40, env).ExitCode == 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or AiflowError or RunTimeoutException
            or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>The value <c>aiflow</c> of the <c>Run</c> key, or null (Windows).</summary>
    public static string? RunValue(DesktopPlaces p)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(p.RunKey);
            return key?.GetValue("aiflow") is { } value ? Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }

    private static void SetRunValue(DesktopPlaces p, string? value)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("the Run key is Windows only");
        }

        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(p.RunKey);
        if (value is not null)
        {
            key.SetValue("aiflow", value, Microsoft.Win32.RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue("aiflow", throwOnMissingValue: false);
        }
    }

    // _write_startup_lnk: the shortcut through WScript.Shell; the values go through the environment, not the command text
    private static void WriteStartupLnk(DesktopPlaces p, string arguments, string target)
    {
        var ps = p.Which("powershell.exe") ?? p.Which("powershell") ?? throw new IOException("powershell.exe not found");
        var lnk = StartupLnk(p);
        Directory.CreateDirectory(Path.GetDirectoryName(lnk)!);
        var env = Environ();
        env["AIFLOW_LNK"] = lnk;
        env["AIFLOW_LNK_TARGET"] = target;
        env["AIFLOW_LNK_ARGS"] = arguments;
        env["AIFLOW_LNK_DIR"] = p.Home();
        const string script = "$s = (New-Object -ComObject WScript.Shell).CreateShortcut($env:AIFLOW_LNK); "
            + "$s.TargetPath = $env:AIFLOW_LNK_TARGET; $s.Arguments = $env:AIFLOW_LNK_ARGS; "
            + "$s.WorkingDirectory = $env:AIFLOW_LNK_DIR; $s.Description = 'aiflow service'; $s.Save()";
        var result = p.Run([ps, "-NoProfile", "-NonInteractive", "-Command", script], null, 40, env);
        if (result.ExitCode != 0 || !File.Exists(lnk))
        {
            var text = (result.Stderr.Length > 0 ? result.Stderr : result.Stdout).Trim();
            throw new IOException(text.Length > 0 ? text[..Math.Min(300, text.Length)] : $"powershell exit {result.ExitCode}");
        }
    }

    // the Run value: the binary, through conhost when there is one
    private static string ExpectedRunValue(DesktopPlaces p, string exe) => DesktopCommands.ServiceLine(p.Conhost(), exe, Root(p));

    // the autostart desktop file of Linux
    private static string DesktopFileText(DesktopPlaces p, string exe)
    {
        var exec = $"{DesktopQuote(exe)} {DesktopCommands.Verb} --cache {DesktopQuote(DesktopCommands.Cache(Root(p)))} "
            + $"--root {DesktopQuote(DesktopCommands.Root(Root(p)))} service";
        return $"[Desktop Entry]\nType=Application\nName=aiflow\nExec={exec}\nX-GNOME-Autostart-enabled=true\nNoDisplay=true\n";
    }

    private static string Root(DesktopPlaces p) => p.PluginRoot is { } root
        ? Path.GetFullPath(root)
        : throw new AiflowError(Lang.L("не найдена папка плагина aiflow", "the aiflow plugin folder is not found"));

    private static string DesktopFile(DesktopPlaces p) => Path.Combine(p.UserHome, ".config", "autostart", "aiflow.desktop");

    private static Dictionary<string, string> Environ()
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            env[(string)entry.Key] = entry.Value as string ?? string.Empty;
        }

        return env;
    }

    // the quotes of the Desktop Entry specification
    private static string DesktopQuote(string s) =>
        "\"" + s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("`", "\\`", StringComparison.Ordinal).Replace("$", "\\$", StringComparison.Ordinal) + "\"";
}
