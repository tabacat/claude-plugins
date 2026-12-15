using System.Text;
using Aiflow.Core;

namespace Aiflow.Service.Desktop;

/// <summary>
/// Removes the traces of the delivery inside the Claude Code plugin: the Python launchers of the home, the binaries
/// that the plugin downloaded (<c>~/.aiflow/bin/</c>) and their PATH entry, the terminal command of the old
/// <c>aiflow app</c>, the Start menu shortcut that aiflow made itself before the PWA, and the desktop entries (the
/// autostart, <c>aiflow://</c>) that run another binary than this one. The install hook and every start of the service
/// run it; a second run finds nothing. The settings, the projects and the node files of the home stay.
/// </summary>
public static class LegacyCleanup
{
    /// <summary>The mark of the terminal command that the old <c>aiflow app</c> wrote.</summary>
    public const string CliMark = "aiflow app";

    /// <summary>
    /// Removes what is there; → the names of what was removed or rewritten. <paramref name="rewriteEntries"/>: the
    /// entries that run another binary are written again for this one (the installed app; not a development build).
    /// </summary>
    public static List<string> Run(DesktopPlaces p, bool rewriteEntries)
    {
        var done = new List<string>();
        var home = p.Home();
        foreach (var name in new[] { "launcher.py", "mcp_launcher.py" })
        {
            var path = Path.Combine(home, name);
            if (File.Exists(path))
            {
                File.Delete(path);
                done.Add(path);
            }
        }

        var bin = Path.Combine(home, "bin");
        if (Directory.Exists(bin) && !Inside(Environment.ProcessPath, bin))
        {
            try
            {
                Directory.Delete(bin, recursive: true);
                done.Add(bin);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // an old binary still runs: the next start of the service removes the folder
            }
        }

        if (p.Windows && OperatingSystem.IsWindows() && UserPath.Set(p, bin, add: false))
        {
            done.Add("PATH: " + bin);
        }

        if (!p.Windows && OldShellScript(p) is { } wrapper)
        {
            File.Delete(wrapper);
            done.Add(wrapper);
        }

        if (p.Windows && Tray.DropOldShortcut(home, p.Programs()))
        {
            done.Add(Path.Combine(p.Programs(), "aiflow.lnk"));
        }

        if (!rewriteEntries || p.Binary() is null)
        {
            return done;
        }

        if (Autostart.Stale(p) is { Count: > 0 } stale)
        {
            Autostart.Enable(p, true);
            done.AddRange(stale);
        }

        if (p.Windows && PanelLinks.RegisteredCommand(p.ProtocolKey) is { Length: > 0 } registered
            && registered != AppProtocol.Command(p) && AppProtocol.Register(p, true))
        {
            done.Add("aiflow://");
        }

        return done;
    }

    /// <summary>
    /// Linux: <c>~/.local/bin/aiflow</c> when it is the small script of the old <c>aiflow app</c> (its mark), not a
    /// link and not a binary; else null.
    /// </summary>
    public static string? OldShellScript(DesktopPlaces p)
    {
        var path = Path.Combine(p.UserHome, ".local", "bin", "aiflow");
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.LinkTarget is not null || info.Length > 4096)
            {
                return null;
            }

            return File.ReadAllText(path, Encoding.UTF8).Contains(CliMark, StringComparison.Ordinal) ? path : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // the running binary lies in the folder (a run of the old delivery): its folder is not removed under it
    private static bool Inside(string? file, string folder) =>
        file is not null && Path.GetFullPath(file).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))
            + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
