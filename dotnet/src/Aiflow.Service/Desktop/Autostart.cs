using System.Collections;
using System.Security;
using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;

namespace Aiflow.Service.Desktop;

/// <summary>
/// Where the start of the service lives on this machine: the home, the user folders, the registry keys (Windows), the
/// Python of the launchers and how programs run. The defaults are the real ones; tests give temporary folders, a test
/// registry key and fakes, so no test touches the autostart of the machine.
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

    /// <summary>The Python of the launchers (<see cref="PythonLauncher.Current"/>), or null.</summary>
    public Func<string?> Python { get; init; } = PythonLauncher.Current;

    /// <summary>The plugin root whose scripts the launchers fall back to; null: none.</summary>
    public string? PluginRoot { get; init; } =
        BuildInfo.FindPluginRoot(Environment.GetEnvironmentVariable(BuildInfo.PluginRootVariable), AppContext.BaseDirectory);

    /// <summary><c>shutil.which</c>: PowerShell.</summary>
    public Func<string, string?> Which { get; init; } = ProcessRunner.Which;

    /// <summary>Runs PowerShell (the startup shortcut, the WMI start).</summary>
    public RunProcess Run { get; init; } = ProcessRunner.Default;

    /// <summary>The environment whose PATH the launcher carries (<c>claude_env()</c>).</summary>
    public Func<IReadOnlyDictionary<string, string>> LauncherEnv { get; init; } = () => ClaudeEnv.Env();

    /// <summary><c>os.environ["PATH"]</c> of this process (<c>cli_on_path</c>).</summary>
    public Func<string?> PathVariable { get; init; } = () => Environment.GetEnvironmentVariable("PATH");

    /// <summary>Tells the open programs that the user environment changed (<c>WM_SETTINGCHANGE</c>).</summary>
    public Action BroadcastEnvironment { get; init; } = TerminalCommand.Broadcast;

    /// <summary>The platform is Windows.</summary>
    public bool Windows => Platform == "windows";

    /// <summary>The Python of the launchers, or the error that names it.</summary>
    public string NeedPython() => Python() ?? throw PythonLauncher.Missing();
}

/// <summary>
/// The launchers in the home and the start of the service at sign-in (<c>_write_launcher</c>, <c>STARTUP_LNK</c>,
/// <c>_write_startup_lnk</c>, <c>_remember_autostart</c>, <c>autostart</c>, <c>autostart_missing</c>,
/// <c>refresh_launchers</c>, <c>heal_autostart</c>, <c>autostart_enabled</c>, <c>_spawn_wmi</c> of
/// <c>aiflow_service.py</c>; <c>write_launcher</c>, <c>desktop_entry</c> of <c>aiflow_mcp.py</c>). The launchers come
/// from the templates in <c>lib/</c> of the plugin, which Python reads too: both write the same file.
/// </summary>
public static class Autostart
{
    /// <summary><c>STARTUP_LNK</c>: not <c>aiflow.lnk</c>, the name of the shortcut of the installed app.</summary>
    public const string StartupLnkName = "aiflow service.lnk";

    /// <summary>The launcher of the autostart, the addresses and the terminal command.</summary>
    public const string LauncherName = "launcher.py";

    /// <summary>The launcher of the MCP server of the Claude app.</summary>
    public const string McpLauncherName = "mcp_launcher.py";

