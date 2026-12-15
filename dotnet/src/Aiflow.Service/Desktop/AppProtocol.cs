using Aiflow.Core;

namespace Aiflow.Service.Desktop;

/// <summary>
/// The <c>aiflow://</c> addresses of this user (<c>register_protocol</c> of <c>aiflow_service.py</c>): the buttons of
/// the notifications lead to them, and the system gives them to <c>aiflow desktop … url</c> (the <c>dotnet</c> engine)
/// or <c>launcher.py url</c>, not to the browser. Windows only.
/// </summary>
public static class AppProtocol
{
    /// <summary>
    /// The command of <c>aiflow://</c> for <paramref name="p"/>: the binary through <c>conhost --headless</c>, or the
    /// windowless Python with <c>launcher.py</c>; null without Python (or without a plugin root for the binary).
    /// </summary>
    public static string? Command(DesktopPlaces p)
    {
        if (p.Binary() is { } exe)
        {
            return p.PluginRoot is { } root ? DesktopCommands.ProtocolCommand(p.Conhost(), exe, root) : null;
        }

        return p.Python() is { } python ? PanelLinks.ProtocolCommand(python, p.Home()) : null;
    }

    /// <summary><c>protocol_registered</c>: the scheme runs the command of this install.</summary>
    public static bool Registered(DesktopPlaces p) =>
        p.Windows && Command(p) is { } command && PanelLinks.RegisteredCommand(p.ProtocolKey) == command;

    /// <summary>
    /// <c>register_protocol</c>: writes the scheme (or removes it) in <c>HKCU</c>; true: something changed. Any other
    /// command (an older one of this install, another install's) is replaced when writing and left alone when removing.
    /// With the Python launchers writing needs Python.
    /// </summary>
    public static bool Register(DesktopPlaces p, bool enable)
    {
        if (!p.Windows || !OperatingSystem.IsWindows())
        {
            return false;
        }

        var registered = Registered(p);
        var hkcu = Microsoft.Win32.Registry.CurrentUser;
        if (!enable)
        {
            if (!registered)
            {
                return false;
            }

            var changed = false;
            foreach (var sub in new[] { @"\shell\open\command", @"\shell\open", @"\shell", string.Empty })
            {
                try
                {
                    if (hkcu.OpenSubKey(p.ProtocolKey + sub) is { } key)
                    {
                        key.Dispose();
                        hkcu.DeleteSubKey(p.ProtocolKey + sub, throwOnMissingSubKey: false);
                        changed = true;
                    }
                }
                catch (InvalidOperationException)
                {
                    // a key with other subkeys (not ours) stays
                }
            }

            return changed;
        }

        if (registered)
        {
            return false;
        }

        string command;
        if (p.Binary() is not null)
        {
            command = Command(p) ?? throw new AiflowError(Lang.L("не найдена папка плагина aiflow", "the aiflow plugin folder is not found"));
        }
        else
        {
            command = Command(p) ?? throw PythonLauncher.Missing();
            Autostart.WriteLauncher(p);
        }

        using (var key = hkcu.CreateSubKey(p.ProtocolKey))
        {
            key.SetValue(string.Empty, "URL:aiflow");
            key.SetValue("URL Protocol", string.Empty);
        }

        using (var key = hkcu.CreateSubKey(p.ProtocolKey + @"\shell\open\command"))
        {
            key.SetValue(string.Empty, command);
        }

        return true;
    }
}
