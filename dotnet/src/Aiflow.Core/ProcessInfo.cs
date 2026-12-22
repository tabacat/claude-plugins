using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Aiflow.Core;

/// <summary>
/// Is a process alive, and is it still the one that wrote a lock or pid file (<c>pid_alive</c>, <c>boot_time</c>,
/// <c>process_start</c>, <c>owner_alive</c> of <c>aiflow_core.py</c>).
/// </summary>
public static partial class ProcessInfo
{
    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint StillActive = 259;
    private const int Eperm = 1;

    private static readonly Lazy<double?> Boot = new(ReadBootTime);

    /// <summary>
    /// <c>pid_alive</c>. Windows: the process can be opened and has not exited. Unix: <c>kill(pid, 0)</c> succeeds or
    /// is refused (another user's process is alive), and the process is not a zombie: an exited child stays a zombie
    /// until its parent waits for it, and <c>kill</c> still reaches it.
    /// </summary>
    public static bool PidAlive(long pid)
    {
        if (pid <= 0 || pid > int.MaxValue)
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            var handle = OpenProcess(ProcessQueryLimitedInformation, false, (uint)pid);
            if (handle == IntPtr.Zero)
            {
                return false;
            }

            try
            {
                return GetExitCodeProcess(handle, out var code) && code == StillActive;
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        if (kill((int)pid, 0) != 0 && Marshal.GetLastPInvokeError() != Eperm)
        {
            return false;
        }

        return !IsZombie(pid);
    }

    /// <summary><c>boot_time</c>: when the system started (Unix seconds), if it can be found. Read once.</summary>
    public static double? BootTime() => Boot.Value;

    /// <summary><c>process_start</c>: when the process started (Unix seconds); Windows only, as in Python.</summary>
    public static double? ProcessStart(long pid)
    {
        if (!OperatingSystem.IsWindows() || pid <= 0 || pid > int.MaxValue)
        {
            return null;
        }

        var handle = OpenProcess(ProcessQueryLimitedInformation, false, (uint)pid);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            if (!GetProcessTimes(handle, out var creation, out _, out _, out _))
            {
                return null;
            }

            return creation / 1e7 - 11644473600;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    /// <summary>
    /// <c>owner_alive</c>: the pid of a lock or pid file if its owner is still alive, else 0. Pids are reused: after a
    /// reboot or a long pause the file may name someone else's process. Such a file is abandoned: written before the
    /// system started, or the process with that pid started more than a minute after the file was written.
    /// </summary>
    public static long OwnerAlive(JsonNode? info)
    {
        if (info is not JsonObject obj)
        {
            return 0;
        }

        var pid = JsonRead.Int(JsonRead.Or(obj["pid"], JsonValue.Create(0))) ?? 0;
        if (!PidAlive(pid))
        {
            return 0;
        }

        var at = Time.ParseIso(JsonRead.Truthy(obj["at"]) ? JsonRead.Str(obj["at"]) : null);
        if (at is { } written)
        {
            var ts = written.ToUnixTimeMilliseconds() / 1000.0;
            if (BootTime() is { } bt && bt != 0 && ts < bt - 60)
            {
                return 0; // written before the system started
            }

            if (ProcessStart(pid) is { } st && st != 0 && st > ts + 60)
            {
                return 0; // the process with this pid started later than the file was written
            }
        }

        return pid;
    }

    private static bool IsZombie(long pid)
    {
        // The state is the field after the closing parenthesis of the command name in /proc/<pid>/stat.
        try
        {
            var stat = File.ReadAllText($"/proc/{pid}/stat");
            var close = stat.LastIndexOf(')');
            return close >= 0 && close + 2 < stat.Length && stat[close + 2] == 'Z';
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static double? ReadBootTime()
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                return now - Environment.TickCount64 / 1000.0;
            }

            if (File.Exists("/proc/uptime"))
            {
                var uptime = File.ReadAllText("/proc/uptime").Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
                return now - double.Parse(uptime, CultureInfo.InvariantCulture);
            }

            using var sysctl = Process.Start(new ProcessStartInfo("sysctl", "-n kern.boottime")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
            });
            if (sysctl is null)
            {
                return null;
            }

            var output = sysctl.StandardOutput.ReadToEnd();
            sysctl.WaitForExit(5000);
            var m = BootSeconds().Match(output);
            return m.Success ? double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException
            or System.ComponentModel.Win32Exception or IndexOutOfRangeException or InvalidOperationException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"sec = (\d+)")]
    private static partial Regex BootSeconds();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(IntPtr process, out long creation, out long exit, out long kernel,
        out long user);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("libc", SetLastError = true)]
#pragma warning disable IDE1006, SA1300 // the name of the C function
    private static extern int kill(int pid, int signal);
#pragma warning restore IDE1006, SA1300
}
