using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Aiflow.Service.Desktop;

/// <summary>
/// The <c>aiflow</c> command of an ordinary terminal (<c>CLI_MARK</c>, <c>cli_path</c>, <c>install_cli</c>,
/// <c>cli_on_path</c>, <c>_user_path</c> of <c>aiflow_service.py</c>): the command of the plugin <c>bin</c> is on PATH
/// only inside Claude Code sessions. The wrapper goes through <c>launcher.py</c>, as the autostart does: the newest
/// plugin version without a new wrapper.
/// </summary>
public static class TerminalCommand
{
    /// <summary><c>CLI_MARK</c>: the wrapper written by <c>aiflow app</c>; only it is removed by <c>aiflow app --remove</c>.</summary>
    public const string CliMark = "aiflow app";

    /// <summary><c>cli_path</c>: Windows: a folder of the home on the PATH of the user; elsewhere <c>~/.local/bin</c>.</summary>
    public static string CliPath(DesktopPlaces p) => p.Windows
        ? Path.Combine(p.Home(), "bin", "aiflow.cmd")
        : Path.Combine(p.UserHome, ".local", "bin", "aiflow");

    /// <summary>
    /// <c>install_cli</c>: writes (or removes) the wrapper; a command <c>aiflow</c> of someone else stays. → the path when
    /// something changed, else null.
    /// </summary>
    public static string? Install(DesktopPlaces p, bool enable)
    {
        var path = CliPath(p);
        var ours = File.Exists(path) && File.ReadAllText(path, Encoding.UTF8).Contains(CliMark, StringComparison.Ordinal);
        if (!enable)
        {
            if (ours)
            {
                File.Delete(path);
            }

            if (p.Windows)
            {
                UserPath(p, Path.GetDirectoryName(path)!, add: false);
            }

            return ours ? path : null;
        }

        if ((File.Exists(path) || Directory.Exists(path)) && !ours)
        {
            return null;
        }

        var python = PythonLauncherConsole(p);
        var launcher = Autostart.WriteLauncher(p);
        var text = p.Windows
            ? $"@echo off\r\nrem {CliMark}: aiflow from the newest installed plugin version\r\n\"{python}\" \"{launcher}\" cli %*\r\nexit /b %ERRORLEVEL%\r\n"
            : $"#!/bin/sh\n# {CliMark}: aiflow from the newest installed plugin version\nexec {ShQuote(python)} {ShQuote(launcher)} cli \"$@\"\n";
        var changed = !ours || File.ReadAllText(path, Encoding.UTF8) != text;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (changed)
        {
            File.WriteAllText(path, text, new UTF8Encoding(false));
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, (UnixFileMode)0b111_101_101); // 0755
            }
        }

        if (p.Windows && UserPath(p, Path.GetDirectoryName(path)!, add: true))
        {
            changed = true;
        }

        return changed ? path : null;
    }

    /// <summary><c>cli_on_path</c>: the folder of the wrapper is on the PATH of this process.</summary>
    public static bool CliOnPath(DesktopPlaces p)
    {
        var folder = NormCase(p, Path.GetDirectoryName(CliPath(p))!);
        return (p.PathVariable() ?? string.Empty).Split(Path.PathSeparator)
            .Any(part => part.Length > 0 && NormCase(p, part.TrimEnd('\\', '/')) == folder);
    }

    /// <summary>
    /// <c>_user_path</c>: Windows: <paramref name="folder"/> in the PATH of the user (<c>HKCU\Environment</c>), its kind
    /// of value kept; true: PATH changed. New terminals see it at once (<c>WM_SETTINGCHANGE</c>), open ones after a restart.
    /// </summary>
    public static bool UserPath(DesktopPlaces p, string folder, bool add)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("the user PATH in the registry is Windows only");
        }

        using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(p.EnvironmentKey))
        {
            var value = key.GetValue("Path", null, Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames);
            var kind = value is null ? Microsoft.Win32.RegistryValueKind.ExpandString : key.GetValueKind("Path");
            var parts = (value as string ?? string.Empty).Split(';').Where(x => x.Length > 0).ToList();
            var target = NormCase(p, folder);
            var same = parts.Where(x => NormCase(p, Environment.ExpandEnvironmentVariables(x).TrimEnd('\\')) == target).ToList();
            if (add == (same.Count > 0))
            {
                return false;
            }

            parts = add ? [.. parts, folder] : [.. parts.Where(x => !same.Contains(x))];
            key.SetValue("Path", string.Join(';', parts), kind);
        }

        p.BroadcastEnvironment();
        return true;
    }

    /// <summary>Tells the open windows that the environment of the user changed; no-op outside Windows.</summary>
    public static void Broadcast()
    {
        if (OperatingSystem.IsWindows())
        {
            Native.SendMessageTimeoutW(0xFFFF, 0x001A, 0, "Environment", 0x0002, 5000, out _);
        }
    }

    private static string PythonLauncherConsole(DesktopPlaces p) => Aiflow.Core.PythonLauncher.Console(p.NeedPython());

    // os.path.normcase: Windows compares in lower case with backslashes
    private static string NormCase(DesktopPlaces p, string path) =>
        p.Windows ? path.Replace('/', '\\').ToLowerInvariant() : path;

    private static string ShQuote(string s) => "'" + s.Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    [SupportedOSPlatform("windows")]
    private static class Native
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern nint SendMessageTimeoutW(nint hwnd, uint msg, nint wParam, string lParam, uint flags, uint timeout,
            out nint result);
    }
}
