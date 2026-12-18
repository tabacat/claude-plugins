using System.Globalization;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Tools;

/// <summary>Where a session is open: nowhere, only in consoles of the aiflow panel, or in an external terminal.</summary>
public enum Attachment
{
    None,
    Panel,
    External,
}

/// <summary><c>attach_running</c> of <c>aiflow_tools.py</c>: is a session open in a terminal, and in which.</summary>
public static partial class AttachProbe
{
    /// <summary>The PowerShell command that lists every process on Windows: pid, parent pid, command line.</summary>
    public const string WindowsQuery =
        "Get-CimInstance Win32_Process | ForEach-Object { \"$($_.ProcessId) $($_.ParentProcessId) $($_.CommandLine)\" }";

    /// <summary>
    /// <c>attach_running</c>: the live <c>claude attach &lt;sid&gt;</c> processes (<c>claude agents</c> does not show
    /// them). <see cref="Attachment.Panel"/> when each of them is, or descends from, one of <paramref name="panel"/> (the
    /// root processes of the panel consoles of this session: the npm shim <c>claude.cmd</c> runs as <c>cmd.exe</c> →
    /// <c>node cli.js attach</c>); <see cref="Attachment.External"/> when at least one is not.
    /// <paramref name="windows"/> picks the form of the process list (default: this OS).
    /// </summary>
    public static Attachment Find(string? sid, IReadOnlySet<long>? panel = null, RunProcess? run = null, bool? windows = null)
    {
        if (sid is null || !SidRegex().IsMatch(sid))
        {
            return Attachment.None;
        }

        run ??= ProcessRunner.Default;
        ProcessResult p;
        try
        {
            p = windows ?? OperatingSystem.IsWindows()
                ? run(["powershell", "-NoProfile", "-NonInteractive", "-Command", WindowsQuery], null, 30, null)
                : run(["ps", "-axo", "pid=,ppid=,args="], null, 30, null);
        }
        catch (AiflowError)
        {
            return Attachment.None;
        }

        var parents = new Dictionary<long, long>();
        var attaches = new List<long>();
        var pattern = new Regex(@"(?<![\w-])attach\s+""?" + Regex.Escape(sid) + @"(?![\w-])", RegexOptions.CultureInvariant);
        foreach (var line in Py.SplitLines(p.Stdout))
        {
            var m = ProcessLine().Match(line);
            if (!m.Success)
            {
                continue;
            }

            var pid = long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            parents[pid] = long.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            var args = m.Groups[3].Value;
            if (args.ToLowerInvariant().Contains("claude", StringComparison.Ordinal) && pattern.IsMatch(args))
            {
                attaches.Add(pid);
            }
        }

        if (attaches.Count == 0)
        {
            return Attachment.None;
        }

        return panel is { Count: > 0 } && attaches.All(pid => InPanel(pid, parents, panel)) ? Attachment.Panel : Attachment.External;
    }

    // the process or one of its ancestors is a root process of a panel console
    private static bool InPanel(long pid, Dictionary<long, long> parents, IReadOnlySet<long> panel)
    {
        var seen = new HashSet<long>();
        for (var at = pid; at > 0 && seen.Add(at); at = parents.GetValueOrDefault(at))
        {
            if (panel.Contains(at))
            {
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex(@"^[A-Za-z0-9][\w\-]{0,100}\z", RegexOptions.CultureInvariant)]
    private static partial Regex SidRegex();

    [GeneratedRegex(@"^\s*(\d{1,18})\s+(\d{1,18})(?:\s+(.*))?$", RegexOptions.CultureInvariant)]
    private static partial Regex ProcessLine();
}
