using System.Security;

namespace Aiflow.Service.Desktop;

/// <summary>
/// The AppUserModelId the system notifications are shown under (Windows). An unpackaged program gets its own sender
/// name and icon in the notifications through <c>HKCU\Software\Classes\AppUserModelId\&lt;id&gt;</c> with
/// <c>DisplayName</c> and <c>IconUri</c>. aiflow is the only writer of that key (the desktop shell only calls
/// <c>app.setAppUserModelId</c> with the same id), so the uninstall removes the whole key.
/// </summary>
public static class ToastAppId
{
    /// <summary>The id: the one of the desktop shell and the Start menu shortcut (<see cref="InstallHooks.DesktopAppId"/>).</summary>
    public const string Id = InstallHooks.DesktopAppId;

    /// <summary>The name Windows shows as the sender of the notifications.</summary>
    public const string DisplayName = "aiflow";

    /// <summary>The key of the id under <c>HKCU</c> (<see cref="DesktopPlaces.AppIdKey"/> by default).</summary>
    public const string Key = @"Software\Classes\AppUserModelId\" + Id;

    /// <summary>
    /// The icon file in the aiflow home. Not <c>aiflow.ico</c>: that name in the home is the sign of the Start menu
    /// shortcut of aiflow before 0.2.91, and the start of the service removes it (<see cref="Tray.DropOldShortcut"/>).
    /// </summary>
    public const string IconName = "aiflow-toast.ico";

    private const string IconResource = "desktop/aiflow.ico";

    /// <summary>The icon file the key points at.</summary>
    public static string IconPath(DesktopPlaces p) => Path.Combine(p.Home(), IconName);

    /// <summary>
    /// The key is there and valid: <c>DisplayName</c> is <see cref="DisplayName"/> and <c>IconUri</c> is an existing
    /// file. False outside Windows and when the key cannot be read.
    /// </summary>
    public static bool Registered(DesktopPlaces p)
    {
        if (!p.Windows || !OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(p.AppIdKey);
            return key?.GetValue("DisplayName") is string name && name == DisplayName
                && key.GetValue("IconUri") is string icon && icon.Length > 0 && File.Exists(icon);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }

    /// <summary>
    /// Writes the icon file and the key when the key is missing or stale (Windows); true: something was written.
    /// Throws when the registry or the home cannot be written: the caller logs it.
    /// </summary>
    public static bool Register(DesktopPlaces p)
    {
        if (!p.Windows || !OperatingSystem.IsWindows() || Registered(p))
        {
            return false;
        }

        var icon = IconPath(p);
        WriteIcon(icon);
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(p.AppIdKey);
        key.SetValue("DisplayName", DisplayName, Microsoft.Win32.RegistryValueKind.String);
        key.SetValue("IconUri", icon, Microsoft.Win32.RegistryValueKind.String);
        return true;
    }

    /// <summary>Removes the key (Windows); true: it was there. The icon file stays with the aiflow home.</summary>
    public static bool Remove(DesktopPlaces p)
    {
        if (!p.Windows || !OperatingSystem.IsWindows())
        {
            return false;
        }

        var hkcu = Microsoft.Win32.Registry.CurrentUser;
        using (var key = hkcu.OpenSubKey(p.AppIdKey))
        {
            if (key is null)
            {
                return false;
            }
        }

        hkcu.DeleteSubKeyTree(p.AppIdKey, throwOnMissingSubKey: false);
        return true;
    }

    /// <summary>
    /// The id the notifications are shown and cleared under: <see cref="Id"/> when it is registered, else the id of
    /// Windows PowerShell (<see cref="Notifier.PowerShellApp"/>), so a notification is never lost.
    /// </summary>
    public static string ForToasts(DesktopPlaces p) => Registered(p) ? Id : Notifier.PowerShellApp;

    // the icon of aiflow.exe, embedded in this assembly; rewritten only when it is missing
    private static void WriteIcon(string path)
    {
        if (File.Exists(path))
        {
            return;
        }

        using var source = typeof(ToastAppId).Assembly.GetManifestResourceStream(IconResource)
            ?? throw new IOException("the embedded icon is missing: " + IconResource);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var target = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        source.CopyTo(target);
    }
}
