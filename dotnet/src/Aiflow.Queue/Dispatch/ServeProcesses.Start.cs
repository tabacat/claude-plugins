using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Queue.Dispatch;

/// <summary>
/// The starting part of <c>aiflow_serve.py</c> for the command <c>aiflow serve</c>: <see cref="Start"/>,
/// <see cref="WaitReady"/>, the free port of the range and the checks of the name and the command line.
/// </summary>
public static partial class ServeProcesses
{
    /// <summary><c>PORT_FIRST</c>: the free port is looked for from the default port of vite.</summary>
    public const int PortFirst = 5173;

    /// <summary><c>PORT_LAST</c>.</summary>
    public const int PortLast = 5299;

    /// <summary><c>port_free</c>: nobody listens on the port and it can be bound on <c>127.0.0.1</c>.</summary>
    public static bool PortFree(int port)
    {
        if (PortOpen(port))
        {
            return false;
        }

        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            socket.Bind(new IPEndPoint(IPAddress.Loopback, port));
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    /// <summary>
    /// <c>taken_ports</c>: the ports written for the live processes of every task of the project; a process may not have
    /// opened its port yet.
    /// </summary>
    public static HashSet<int> TakenPorts(Store store)
    {
        var taken = new HashSet<int>();
        if (!Directory.Exists(store.Runs))
        {
            return taken;
        }

        foreach (var dir in Directory.EnumerateDirectories(store.Runs))
        {
            var file = Path.Combine(dir, "serve.json");
            if (!File.Exists(file))
            {
                continue;
            }

            foreach (var (_, node) in JsonRead.Or(AiflowJson.Read(file), null) as JsonObject ?? [])
            {
                if (node is JsonObject e && JsonRead.Truthy(e["port"]) && ServeFile.Alive(e))
                {
                    taken.Add((int)IntOf(e["port"]));
                }
            }
        }

        return taken;
    }

    /// <summary><c>free_port</c>: the first port of <see cref="PortFirst"/>..<see cref="PortLast"/> that is free and not taken.</summary>
    public static int FreePort(Store store)
    {
        var taken = TakenPorts(store);
        for (var port = PortFirst; port <= PortLast; port++)
        {
            if (!taken.Contains(port) && PortFree(port))
            {
                return port;
            }
        }

        throw new AiflowError(Lang.L($"нет свободного порта в {PortFirst}–{PortLast}", $"no free port in {PortFirst}-{PortLast}"));
    }

    /// <summary><c>check_name</c>: the name of the process (<c>dev</c> by default), 1..32 of <c>a-z 0-9 - _</c>.</summary>
    public static string CheckName(string? name)
    {
        var n = (string.IsNullOrEmpty(name) ? "dev" : name).Trim().ToLowerInvariant();
        if (n.Length == 0 || n.Length > 32 || !NameOk().IsMatch(n))
        {
            var repr = PyRepr(n);
            throw new AiflowError(Lang.L($"имя процесса {repr}: латиница, цифры, - и _", $"process name {repr}: Latin letters, digits, - and _"));
        }

        return n;
    }

    /// <summary>
    /// <c>join_command</c>: the words of the command after <c>--</c> back into one line for the shell, quoted where
    /// needed (<c>subprocess.list2cmdline</c> on Windows, <c>shlex.join</c> elsewhere).
    /// </summary>
    public static string JoinCommand(IReadOnlyList<string> parts) =>
        OperatingSystem.IsWindows() ? ListToCommandLine(parts) : string.Join(' ', parts.Select(ShellQuote));

    /// <summary><c>subprocess.list2cmdline</c>: the quoting rules of the MS C runtime.</summary>
    public static string ListToCommandLine(IReadOnlyList<string> parts)
    {
        var result = new StringBuilder();
        foreach (var arg in parts)
        {
            var backslashes = 0;
            if (result.Length > 0)
            {
                result.Append(' ');
            }

            var quote = arg.Length == 0 || arg.Contains(' ', StringComparison.Ordinal) || arg.Contains('\t', StringComparison.Ordinal);
            if (quote)
            {
                result.Append('"');
            }

            foreach (var ch in arg)
            {
                if (ch == '\\')
                {
                    backslashes++;
                }
                else if (ch == '"')
                {
                    result.Append('\\', backslashes * 2).Append("\\\"");
                    backslashes = 0;
                }
                else
                {
                    result.Append('\\', backslashes).Append(ch);
                    backslashes = 0;
                }
            }

            result.Append('\\', backslashes);
            if (quote)
            {
                result.Append('\\', backslashes).Append('"');
            }
        }

        return result.ToString();
    }

    /// <summary><c>shlex.quote</c>.</summary>
    public static string ShellQuote(string s)
    {
        if (s.Length == 0)
        {
            return "''";
        }

        return ShellUnsafe().IsMatch(s) ? "'" + s.Replace("'", "'\"'\"'", StringComparison.Ordinal) + "'" : s;
    }

    /// <summary>
    /// <c>start</c>: starts (or restarts) the process <paramref name="name"/> of the task. <c>{port}</c> in the command is
    /// the port, which is also in <c>PORT</c>. Without <paramref name="port"/> a restart keeps the old port (the address
    /// of the user stays the same), else a free one is taken. → the entry of <c>serve.json</c>.
    /// </summary>
    public static JsonObject Start(Store store, string tid, string? name, string command, string cwd, int? port = null)
    {
        var n = CheckName(name);
        if (command.Trim().Length == 0)
        {
            throw new AiflowError(Lang.L("нет команды: aiflow serve <id> -- <команда> или dev_server в .aiflow/config.json",
                "no command: aiflow serve <id> -- <command>, or dev_server in .aiflow/config.json"));
        }

        if (!Directory.Exists(cwd))
        {
            throw new AiflowError(Lang.L($"нет папки {cwd}", $"no folder {cwd}"));
        }

        var lck = Lock(store, tid);
        try
        {
            var data = ServeFile.Entries(store, tid);
            if (data[n] is JsonObject old && old.Count > 0)
            {
                Kill(IntOf(old["pid"]), PortOf(old), ServeFile.Alive(old));
                if (port is null or 0 && PortOf(old) is { } was)
                {
                    // a restart: on the old port, so the address does not change; wait until it is let go
                    for (var i = 0; i < 20; i++)
                    {
                        if (PortFree(was))
                        {
                            port = was;
                            break;
                        }

                        Thread.Sleep(250);
                    }
                }
            }

            var p = port is null or 0 ? FreePort(store) : port.Value;
            var cmd = command.Replace("{port}", p.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            var log = Path.Combine(store.Runs, tid, $"serve-{n}.log");
            var pid = Spawn(cmd, cwd, p, log);
            var entry = new JsonObject
            {
                ["name"] = n,
                ["command"] = command,
                ["cmd"] = cmd,
                ["cwd"] = cwd,
                ["port"] = p,
                ["url"] = $"http://localhost:{p}/",
                ["pid"] = pid,
                ["at"] = Time.Iso(),
                ["status"] = "running",
                ["log"] = log,
                ["restarts"] = 0,
            };
            data[n] = entry.DeepClone();
            AiflowJson.Write(ServeFile.ServePath(store, tid), data);
            return entry;
        }
        finally
        {
            lck.Release();
        }
    }

    /// <summary><c>wait_ready</c>: waits until the process opens its port. → <c>ready</c>, <c>exited</c> or <c>timeout</c>.</summary>
    public static string WaitReady(JsonObject entry, double seconds)
    {
        var watch = Stopwatch.StartNew();
        var port = (int)IntOf(entry["port"]);
        while (true)
        {
            if (PortOpen(port))
            {
                return "ready";
            }

            if (!ServeFile.Alive(entry))
            {
                return "exited";
            }

            if (watch.Elapsed.TotalSeconds >= Math.Max(0, seconds))
            {
                return "timeout";
            }

            Thread.Sleep(500);
        }
    }

    // repr() of a str: single quotes unless the text holds one and no double quote
    private static string PyRepr(string s)
    {
        var q = s.Contains('\'', StringComparison.Ordinal) && !s.Contains('"', StringComparison.Ordinal) ? '"' : '\'';
        var body = s.Replace("\\", "\\\\", StringComparison.Ordinal);
        if (q == '\'')
        {
            body = body.Replace("'", "\\'", StringComparison.Ordinal);
        }

        return q + body + q;
    }

    [GeneratedRegex(@"^[a-z0-9_-]+\z")]
    private static partial Regex NameOk();

    // shlex: anything but these is unsafe in a shell word
    [GeneratedRegex(@"[^\w@%+=:,./-]", RegexOptions.ECMAScript)]
    private static partial Regex ShellUnsafe();
}
