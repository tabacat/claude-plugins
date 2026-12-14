using System.ComponentModel;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Queue.Dispatch;

/// <summary>
/// The processes of <c>aiflow serve</c> that the pass of the queue keeps (<c>aiflow_serve.py</c>): <see cref="Check"/>
/// restarts a dead process up to <see cref="RestartsMax"/> times and stops all of them when the task is over,
/// <see cref="Stop"/>, <see cref="Spawn"/>, <see cref="Kill"/> and <see cref="LogTail"/> with their helpers. The files
/// (<c>serve.json</c>, <c>serve.lock</c>) are the Python ones, so either engine can keep a process the other started.
/// The command <c>aiflow serve</c> itself (<c>cmd_serve</c>, <c>start</c>, <c>wait_ready</c>, <c>free_port</c>, the
/// port range) is ported by <c>dotnet-service</c>; it calls <see cref="Spawn"/> and <see cref="Kill"/>, so they are public.
/// </summary>
public static partial class ServeProcesses
{
    /// <summary><c>RESTARTS_MAX</c>: how many times a dead process is restarted before a person is told.</summary>
    public const int RestartsMax = 3;

    private const uint CreateNoWindow = 0x08000000;
    private const uint CreateNewProcessGroup = 0x00000200;
    private const uint CreateUnicodeEnvironment = 0x00000400;
    private const uint CreateBreakawayFromJob = 0x01000000;
    private const int StartfUsestdhandles = 0x100;
    private const uint Th32csSnapprocess = 0x2;

    /// <summary><c>_lock</c>: <c>serve.lock</c> of the task, taken for up to 30 s; the caller releases it.</summary>
    public static FileLock Lock(Store store, string tid)
    {
        Directory.CreateDirectory(Path.Combine(store.Runs, tid));
        var lck = new FileLock(Path.Combine(store.Runs, tid, "serve.lock"), staleMinutes: 5);
        if (!lck.Acquire(30))
        {
            throw new AiflowError(Lang.L("serve.json занят другим процессом дольше 30 с",
                "serve.json is busy for more than 30 s"));
        }

        return lck;
    }

    /// <summary><c>port_open</c>: someone listens on the port of this machine, on 127.0.0.1 or ::1 (node 17+ uses ::1).</summary>
    public static bool PortOpen(int port)
    {
        foreach (var address in new[] { IPAddress.Loopback, IPAddress.IPv6Loopback })
        {
            try
            {
                using var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                using var timeout = new CancellationTokenSource(300);
                socket.ConnectAsync(new IPEndPoint(address, port), timeout.Token).AsTask().GetAwaiter().GetResult();
                if (socket.Connected)
                {
                    return true;
                }
            }
            catch (Exception e) when (e is SocketException or OperationCanceledException or ObjectDisposedException
                or ArgumentException or InvalidOperationException)
            {
                // no listener on this address: try the next one
            }
        }

        return false;
    }

