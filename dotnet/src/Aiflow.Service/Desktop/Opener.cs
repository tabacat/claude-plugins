using System.Text.RegularExpressions;

namespace Aiflow.Service.Desktop;

/// <summary>
/// Links and folders of the panel in the programs of the system (<c>open_url</c>, <c>open_folder</c>,
/// <c>_explorer_title_matches</c> of <c>aiflow_ui.py</c>). The start of a program and the windows come from
/// <paramref name="seams"/>.
/// </summary>
public sealed partial class Opener(ServiceSeams seams)
{
    /// <summary>
    /// <c>open_url</c>: a link of the panel in the default browser of the system. The panel is an app window of Edge or
    /// Chrome, and a link opened by it would stay in that browser even when another one is the default. Only http and
    /// https addresses are opened. Not through a variable such as <c>BROWSER</c>: a service restarted from a session
    /// where <c>BROWSER=true</c> would "open" every link with <c>true</c>.
    /// </summary>
    public bool OpenUrl(string url)
    {
        var m = SchemeRegex().Match(url);
        var scheme = m.Success ? m.Groups[1].Value.ToLowerInvariant() : string.Empty;
        if (scheme is not ("http" or "https"))
        {
            return false;
        }

        // the service is a background process: the browser it starts or activates may take the foreground
        seams.Windows.AllowAnyForeground();
        return seams.ShellOpen(url.Trim());
    }

    /// <summary>
    /// <c>open_folder</c>: the folder in the file manager of the system; on Windows its window comes forward (the panel
    /// is served by a background process, and Windows leaves the new window behind the browser).
    /// </summary>
    public bool OpenFolder(string path)
    {
        if (!Directory.Exists(path) || !seams.ShellOpen(path))
        {
            return false;
        }

        if (seams.Platform == "windows")
        {
            seams.Background(() => seams.Windows.RaiseExplorer(path));
        }

        return true;
    }

    /// <summary>
    /// <c>_explorer_title_matches</c>: the title of a File Explorer window is the folder name or the full path (a
    /// setting of Explorer); on Windows 11 with the tail " - File Explorer" in the language of the system.
    /// </summary>
    public static bool ExplorerTitleMatches(string title, string path)
    {
        var t = title.Trim().ToLowerInvariant();
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        var name = Path.GetFileName(trimmed);
        foreach (var candidate in new HashSet<string> { (name.Length > 0 ? name : path).ToLowerInvariant(), path.ToLowerInvariant() })
        {
            if (t == candidate || Separators.Any(sep => t.StartsWith(candidate + sep, StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    private static readonly string[] Separators = [" - ", " — ", " – "];

    /// <summary>The scheme of an address (<c>urlsplit(url).scheme</c>), leading blanks skipped.</summary>
    [GeneratedRegex(@"^\s*([A-Za-z][A-Za-z0-9+.\-]*):")]
    private static partial Regex SchemeRegex();
}
