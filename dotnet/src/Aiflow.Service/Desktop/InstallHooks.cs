using Aiflow.Core;

namespace Aiflow.Service.Desktop;

/// <summary>
/// What the Windows installer (Velopack, <c>Setup.exe</c>) does besides copying the files to
/// <c>%LocalAppData%\aiflow\current</c>: the install hook puts that folder on the PATH of the user, writes the start
/// at sign-in, <c>aiflow://</c> and the Start menu shortcut <c>Programs\aiflow\aiflow.lnk</c> (the panel, through
/// <c>conhost --headless</c>), removes the traces of the old delivery and (first install) starts the service. The uninstall hook stops
/// the service and takes those entries back; the aiflow home (<c>~/.aiflow</c>) stays.
/// </summary>
public static class InstallHooks
{
    /// <summary>The folder of the Start menu shortcut, under the programs folder of the user.</summary>
    public const string ShortcutFolder = "aiflow";

    /// <summary>The Start menu shortcut of the installer.</summary>
    public static string Shortcut(DesktopPlaces p) => Path.Combine(p.Programs(), ShortcutFolder, "aiflow.lnk");

    /// <summary>
    /// The install hook (also after an update): <paramref name="exe"/> is the installed binary. → what was done, for
    /// the log of the installer. <paramref name="startService"/> starts the service on a first install only: after an
    /// update Update.exe kills every process of the install folder once the hook is done, so the service is started by
    /// the restart of Velopack (<see cref="AppUpdate.RestartArgs"/>). A first install
    /// turns the start at sign-in on; an <paramref name="update"/> keeps the choice of the user (<c>aiflow down
    /// --no-autostart</c> stays off) and only brings back a missing or stale part of an autostart that is on.
    /// </summary>
    public static List<string> Install(DesktopPlaces p, string exe, Action startService, bool update = false)
    {
        var done = new List<string>();
        var folder = Path.GetDirectoryName(Path.GetFullPath(exe))!;
        if (p.Windows && OperatingSystem.IsWindows() && UserPath.Set(p, folder, add: true))
        {
            done.Add("PATH: " + folder);
        }

        if (!update)
        {
            done.Add(Autostart.Enable(p, true));
        }
        else if (Autostart.Heal(p) is { Length: > 0 } healed)
        {
            done.Add(healed);
        }
        if (AppProtocol.Register(p, true))
        {
            done.Add("aiflow://");
        }

        if (p.Windows)
        {
            var conhost = p.Conhost();
            var plain = DesktopCommands.WindowsLine(null, exe, "open");
            var (target, arguments) = conhost is null ? (exe, plain[(exe.Length + 3)..]) : (conhost, "--headless " + plain);
            Autostart.WriteShortcut(p, Shortcut(p), target, arguments, "aiflow", exe);
            done.Add(Shortcut(p));
        }

        done.AddRange(LegacyCleanup.Run(p, rewriteEntries: true));
        if (!update)
        {
            startService();
        }

        return done;
    }

    /// <summary>
    /// The uninstall hook: stops the service, removes the start at sign-in, the startup shortcut, <c>aiflow://</c>,
    /// the PATH entry of <paramref name="exe"/>'s folder and the Start menu shortcut. → what was removed.
    /// </summary>
    public static List<string> Uninstall(DesktopPlaces p, string exe, Action stopService)
    {
        var done = new List<string>();
        Try(stopService);
        if (p.Windows && OperatingSystem.IsWindows())
        {
            if (Autostart.RunValue(p) is not null)
            {
                Autostart.WriteRunValue(p, null);
                done.Add(@"HKCU\" + p.RunKey);
            }

            if (File.Exists(Autostart.StartupLnk(p)))
            {
                File.Delete(Autostart.StartupLnk(p));
                done.Add(Autostart.StartupLnk(p));
            }

            if (AppProtocol.Register(p, false))
            {
                done.Add("aiflow://");
            }

            var folder = Path.GetDirectoryName(Path.GetFullPath(exe))!;
            if (UserPath.Set(p, folder, add: false))
            {
                done.Add("PATH: " + folder);
            }
        }
        else if (File.Exists(Autostart.DesktopFile(p)))
        {
            File.Delete(Autostart.DesktopFile(p));
            done.Add(Autostart.DesktopFile(p));
        }

        var lnk = Shortcut(p);
        if (File.Exists(lnk))
        {
            File.Delete(lnk);
            done.Add(lnk);
        }

        var dir = Path.GetDirectoryName(lnk)!;
        if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
        {
            Directory.Delete(dir);
        }

        return done;
    }

    // the service may be gone already: the uninstall goes on
    private static void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or AiflowError or InvalidOperationException)
        {
        }
    }
}
