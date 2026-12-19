using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Aiflow.Service.Desktop;

/// <summary>
/// The windows of the desktop the panel brings forward (<c>_win_focus</c>, <c>_win_keep_focus</c>,
/// <c>_raise_explorer</c> of <c>aiflow_ui.py</c>). Windows only; elsewhere nothing is found and nothing is raised.
/// </summary>
public interface IWindowFocus
{
    /// <summary>
    /// <c>_win_focus</c>: brings forward the window whose title contains <paramref name="title"/> (<paramref name="exact"/>:
    /// equals it), waiting up to <paramref name="wait"/> seconds for it. False when there is none.
    /// </summary>
    bool Focus(string title, double wait = 0, bool exact = false);

    /// <summary>The window in the foreground now (<c>GetForegroundWindow</c>); 0 when it cannot be told.</summary>
    nint Foreground();

    /// <summary>
    /// <c>_win_keep_focus</c>: a tab opened by the queue, not by the person: when its window comes forward, the window
    /// <paramref name="previous"/> gets the foreground back.
    /// </summary>
    void KeepFocus(nint previous, string title, double wait = 8);

    /// <summary><c>_raise_explorer</c>: the File Explorer window of <paramref name="path"/> comes forward.</summary>
    void RaiseExplorer(string path, double wait = 5);

    /// <summary>
    /// Lets the process <paramref name="pid"/> take the foreground (<c>AllowSetForegroundWindow</c>) after the Alt
    /// unlock: a process the user just started by a click passes the right on to the service. Nothing off Windows;
    /// never throws.
    /// </summary>
    void AllowForeground(int pid);

    /// <summary>
    /// Lets any process take the foreground (<c>ASFW_ANY</c>) after the Alt unlock: for a program whose process is not
    /// known in advance (the browser of a link, the child of a click). Nothing off Windows; never throws.
    /// </summary>
    void AllowAnyForeground();
}

/// <summary>
/// The real windows through <c>user32</c>. The service is a background process, and Windows does not let it take the
/// foreground: pressing and releasing Alt before <c>SetForegroundWindow</c> lifts the lock.
/// </summary>
public sealed class WindowFocus : IWindowFocus
{
    public static readonly WindowFocus Instance = new();

    private WindowFocus()
    {
    }

    public bool Focus(string title, double wait = 0, bool exact = false)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var hwnd = Find(text => exact ? text == title : text.Contains(title, StringComparison.Ordinal), wait);
        if (hwnd == 0)
        {
            return false;
        }

        Raise(hwnd);
        return true;
    }

    public nint Foreground() => OperatingSystem.IsWindows() ? Native.GetForegroundWindow() : 0;

    public void KeepFocus(nint previous, string title, double wait = 8)
    {
        if (!OperatingSystem.IsWindows() || previous == 0)
        {
            return;
        }

        var deadline = DateTime.UtcNow.AddSeconds(wait);
        while (DateTime.UtcNow < deadline)
        {
            Thread.Sleep(250);
            var fg = Native.GetForegroundWindow();
            if (fg != 0 && fg != previous && Text(fg).Contains(title, StringComparison.Ordinal))
            {
                break;
            }
        }

        if (Native.IsWindow(previous) && Native.GetForegroundWindow() != previous)
        {
            Raise(previous);
        }
    }

    public void RaiseExplorer(string path, double wait = 5)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var hwnd = Find(text => Opener.ExplorerTitleMatches(text, path), wait, "CabinetWClass");
        if (hwnd != 0)
        {
            Raise(hwnd);
        }
    }

    public void AllowForeground(int pid)
    {
        if (OperatingSystem.IsWindows() && pid > 0)
        {
            Allow((uint)pid);
        }
    }

    public void AllowAnyForeground()
    {
        if (OperatingSystem.IsWindows())
        {
            Allow(AsfwAny);
        }
    }

    // ASFW_ANY: every process may set the foreground window
    private const uint AsfwAny = 0xFFFFFFFF;

    [SupportedOSPlatform("windows")]
    private static void Allow(uint pid)
    {
        try
        {
            // the Alt unlock first: a process may pass on only a right it has itself
            Unlock();
            Native.AllowSetForegroundWindow(pid);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            // no user32 (a server core): nothing to bring forward
        }
    }

    /// <summary>
    /// <c>_win_find</c>: the first visible top-level window whose title matches and whose class is
    /// <paramref name="cls"/> (empty: any), waiting up to <paramref name="wait"/> seconds; 0 when there is none.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static nint Find(Func<string, bool> match, double wait, string cls = "")
    {
        var deadline = DateTime.UtcNow.AddSeconds(wait);
        while (true)
        {
            nint found = 0;
            Native.EnumWindowsProc each = (hwnd, _) =>
            {
                if (!Native.IsWindowVisible(hwnd))
                {
                    return true;
                }

                if (cls.Length > 0)
                {
                    var buf = new char[256];
                    var n = Native.GetClassNameW(hwnd, buf, buf.Length);
                    if (n == 0 || new string(buf, 0, n) != cls)
                    {
                        return true;
                    }
                }

                var text = Text(hwnd);
                if (text.Length > 0 && match(text))
                {
                    found = hwnd;
                    return false;
                }

                return true;
            };
            Native.EnumWindows(each, 0);
            GC.KeepAlive(each);
            if (found != 0 || DateTime.UtcNow >= deadline)
            {
                return found;
            }

            Thread.Sleep(100);
        }
    }

    [SupportedOSPlatform("windows")]
    private static string Text(nint hwnd)
    {
        var n = Native.GetWindowTextLengthW(hwnd);
        if (n <= 0)
        {
            return string.Empty;
        }

        var buf = new char[n + 1];
        var got = Native.GetWindowTextW(hwnd, buf, buf.Length);
        return new string(buf, 0, Math.Max(0, got));
    }

    /// <summary><c>_win_raise</c>.</summary>
    [SupportedOSPlatform("windows")]
    private static void Raise(nint hwnd)
    {
        if (Native.IsIconic(hwnd))
        {
            Native.ShowWindow(hwnd, 9); // SW_RESTORE
        }

        Unlock();
        Native.SetForegroundWindow(hwnd);
        Native.BringWindowToTop(hwnd);
    }

    // pressing and releasing Alt lifts the foreground lock of a background process
    [SupportedOSPlatform("windows")]
    private static void Unlock()
    {
        Native.keybd_event(0x12, 0, 0, 0); // VK_MENU down
        Native.keybd_event(0x12, 0, 2, 0); // VK_MENU up
    }

    [SupportedOSPlatform("windows")]
    private static class Native
    {
        public delegate bool EnumWindowsProc(nint hwnd, nint lParam);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool EnumWindows(EnumWindowsProc callback, nint lParam);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindowVisible(nint hwnd);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsWindow(nint hwnd);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsIconic(nint hwnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int GetClassNameW(nint hwnd, [Out] char[] buffer, int size);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int GetWindowTextLengthW(nint hwnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern int GetWindowTextW(nint hwnd, [Out] char[] buffer, int size);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern nint GetForegroundWindow();

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShowWindow(nint hwnd, int cmd);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetForegroundWindow(nint hwnd);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool BringWindowToTop(nint hwnd);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool AllowSetForegroundWindow(uint pid);

        [DllImport("user32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern void keybd_event(byte vk, byte scan, uint flags, nuint extra);
    }
}
