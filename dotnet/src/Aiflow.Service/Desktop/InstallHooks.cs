using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;
using Aiflow.Core;

namespace Aiflow.Service.Desktop;

/// <summary>A Windows shortcut with the AppUserModelId of the window it starts.</summary>
/// <param name="Lnk">The shortcut file.</param>
/// <param name="Target">The program.</param>
/// <param name="Arguments">Its arguments (empty: none).</param>
/// <param name="WorkingDirectory">The folder it starts in.</param>
/// <param name="Description">The tooltip.</param>
/// <param name="Icon">The icon file (empty: the icon of the target).</param>
/// <param name="AppId">The <c>System.AppUserModel.ID</c> of the shortcut (null or empty: none).</param>
public sealed record AppShortcut(string Lnk, string Target, string Arguments, string WorkingDirectory, string Description,
    string Icon, string? AppId = null);

/// <summary>
/// Writes a shortcut through the shell objects of Windows (<c>IShellLinkW</c>, <c>IPropertyStore</c>): WScript.Shell
/// cannot set <c>System.AppUserModel.ID</c> (<c>{9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3},5</c>).
/// </summary>
[SupportedOSPlatform("windows")]
public static class ShellLink
{
    private const ushort VtLpwstr = 31;

    /// <summary>Writes <see cref="AppShortcut.Lnk"/>, replacing the file that is there.</summary>
    public static void Write(AppShortcut link)
    {
        var shell = (IShellLinkW)new CShellLink();
        try
        {
            shell.SetPath(link.Target);
            shell.SetArguments(link.Arguments);
            shell.SetWorkingDirectory(link.WorkingDirectory);
            shell.SetDescription(link.Description);
            if (!string.IsNullOrEmpty(link.Icon))
            {
                shell.SetIconLocation(link.Icon, 0);
            }

            if (!string.IsNullOrEmpty(link.AppId))
            {
                var store = (IPropertyStore)shell;
                var key = new PropertyKey(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);
                var value = new PropVariant { Vt = VtLpwstr, Pointer = Marshal.StringToCoTaskMemUni(link.AppId) };
                try
                {
                    store.SetValue(ref key, ref value);
                    store.Commit();
                }
                finally
                {
                    Marshal.FreeCoTaskMem(value.Pointer);
                }
            }

            ((IPersistFile)shell).Save(link.Lnk, true);
        }
        finally
        {
            Marshal.FinalReleaseComObject(shell);
        }

        // Explorer keeps the icon of a shortcut in its icon cache: without this notice the Start menu goes on showing the
        // icon it read before (a generic one, when the program had no icon then)
        SHChangeNotify(ShcneAssocChanged, ShcnfIdList, 0, 0);
    }

    private const int ShcneAssocChanged = 0x08000000;
    private const uint ShcnfIdList = 0x0000;

    [DllImport("shell32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void SHChangeNotify(int eventId, uint flags, nint item1, nint item2);

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class CShellLink
    {
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath(IntPtr file, int size, IntPtr data, uint flags);

        void GetIDList(out IntPtr list);

        void SetIDList(IntPtr list);

        void GetDescription(IntPtr name, int size);

        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);

        void GetWorkingDirectory(IntPtr dir, int size);

        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);

        void GetArguments(IntPtr args, int size);

        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);

        void GetHotkey(out short hotkey);

        void SetHotkey(short hotkey);

        void GetShowCmd(out int show);

        void SetShowCmd(int show);

        void GetIconLocation(IntPtr path, int size, out int index);

        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);

        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);

        void Resolve(IntPtr window, uint flags);

        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    private interface IPropertyStore
    {
        void GetCount(out uint count);

        void GetAt(uint index, out PropertyKey key);

        void GetValue(ref PropertyKey key, out PropVariant value);

        void SetValue(ref PropertyKey key, ref PropVariant value);

        void Commit();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private readonly struct PropertyKey(Guid format, uint id)
    {
        public readonly Guid Format = format;
        public readonly uint Id = id;
    }

    // PROPVARIANT: the type, three reserved words, then the value (a pointer for VT_LPWSTR); 24 bytes on 64 bits
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)]
        public ushort Vt;

        [FieldOffset(8)]
        public IntPtr Pointer;
    }
}

/// <summary>
/// What the Windows installer (Velopack, <c>Setup.exe</c>) does besides copying the files to
/// <c>%LocalAppData%\aiflow\current</c>: the install hook puts that folder on the PATH of the user, writes the start
/// at sign-in, <c>aiflow://</c> and the Start menu shortcut <c>Programs\aiflow\aiflow.lnk</c> (the desktop shell with
/// its AppUserModelId when it is installed, else the panel through <c>conhost --headless</c>), removes the traces of
/// the old delivery and (first install) starts the service. The uninstall hook stops the service and takes those
/// entries back; the aiflow home (<c>~/.aiflow</c>) stays.
/// </summary>
public static class InstallHooks
{
    /// <summary>The folder of the Start menu shortcut, under the programs folder of the user.</summary>
    public const string ShortcutFolder = "aiflow";

    /// <summary>The AppUserModelId of the desktop shell (<c>app.setAppUserModelId</c> of <c>desktop/src/main.ts</c>).</summary>
    public const string DesktopAppId = "aiflow.desktop";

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

        // the registry-only entry first: a slow or failing step below must not leave the install without aiflow://
        if (AppProtocol.Register(p, true))
        {
            done.Add("aiflow://");
        }

        // the sender of the notifications: aiflow with its icon, not Windows PowerShell
        if (ToastAppId.Register(p))
        {
            done.Add(@"HKCU\" + p.AppIdKey);
        }

        if (!update)
        {
            done.Add(Autostart.Enable(p, true));
        }
        else if (Autostart.Heal(p) is { Length: > 0 } healed)
        {
            done.Add(healed);
        }

        if (p.Windows)
        {
            if (ServiceState.DesktopShell(folder) is { } shell)
            {
                // the window itself: the taskbar groups the shortcut, the window and its pin under one AppUserModelId
                Directory.CreateDirectory(Path.GetDirectoryName(Shortcut(p))!);
                p.WriteLink(new AppShortcut(Shortcut(p), shell, string.Empty, p.Home(), "aiflow", shell, DesktopAppId));
            }
            else
            {
                var conhost = p.Conhost();
                var plain = DesktopCommands.WindowsLine(null, exe, "open");
                var (target, arguments) = conhost is null ? (exe, plain[(exe.Length + 3)..]) : (conhost, "--headless " + plain);
                Autostart.WriteShortcut(p, Shortcut(p), target, arguments, "aiflow", exe);
            }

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
    /// the AppUserModelId of the notifications, the PATH entry of <paramref name="exe"/>'s folder and the Start menu shortcut. → what was removed.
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

            if (ToastAppId.Remove(p))
            {
                done.Add(@"HKCU\" + p.AppIdKey);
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