    /// <summary>The template of a launcher (<c>launcher.py.tmpl</c>, <c>mcp_launcher.py.tmpl</c>) with LF line ends.</summary>
    public static string Template(string name)
    {
        using var stream = typeof(Autostart).Assembly.GetManifestResourceStream("launchers/" + name)
            ?? throw new InvalidOperationException($"Embedded launcher template '{name}' is missing.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    /// <summary>
    /// <c>_write_launcher</c>: <c>~/.aiflow/launcher.py</c> for the plugin root: the folder of the installs, this
    /// install's <c>scripts/aiflow.py</c> as the fallback and the PATH of the Claude environment.
    /// </summary>
    public static string WriteLauncher(DesktopPlaces p)
    {
        var root = Root(p);
        var env = p.LauncherEnv();
        var path = ClaudeEnv.DedupePath(env.FirstOrDefault(kv => string.Equals(kv.Key, "PATH", StringComparison.OrdinalIgnoreCase)).Value ?? "");
        return Write(p, LauncherName, PythonLauncher.Format(Template("launcher.py.tmpl"), new Dictionary<string, string>
        {
            ["cache"] = Path.GetDirectoryName(root) ?? root,
            ["fallback"] = Path.Combine(root, "scripts", "aiflow.py"),
            ["path"] = path,
        }));
    }

    /// <summary><c>write_launcher</c> of <c>aiflow_mcp.py</c>: <c>~/.aiflow/mcp_launcher.py</c> with a constant address.</summary>
    public static string WriteMcpLauncher(DesktopPlaces p)
    {
        var root = Root(p);
        return Write(p, McpLauncherName, PythonLauncher.Format(Template("mcp_launcher.py.tmpl"), new Dictionary<string, string>
        {
            ["cache"] = Path.GetDirectoryName(root) ?? root,
            ["fallback"] = Path.Combine(root, "scripts", "aiflow_mcp.py"),
        }));
    }

    /// <summary><c>desktop_entry</c>: the entry of <c>mcpServers</c> in <c>claude_desktop_config.json</c>.</summary>
    public static JsonObject DesktopEntry(DesktopPlaces p)
    {
        var python = PythonLauncher.Console(p.NeedPython());
        return new JsonObject { ["command"] = python, ["args"] = new JsonArray("-X", "utf8", WriteMcpLauncher(p)) };
    }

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
    /// the startup shortcut, both (other programs removed the <c>Run</c> value at sign-in); macOS: a launch agent;
    /// elsewhere: an autostart desktop file. Each runs <c>launcher.py</c> with Python.
    /// </summary>
    public static string Enable(DesktopPlaces p, bool enable)
    {
        var python = enable ? p.NeedPython() : null;
        var launcher = enable ? WriteLauncher(p) : Path.Combine(p.Home(), LauncherName);
        Remember(p, enable);
        if (p.Windows)
        {
            SetRunValue(p, enable ? $"\"{PythonLauncher.Windowless(python!, windows: true)}\" \"{launcher}\"" : null);
            if (enable)
            {
                WriteStartupLnk(p, launcher, PythonLauncher.Windowless(python!, windows: true));
            }
            else
            {
                File.Delete(StartupLnk(p));
            }

            return $@"HKCU\{p.RunKey} → aiflow; {StartupLnk(p)}";
        }

        if (p.Platform == "macos")
        {
            var plist = Plist(p);
            if (enable)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(plist)!);
                File.WriteAllText(plist, $"""
                    <?xml version="1.0" encoding="UTF-8"?>
                    <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
                    <plist version="1.0"><dict>
                    <key>Label</key><string>dev.aiflow.service</string>
                    <key>ProgramArguments</key><array><string>{XmlEscape(python!)}</string><string>{XmlEscape(launcher)}</string></array>
                    <key>RunAtLoad</key><true/>
                    </dict></plist>

                    """.Replace("\r\n", "\n", StringComparison.Ordinal), new UTF8Encoding(false));
            }
            else
            {
                File.Delete(plist);
            }

            return plist;
        }

        var desktop = DesktopFile(p);
        if (enable)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(desktop)!);
            File.WriteAllText(desktop,
                $"[Desktop Entry]\nType=Application\nName=aiflow\nExec={DesktopQuote(python!)} {DesktopQuote(launcher)}\n"
                + "X-GNOME-Autostart-enabled=true\nNoDisplay=true\n", new UTF8Encoding(false));
        }
        else
        {
            File.Delete(desktop);
        }

        return desktop;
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

    /// <summary><c>autostart_enabled</c>: the service starts at sign-in.</summary>
    public static bool Enabled(DesktopPlaces p)
    {
        if (p.Windows)
        {
            return RunValue(p) is not null || File.Exists(StartupLnk(p));
        }

        return File.Exists(p.Platform == "macos" ? Plist(p) : DesktopFile(p));
    }

    /// <summary>
    /// <c>refresh_launchers</c>: at the start of the service, the launchers of the home that exist are rewritten when
    /// their template changed (they are outside the plugin and do not update themselves). Only for an install in the
    /// plugin cache; → the names of those rewritten.
    /// </summary>
    public static List<string> RefreshLaunchers(DesktopPlaces p)
    {
        var done = new List<string>();
        if (p.PluginRoot is not { } root || !BuildInfo.InPluginCache(root))
        {
            return done;
        }

        foreach (var (name, write) in new (string, Func<DesktopPlaces, string>)[] { (LauncherName, WriteLauncher), (McpLauncherName, WriteMcpLauncher) })
        {
            var path = Path.Combine(p.Home(), name);
            if (!File.Exists(path))
            {
                continue;
            }

            var old = File.ReadAllText(path, Encoding.UTF8);
            if (File.ReadAllText(write(p), Encoding.UTF8) != old)
            {
                done.Add(name);
            }
        }

        return done;
    }

    /// <summary>
    /// <c>heal_autostart</c>: the user turned the autostart on (<c>autostart: true</c> in <c>config.json</c>) and a part
    /// of it is gone: it comes back. An autostart from before the choice was written is remembered as on. → the line of
    /// the log, or empty.
    /// </summary>
    public static string Heal(DesktopPlaces p)
    {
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

        if (!on || Missing(p) is not { Count: > 0 } missing)
        {
            return string.Empty;
        }

        Enable(p, true);
        return "автозапуск восстановлен, не было: " + string.Join(", ", missing);
    }

    /// <summary>
    /// <c>_spawn_wmi</c>: Windows: starts the launcher through WMI (<c>Win32_Process.Create</c>): the WMI service creates
    /// the process, so it is not in the job object of the caller (the Claude app keeps its sessions in one, and a service
    /// started from there died with the app). WMI passes no environment: the launcher carries PATH, and the engine is the
    /// one of <c>config.json</c>, so an engine chosen only by <c>AIFLOW_ENGINE</c> does not go this way. False: not started.
    /// </summary>
    public static bool SpawnWmi(DesktopPlaces p)
    {
        // a home other than ~/.aiflow (AIFLOW_HOME) would be lost on the way: the process of WMI starts without the environment
        if (ConfiguredEngine(p) == "python" || !SameFolder(p.Home(), Path.Combine(p.UserHome, ".aiflow"))
            || (p.Which("powershell.exe") ?? p.Which("powershell")) is not { } ps
            || p.Python() is not { } python)
        {
            return false;
        }

        try
        {
            var launcher = WriteLauncher(p);
            var env = Environ();
            env["AIFLOW_SPAWN_CMD"] = $"\"{PythonLauncher.Windowless(python, windows: true)}\" \"{launcher}\"";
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

    private static bool SameFolder(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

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
    private static void WriteStartupLnk(DesktopPlaces p, string launcher, string pythonw)
    {
        var ps = p.Which("powershell.exe") ?? p.Which("powershell") ?? throw new IOException("powershell.exe not found");
        var lnk = StartupLnk(p);
        Directory.CreateDirectory(Path.GetDirectoryName(lnk)!);
        var env = Environ();
        env["AIFLOW_LNK"] = lnk;
        env["AIFLOW_LNK_TARGET"] = pythonw;
        env["AIFLOW_LNK_ARGS"] = $"\"{launcher}\"";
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

    private static string Root(DesktopPlaces p) => p.PluginRoot is { } root
        ? Path.GetFullPath(root)
        : throw new AiflowError(Lang.L("не найдена папка плагина aiflow", "the aiflow plugin folder is not found"));

    private static string Write(DesktopPlaces p, string name, string text)
    {
        Directory.CreateDirectory(p.Home());
        var path = Path.Combine(p.Home(), name);
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return path;
    }

    private static string Plist(DesktopPlaces p) => Path.Combine(p.UserHome, "Library", "LaunchAgents", "dev.aiflow.service.plist");

    private static string DesktopFile(DesktopPlaces p) => Path.Combine(p.UserHome, ".config", "autostart", "aiflow.desktop");

    // "engine" of config.json in the home (what the launcher reads when WMI starts it without an environment): only an
    // explicit "python" is python, a missing or unknown value is dotnet
    private static string ConfiguredEngine(DesktopPlaces p) =>
        (PyJson.Read(Path.Combine(p.Home(), "config.json")) as JsonObject)?["engine"] is JsonValue v && v.TryGetValue<string>(out var s)
            && s == "python"
            ? "python"
            : "dotnet";

    private static Dictionary<string, string> Environ()
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            env[(string)entry.Key] = entry.Value as string ?? string.Empty;
        }

        return env;
    }

    // xml.sax.saxutils.escape
    private static string XmlEscape(string s) =>
        s.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal);

    // the quotes of the Desktop Entry specification
    private static string DesktopQuote(string s) =>
        "\"" + s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("`", "\\`", StringComparison.Ordinal).Replace("$", "\\$", StringComparison.Ordinal) + "\"";
}
