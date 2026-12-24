using System.ComponentModel;
using System.Diagnostics;
using Aiflow.Core;
using Aiflow.Queue.Dispatch;
using Aiflow.Tools.Holder;

namespace Aiflow.Service;

/// <summary>
/// The processes that end with the service on Windows. <c>Process.Kill(entireProcessTree: true)</c> does not fit: it
/// refuses a tree that contains the caller (<c>aiflow down</c> of the tray icon and of a console of the panel), and it
/// takes the holders with it, although the sessions go on without the service.
/// </summary>
public static class ServiceTree
{
    /// <summary>
    /// The descendants of <paramref name="root"/> to kill with it: without <paramref name="self"/> and its ancestors, and
    /// without the <paramref name="sessions"/> that <paramref name="root"/> started and everything below them.
    /// <paramref name="parents"/> is pid → parent pid. The parent stays written after it exits and its pid can be reused,
    /// so a child counts only when it did not start before its parent (<paramref name="startedAt"/>; null: not known, not ours).
    /// </summary>
    public static List<int> Below(int root, int self, IReadOnlyDictionary<int, int> parents, IReadOnlySet<int> sessions,
        Func<int, double?> startedAt)
    {
        var children = parents.Where(p => p.Key != p.Value).ToLookup(p => p.Value, p => p.Key);
        var spared = new HashSet<int>();
        for (var pid = self; pid != 0 && spared.Add(pid);)
        {
            pid = parents.GetValueOrDefault(pid, 0);
        }

        var found = new List<int>();
        var seen = new HashSet<int> { root };
        var queue = new Queue<int>([root]);
        while (queue.TryDequeue(out var parent))
        {
            var parentStart = startedAt(parent);
            foreach (var child in children[parent])
            {
                if ((parent == root && sessions.Contains(child)) || !(startedAt(child) >= parentStart) || !seen.Add(child))
                {
                    continue;
                }

                queue.Enqueue(child);
                if (!spared.Contains(child))
                {
                    found.Add(child);
                }
            }
        }

        return found;
    }

    /// <summary>
    /// Kills <paramref name="root"/>, then the processes of <see cref="Below"/>. Throws what <c>Process.Kill</c> of the
    /// root throws; a descendant that is gone or refuses is skipped.
    /// </summary>
    public static void Kill(Process root)
    {
        // before the kill: the start time of a process that is gone cannot be read
        var below = Below(root.Id, Environment.ProcessId, ServeProcesses.ParentPids(), Holders(), pid => ProcessInfo.ProcessStart(pid));
        root.Kill();
        foreach (var pid in below)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                process.Kill();
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException)
            {
                // it ended with its parent, or it is not ours to stop
            }
        }
    }

    private static HashSet<int> Holders()
    {
        var pids = new HashSet<int>();
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(HolderInstall.ExeName)))
        {
            using (process)
            {
                pids.Add(process.Id);
            }
        }

        return pids;
    }
}
