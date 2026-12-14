using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Tools;

/// <summary><c>attach_running</c> of <c>aiflow_tools.py</c>: is a session open in a terminal.</summary>
public static partial class AttachProbe
{
    /// <summary>The PowerShell command that lists the command lines with "attach" on Windows.</summary>
    public const string WindowsQuery =
        "Get-CimInstance Win32_Process -Filter \"CommandLine like '%attach%'\" | ForEach-Object { $_.CommandLine }";

    /// <summary>
    /// <c>attach_running</c>: a live <c>claude attach &lt;sid&gt;</c> process. <c>claude agents</c> does not show it.
    /// <paramref name="windows"/> picks the form of the process list (default: this OS).
    /// </summary>
    public static bool Running(string? sid, RunProcess? run = null, bool? windows = null)
    {
        if (sid is null || !SidRegex().IsMatch(sid))
        {
            return false;
        }

        run ??= ProcessRunner.Default;
        ProcessResult p;
        try
        {
            p = windows ?? OperatingSystem.IsWindows()
                ? run(["powershell", "-NoProfile", "-NonInteractive", "-Command", WindowsQuery], null, 30, null)
                : run(["ps", "-axo", "args="], null, 30, null);
        }
        catch (AiflowError)
        {
            return false;
        }

        var pattern = new Regex(@"(?<![\w-])attach\s+""?" + Regex.Escape(sid) + @"(?![\w-])", RegexOptions.CultureInvariant);
        return Py.SplitLines(p.Stdout).Any(line => line.ToLowerInvariant().Contains("claude", StringComparison.Ordinal)
            && pattern.IsMatch(line));
    }

    [GeneratedRegex(@"^[A-Za-z0-9][\w\-]{0,100}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SidRegex();
}