    /// <summary>
    /// <c>spawn</c>: runs <paramref name="command"/> through the shell, apart from the calling session: its own process
    /// and process group, its output appended to <paramref name="log"/>. On Windows it first tries to leave the job of
    /// the session too (else stopping the session kills the server); when the job forbids it, the pass restarts the
    /// process itself (<see cref="Check"/>). → the pid.
    /// </summary>
    public static int Spawn(string command, string cwd, int port, string log)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(log))!);
        using (var header = new FileStream(log, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
        {
            var bytes = new UTF8Encoding(false).GetBytes($"\n{Time.Iso()} $ {command}\n");
            header.Write(bytes);
        }

        var env = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry item in Environment.GetEnvironmentVariables())
        {
            env[(string)item.Key] = (string?)item.Value ?? string.Empty;
        }

        env["PORT"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        env["PYTHONUTF8"] = "1";
        env["BROWSER"] = "none";
        return OperatingSystem.IsWindows() ? SpawnWindows(command, cwd, log, env) : SpawnPosix(command, cwd, log, env);
    }

    /// <summary>
    /// A shell command apart from the calling process, as <see cref="Spawn"/> starts it (own group or session, the job
    /// left on Windows when allowed, output appended to <paramref name="log"/>), but with the environment
    /// <paramref name="env"/> as given and no header line: the start of the aiflow service. → the pid.
    /// </summary>
    public static int SpawnDetached(string command, string cwd, string log, IDictionary<string, string> env)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(log))!);
        return OperatingSystem.IsWindows() ? SpawnWindows(command, cwd, log, env) : SpawnPosix(command, cwd, log, env);
    }

    /// <summary><c>port_pids</c>: who listens on the port (Windows, netstat): a child that outlived its shell holds the port itself.</summary>
    public static HashSet<int> PortPids(int port)
    {
        var pids = new HashSet<int>();
        if (!OperatingSystem.IsWindows())
        {
            return pids;
        }

        string text;
        try
        {
            text = ProcessRunner.RunTree(["netstat", "-ano", "-p", "TCP"], timeoutSeconds: 15).Stdout
                + ProcessRunner.RunTree(["netstat", "-ano", "-p", "TCPv6"], timeoutSeconds: 15).Stdout;
        }
        catch (Exception e) when (e is IOException or Win32Exception or RunTimeoutException or InvalidOperationException)
        {
            return pids;
        }

        foreach (var line in text.Split('\n'))
        {
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 5 && string.Equals(parts[3], "LISTENING", StringComparison.OrdinalIgnoreCase)
                && parts[1].EndsWith($":{port}", StringComparison.Ordinal)
                && int.TryParse(parts[4], out var pid) && pid != 0 && pid != Environment.ProcessId)
            {
                pids.Add(pid);
            }
        }

        return pids;
    }

    /// <summary><c>parent_pids</c>: pid → pid of its parent (Windows); the parent stays written after it exits.</summary>
    public static Dictionary<int, int> ParentPids()
    {
        var output = new Dictionary<int, int>();
        if (!OperatingSystem.IsWindows())
        {
            return output;
        }

        var snapshot = CreateToolhelp32Snapshot(Th32csSnapprocess, 0);
        if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
        {
            return output;
        }

        try
        {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>(), ExeFile = new byte[260] };
            for (var ok = Process32First(snapshot, ref entry); ok; ok = Process32Next(snapshot, ref entry))
            {
                output[(int)entry.ProcessId] = (int)entry.ParentProcessId;
            }
        }
        finally
        {
            CloseHandle(snapshot);
        }

        return output;
    }

    /// <summary><c>descends_from</c>: <paramref name="root"/> is among the ancestors of <paramref name="pid"/> (12 steps).</summary>
    public static bool DescendsFrom(int pid, int root, IReadOnlyDictionary<int, int> parents)
    {
        for (var i = 0; i < 12; i++)
        {
            pid = parents.GetValueOrDefault(pid, 0);
            if (pid == 0)
            {
                return false;
            }

            if (pid == root)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// <c>kill</c>: kills the process with its children. POSIX: the whole group, even when its leader (the shell) is
    /// gone. Windows: the tree with taskkill; a server that outlived its shell is found by the port, and only when it
    /// descends from this shell (a stranger may hold the port). OS errors are swallowed.
    /// </summary>
    public static void Kill(long pid, int? port = null, bool leaderAlive = true)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (pid != 0 && leaderAlive)
                {
                    // the pid of a shell that is gone may belong to a stranger now
                    ProcessRunner.RunTree(["taskkill", "/PID", pid.ToString(System.Globalization.CultureInfo.InvariantCulture), "/T", "/F"],
                        timeoutSeconds: 30);
                }

                var owners = port is > 0 && pid != 0 ? PortPids(port.Value) : [];
                var parents = owners.Count > 0 ? ParentPids() : [];
                foreach (var other in owners)
                {
                    if (DescendsFrom(other, (int)pid, parents))
                    {
                        ProcessRunner.RunTree(["taskkill", "/PID", other.ToString(System.Globalization.CultureInfo.InvariantCulture), "/T", "/F"],
                            timeoutSeconds: 30);
                    }
                }
            }
            else if (pid != 0 && (leaderAlive || (port is > 0 && PortOpen(port.Value))))
            {
                if (killpg((int)pid, 15) != 0)
                {
                    return; // no such group (or not ours): nothing to wait for
                }

                for (var i = 0; i < 30; i++)
                {
                    Thread.Sleep(100);
                    if (killpg((int)pid, 0) != 0)
                    {
                        return;
                    }
                }

                killpg((int)pid, 9);
            }
        }
        catch (Exception e) when (e is IOException or Win32Exception or RunTimeoutException or InvalidOperationException
            or UnauthorizedAccessException)
        {
            // as in Python: a process that cannot be killed is not an error of the pass
        }
    }

    /// <summary><c>log_tail</c>: the last <paramref name="lines"/> lines of the log; empty when it cannot be read.</summary>
    public static string LogTail(string path, int lines = 15)
    {
        string text;
        try
        {
            text = new UTF8Encoding(false).GetString(File.ReadAllBytes(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }

        var all = LineBreak().Split(text).ToList();
        if (all.Count > 0 && all[^1].Length == 0)
        {
            all.RemoveAt(all.Count - 1); // splitlines has no empty line after the last break
        }

        return string.Join('\n', lines > 0 ? all.TakeLast(lines) : all);
    }

    /// <summary><c>stop</c>: stops the processes of the task (all, or one by name) and drops them from serve.json. → the names.</summary>
    public static List<string> Stop(Store store, string tid, string? name = null)
    {
        var path = ServeFile.ServePath(store, tid);
        if (!File.Exists(path))
        {
            return [];
        }

        var lck = Lock(store, tid);
        try
        {
            var data = ServeFile.Entries(store, tid);
            var names = data.Select(x => x.Key).Where(n => name is null || n == name).ToList();
            foreach (var n in names)
            {
                var e = (JsonObject)data[n]!;
                data.Remove(n);
                Kill(IntOf(e["pid"]), PortOf(e), ServeFile.Alive(e));
            }

            if (data.Count > 0)
            {
                PyJson.Write(path, data);
            }
            else
            {
                File.Delete(path);
            }

            return names;
        }
        finally
        {
            lck.Release();
        }
    }

    /// <summary>
    /// <c>check</c>: a pass over the processes of the task. A finished task gets all of them stopped; a dead process of a
    /// running task is restarted (up to <see cref="RestartsMax"/> times). → the events <c>(kind, text)</c>.
    /// </summary>
    public static List<(string Kind, string Text)> Check(Store store, string tid, bool finished)
    {
        var path = ServeFile.ServePath(store, tid);
        if (!File.Exists(path))
        {
            return [];
        }

        if (finished)
        {
            var names = Stop(store, tid);
            return names.Count > 0
                ? [("serve", Lang.L($"{tid}: задача закончена — остановлены {string.Join(", ", names)}",
                    $"{tid}: the task is finished — stopped {string.Join(", ", names)}"))]
                : [];
        }

        var events = new List<(string, string)>();
        var lck = Lock(store, tid);
        try
        {
            var data = ServeFile.Entries(store, tid);
            var changed = false;
            foreach (var (n, node) in data)
            {
                var e = (JsonObject)node!;
                if (Py.AsString(e["status"]) != "running" || ServeFile.Alive(e))
                {
                    continue;
                }

                var age = Time.AgeMinutes(Py.AsString(e["at"]));
                if (age < 2)
                {
                    continue; // just started: aiflow serve still waits for its port and tells if it died
                }

                if (PortOpen((int)IntOf(e["port"])))
                {
                    continue; // the shell is gone, the server lives and holds the port: a second one cannot start on it
                }

                changed = true;
                if (age > 30)
                {
                    e["restarts"] = 0; // it worked long: the earlier failures do not count
                }

                if (IntOf(e["restarts"]) >= RestartsMax)
                {
                    e["status"] = "failed";
                    events.Add(("error", Lang.L(
                        $"{tid}: процесс {n} падает раз за разом — больше не перезапускаю. Журнал: {Py.Str(e["log"])}",
                        $"{tid}: the process {n} keeps exiting — no more restarts. Log: {Py.Str(e["log"])}")));
                    continue;
                }

                if (!Directory.Exists(Py.Truthy(e["cwd"]) ? Py.Str(e["cwd"]) : "."))
                {
                    e["status"] = "failed";
                    events.Add(("error", Lang.L(
                        $"{tid}: процесс {n} остановился, а его папки {Py.Str(e["cwd"])} уже нет — не перезапускаю",
                        $"{tid}: the process {n} stopped, and its folder {Py.Str(e["cwd"])} is gone — not restarting")));
                    continue;
                }

                e["pid"] = Spawn(Py.Str(e["cmd"]), Py.Str(e["cwd"]), (int)IntOf(e["port"]), Py.Str(e["log"]));
                e["at"] = Time.Iso();
                e["restarts"] = IntOf(e["restarts"]) + 1;
                events.Add(("serve", Lang.L($"{tid}: процесс {n} остановился — перезапущен ({Py.Str(e["url"])})",
                    $"{tid}: the process {n} stopped — restarted ({Py.Str(e["url"])})")));
            }

            if (changed)
            {
                PyJson.Write(path, data);
            }
        }
        finally
        {
            lck.Release();
        }

        return events;
    }

    // int(e.get(key) or 0)
    private static long IntOf(JsonNode? node) => Py.Truthy(node) ? Py.Int(node) ?? 0 : 0;

    // int(e.get("port") or 0) or None
    private static int? PortOf(JsonObject e) => IntOf(e["port"]) is var p and not 0 ? (int)p : null;

    private static int SpawnPosix(string command, string cwd, string log, IDictionary<string, string> env)
    {
        // setsid makes the shell the leader of its own session and group: Kill ends the group by this pid.
        // Without setsid the shell would stay in the caller's group and Kill could not end it: fail instead.
        const string Script = "exec setsid /bin/sh -c \"$1\" >>\"$2\" 2>&1 </dev/null";
        var onPath = (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Any(dir => File.Exists(Path.Combine(dir, "setsid")));
        if (!onPath)
        {
            throw new IOException("setsid is not found: cannot start the process in its own session");
        }

        var info = new System.Diagnostics.ProcessStartInfo("/bin/sh")
        {
            WorkingDirectory = cwd,
            UseShellExecute = false,
        };
        foreach (var arg in new[] { "-c", Script, "sh", command, log })
        {
            info.ArgumentList.Add(arg);
        }

        foreach (var (key, value) in env)
        {
            info.Environment[key] = value;
        }

        using var process = System.Diagnostics.Process.Start(info)
            ?? throw new IOException($"cannot start {command}");
        return process.Id;
    }

    private static int SpawnWindows(string command, string cwd, string log, IDictionary<string, string> env)
    {
        var comspec = Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe";
        var line = new StringBuilder($"{comspec} /c \"{command}\"");
        var block = string.Concat(env.Select(x => $"{x.Key}={x.Value}\0")) + "\0";
        var envPointer = Marshal.StringToHGlobalUni(block);
        var input = IntPtr.Zero;
        var output = IntPtr.Zero;
        try
        {
            input = OpenInheritable("NUL", 0x80000000, 3, 3); // GENERIC_READ, OPEN_EXISTING
            output = OpenInheritable(log, 0x4, 4, 7); // FILE_APPEND_DATA, OPEN_ALWAYS
            var startup = new StartupInfo
            {
                Size = Marshal.SizeOf<StartupInfo>(),
                Flags = StartfUsestdhandles,
                StdInput = input,
                StdOutput = output,
                StdError = output,
            };
            var flags = CreateNoWindow | CreateNewProcessGroup | CreateUnicodeEnvironment;
            if (!CreateProcessW(null, line, IntPtr.Zero, IntPtr.Zero, true, flags | CreateBreakawayFromJob, envPointer, cwd,
                ref startup, out var info) && !CreateProcessW(null, line, IntPtr.Zero, IntPtr.Zero, true, flags,
                envPointer, cwd, ref startup, out info))
            {
                throw new IOException($"cannot start {command}", new Win32Exception(Marshal.GetLastWin32Error()));
            }

            CloseHandle(info.Process);
            CloseHandle(info.Thread);
            return info.ProcessId;
        }
        finally
        {
            Marshal.FreeHGlobal(envPointer);
            if (input != IntPtr.Zero)
            {
                CloseHandle(input);
            }

            if (output != IntPtr.Zero)
            {
                CloseHandle(output);
            }
        }
    }

    private static IntPtr OpenInheritable(string path, uint access, uint disposition, uint share)
    {
        var attributes = new SecurityAttributes { Length = Marshal.SizeOf<SecurityAttributes>(), Inherit = true };
        var handle = CreateFileW(path, access, share, ref attributes, disposition, 0, IntPtr.Zero);
        if (handle == new IntPtr(-1))
        {
            throw new IOException($"cannot open {path}", new Win32Exception(Marshal.GetLastWin32Error()));
        }

        return handle;
    }

    // Python's str.splitlines breaks
    [GeneratedRegex(@"\r\n|[\n\r\v\f\x1c\x1d\x1e\x85\u2028\u2029]")]
    private static partial Regex LineBreak();

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr Descriptor;
        [MarshalAs(UnmanagedType.Bool)]
        public bool Inherit;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string? Reserved;
        public string? Desktop;
        public string? Title;
        public int X;
        public int Y;
        public int XSize;
        public int YSize;
        public int XCountChars;
        public int YCountChars;
        public int FillAttribute;
        public int Flags;
        public short ShowWindow;
        public short Reserved2Size;
        public IntPtr Reserved2;
        public IntPtr StdInput;
        public IntPtr StdOutput;
        public IntPtr StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process;
        public IntPtr Thread;
        public int ProcessId;
        public int ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint ProcessId;
        public UIntPtr DefaultHeapId;
        public uint ModuleId;
        public uint Threads;
        public uint ParentProcessId;
        public int PriorityClassBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 260)]
        public byte[] ExeFile;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateProcessW(string? application, StringBuilder commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint flags, IntPtr environment,
        string? directory, ref StartupInfo startup, out ProcessInformation information);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string path, uint access, uint share, ref SecurityAttributes attributes,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);

    [DllImport("kernel32.dll", EntryPoint = "Process32First")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32First(IntPtr snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", EntryPoint = "Process32Next")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32Next(IntPtr snapshot, ref ProcessEntry entry);

    [DllImport("libc", SetLastError = true)]
#pragma warning disable IDE1006, SA1300 // the name of the C function
    private static extern int killpg(int group, int signal);
#pragma warning restore IDE1006, SA1300
}
