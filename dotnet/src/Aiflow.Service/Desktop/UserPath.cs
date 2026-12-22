using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Aiflow.Service.Desktop;

/// <summary>
/// The PATH of the user on Windows (<c>HKCU\Environment</c>): the install hook adds the folder of the installed
/// binary, the uninstall hook and the cleanup of the old delivery remove folders from it.
/// </summary>
public static class UserPath
{
    /// <summary>
    /// <paramref name="folder"/> in the PATH of the user, its kind of value kept; true: PATH changed. New terminals see
    /// it at once (<c>WM_SETTINGCHANGE</c>), open ones after a restart. Windows only.
    /// </summary>
    public static bool Set(DesktopPlaces p, string folder, bool add)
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
            var target = NormCase(folder.TrimEnd('\\', '/'));
            var same = parts.Where(x => NormCase(Environment.ExpandEnvironmentVariables(x).TrimEnd('\\', '/')) == target).ToList();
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

    /// <summary>The folders of the PATH of the user, expanded (Windows); empty elsewhere.</summary>
    public static List<string> Folders(DesktopPlaces p)
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(p.EnvironmentKey);
        var value = key?.GetValue("Path", null, Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        return [.. (value ?? string.Empty).Split(';').Where(x => x.Length > 0).Select(Environment.ExpandEnvironmentVariables)];
    }

    /// <summary>Tells the open windows that the environment of the user changed; no-op outside Windows.</summary>
    public static void Broadcast()
    {
        if (OperatingSystem.IsWindows())
        {
            Native.SendMessageTimeoutW(0xFFFF, 0x001A, 0, "Environment", 0x0002, 5000, out _);
        }
    }

    /// <summary>Two Windows paths name the same folder: case and separators ignored, no separator at the end.</summary>
    public static bool Same(string a, string b) => NormCase(a.TrimEnd('\\', '/')) == NormCase(b.TrimEnd('\\', '/'));

    // a Windows path for a comparison: lower case with backslashes
    private static string NormCase(string path) => path.Replace('/', '\\').ToLowerInvariant();

    [SupportedOSPlatform("windows")]
    private static class Native
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        public static extern nint SendMessageTimeoutW(nint hwnd, uint msg, nint wParam, string lParam, uint flags, uint timeout,
            out nint result);
    }
}
