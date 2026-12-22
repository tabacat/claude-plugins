using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// What the starter of a detached process hears of it while both run: each line of its output, and its end (the pid and
/// the exit code) after the last lines.
/// </summary>
public sealed record ProcessWatch(Action<string> Line, Action<long, int> Ended);

/// <summary>
/// A process that outlives the one that starts it. Its output comes to the starter through pipes, and the starter alone
/// writes it to its log. When the starter ends first, the process goes on without a reader: what it writes then is lost,
/// so what matters must be in its own files.
/// </summary>
public static class DetachedProcess
{
    // a child of the process can keep the pipes open: what it writes later is not waited for
    private static readonly TimeSpan LastLines = TimeSpan.FromSeconds(2);

    private static readonly ConcurrentDictionary<long, bool> Watched = new();

    /// <summary>This process started <paramref name="pid"/> and has not told its end yet (<see cref="ProcessWatch.Ended"/>).</summary>
    public static bool Watches(long pid) => Watched.ContainsKey(pid);

    /// <summary>
    /// Starts <paramref name="cmd"/> in <paramref name="cwd"/> without a window and with an empty stdin. Its pid; null when
    /// it did not start (the reason is a line).
    /// </summary>
    public static long? Start(IReadOnlyList<string> cmd, string cwd, ProcessWatch watch)
    {
        var info = new ProcessStartInfo(cmd[0])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = cwd,
        };
        foreach (var arg in cmd.Skip(1))
        {
            info.ArgumentList.Add(arg);
        }

        Process? process;
        try
        {
            process = Process.Start(info);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            watch.Line(e.Message);
            return null;
        }

        if (process is null)
        {
            return null;
        }

        var pid = (long)process.Id;
        Watched[pid] = true;
        try
        {
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // it has ended already
        }

        Thread[] readers = [Read(process.StandardOutput, watch.Line), Read(process.StandardError, watch.Line)];
        process.Exited += (_, _) =>
        {
            try
            {
                var code = process.ExitCode;
                var until = Stopwatch.StartNew();
                foreach (var reader in readers)
                {
                    var left = LastLines - until.Elapsed;
                    reader.Join(left > TimeSpan.Zero ? left : TimeSpan.Zero);
                }

                watch.Ended(pid, code);
            }
            finally
            {
                Watched.TryRemove(pid, out bool _);
                process.Dispose();
            }
        };
        process.EnableRaisingEvents = true; // also for a process that has ended by now
        return pid;
    }

    // a thread of its own: a read of a pipe blocks for the whole life of the process
    private static Thread Read(StreamReader from, Action<string> line)
    {
        var thread = new Thread(
            () =>
            {
                try
                {
                    while (from.ReadLine() is { } text)
                    {
                        if (text.Trim().Length > 0)
                        {
                            line(text);
                        }
                    }
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException)
                {
                    // the pipe is gone with the process
                }
            },
            256 * 1024)
        {
            IsBackground = true,
            Name = "output of a detached process",
        };
        thread.Start();
        return thread;
    }
}
