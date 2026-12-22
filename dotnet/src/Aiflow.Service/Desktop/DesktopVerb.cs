using System.Diagnostics;
using System.Globalization;
using System.Text;
using Aiflow.Core;
using Aiflow.Tools;

namespace Aiflow.Service.Desktop;

/// <summary>The program that <c>aiflow desktop</c> starts: argv, folder, whole environment and where its output goes.</summary>
/// <param name="Args">The program and its arguments.</param>
/// <param name="Cwd">The working folder.</param>
/// <param name="Env">The whole environment of the program.</param>
/// <param name="LogPath">The file its stdout and stderr are appended to (stdin empty); null: the stdio of this process.</param>
public sealed record DesktopChild(IReadOnlyList<string> Args, string Cwd, IReadOnlyDictionary<string, string> Env, string? LogPath);

/// <summary>What <see cref="DesktopVerb"/> takes from outside; the defaults are the real ones, tests give fakes.</summary>
public sealed record DesktopVerbSeams
{
    /// <summary>Starts the child and waits for it; → its exit code.</summary>
    public Func<DesktopChild, int> Spawn { get; init; } = DesktopVerb.SpawnAndWait;

    /// <summary>Reads an environment variable of this process.</summary>
    public Func<string, string?> Variable { get; init; } = Environment.GetEnvironmentVariable;

    /// <summary>The environment of the child (<see cref="ClaudeEnv.Env"/>); the verb adds its own PATH.</summary>
    public Func<Dictionary<string, string>> Environ { get; init; } = () => ClaudeEnv.Env();

    /// <summary>The aiflow home.</summary>
    public Func<string> Home { get; init; } = AiflowPaths.Home;

    /// <summary>The binary that runs the mode: this executable.</summary>
    public Func<string?> Exe { get; init; } = () => Environment.ProcessPath;

    /// <summary>The time of the log line.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>
    /// <c>open</c> without a child: the running service of the home opened its window (<see cref="ServiceState.ShowRunning"/>);
    /// false: <c>up --open</c> starts it.
    /// </summary>
    // the full version: a running pre-release service compares its build with it
    public Func<string, bool> ShowRunning { get; init; } = home => ServiceState.ShowRunning(home, BuildInfo.Current);

    /// <summary>
    /// <c>url</c>: lets any process take the foreground before the child starts (<see cref="IWindowFocus.AllowAnyForeground"/>),
    /// so the right of the click goes on to <c>aiflow url</c> and from it to the service.
    /// </summary>
    public Action AllowForeground { get; init; } = WindowFocus.Instance.AllowAnyForeground;
}

/// <summary>
/// <c>aiflow desktop &lt;mode&gt;</c>: the command of the desktop entries (the autostart, the <c>aiflow://</c> handler,
/// the Start menu shortcut, the MCP entry of the Claude app). The system starts them with a short environment: the verb
/// runs this binary again as a separate process with the PATH of a login shell, the output of the background modes
/// appended to <c>service.log</c>. Modes: <c>service</c>, <c>open</c> (<c>show</c> to the running service, else
/// <c>up --open</c>), <c>url &lt;address&gt;</c>, <c>mcp</c>.
/// </summary>
public static class DesktopVerb
{
    private static readonly HashSet<string> Modes = new(StringComparer.Ordinal) { "service", "open", "url", "mcp" };

    /// <summary>Runs the verb with the arguments after <c>desktop</c>; → the exit code.</summary>
    public static int Run(IReadOnlyList<string> args, TextWriter stderr, DesktopVerbSeams? seams = null)
    {
        seams ??= new DesktopVerbSeams();
        if (args.Count == 0 || !Modes.Contains(args[0]) || (args[0] == "url" && args.Count != 2)
            || (args[0] is "service" or "open" or "mcp" && args.Count != 1))
        {
            stderr.Write("usage: aiflow desktop {service|open|url <address>|mcp}\n");
            return 2;
        }

        var mode = args[0];
        if (seams.Exe() is not { Length: > 0 } exe)
        {
            stderr.Write("aiflow: the aiflow executable is not found\n");
            return 1;
        }

        var home = seams.Home();
        Directory.CreateDirectory(home);
        List<string> verbArgs = mode switch
        {
            "service" => ["service"],
            "open" => ["up", "--open"],
            "url" => ["url", args[1]],
            _ => ["mcp"],
        };
        var env = seams.Environ();
        var pathKey = env.Keys.FirstOrDefault(k => string.Equals(k, "PATH", StringComparison.OrdinalIgnoreCase)) ?? "PATH";
        env[pathKey] = ClaudeEnv.DedupePath(env.GetValueOrDefault(pathKey, string.Empty) + Path.PathSeparator
            + (seams.Variable("PATH") ?? string.Empty));

        if (mode is "service" or "open" or "url")
        {
            var log = Path.Combine(home, "service.log");
            AppendLog(log, $"{Stamp(seams)} {Label(mode)}: {exe} {BuildInfo.Current}\n");
            if (mode == "open" && seams.ShowRunning(home))
            {
                return 0; // the running service opened the window: no second aiflow
            }

            if (mode == "url")
            {
                // a click on a notification: this process may take the foreground, the service may not
                seams.AllowForeground();
            }

            return seams.Spawn(new DesktopChild([exe, .. verbArgs], home, env, log));
        }

        // stdout is the MCP channel: the binary line goes to stderr, the Claude app writes it to the server log
        stderr.Write($"aiflow mcp: {exe} {BuildInfo.Current}\n");
        stderr.Flush();
        return seams.Spawn(new DesktopChild([exe, .. verbArgs], Directory.GetCurrentDirectory(), env, null));
    }

    private static string Label(string mode) => mode switch
    {
        "open" => "ярлык",
        "url" => "адрес",
        _ => "автозапуск",
    };

    // the local time with its offset: 2026-01-02T03:04:05+0300
    private static string Stamp(DesktopVerbSeams seams)
    {
        var now = seams.Clock.GetLocalNow();
        var offset = now.Offset;
        var sign = offset < TimeSpan.Zero ? '-' : '+';
        offset = offset.Duration();
        return now.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture)
            + string.Create(CultureInfo.InvariantCulture, $"{sign}{offset.Hours:00}{offset.Minutes:00}");
    }

    // the running service keeps service.log open for writing: the line is appended next to it, not after it
    private static void AppendLog(string path, string line)
    {
        using var log = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        log.Write(new UTF8Encoding(false).GetBytes(line));
    }

    /// <summary>
    /// The real start: with a log the child gets an empty stdin, no window and its output appended to the log; without
    /// one it shares this console (Ctrl+C goes to it, this process waits). → the exit code of the child.
    /// </summary>
    public static int SpawnAndWait(DesktopChild child)
    {
        var info = new ProcessStartInfo(child.Args[0]) { WorkingDirectory = child.Cwd, UseShellExecute = false };
        foreach (var arg in child.Args.Skip(1))
        {
            info.ArgumentList.Add(arg);
        }

        info.Environment.Clear();
        foreach (var (key, value) in child.Env)
        {
            info.Environment[key] = value;
        }

        if (child.LogPath is null)
        {
            ConsoleCancelEventHandler ignore = (_, e) => e.Cancel = true;
            Console.CancelKeyPress += ignore;
            try
            {
                using var process = Process.Start(info) ?? throw new InvalidOperationException($"could not start {child.Args[0]}");
                process.WaitForExit();
                return process.ExitCode;
            }
            finally
            {
                Console.CancelKeyPress -= ignore;
            }
        }

        info.CreateNoWindow = true;
        info.RedirectStandardInput = true;
        info.RedirectStandardOutput = true;
        info.RedirectStandardError = true;
        using var log = new FileStream(child.LogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        using var p = Process.Start(info) ?? throw new InvalidOperationException($"could not start {child.Args[0]}");
        p.StandardInput.Close();
        var gate = new object();
        void Pump(Stream from)
        {
            var buffer = new byte[8192];
            int n;
            while ((n = from.Read(buffer, 0, buffer.Length)) > 0)
            {
                lock (gate)
                {
                    log.Write(buffer, 0, n);
                    log.Flush();
                }
            }
        }

        var output = Task.Run(() => Pump(p.StandardOutput.BaseStream));
        var errors = Task.Run(() => Pump(p.StandardError.BaseStream));
        p.WaitForExit();
        // a detached grandchild may hold the pipes open: what it writes after the child is gone is not waited for
        Task.WaitAll([output, errors], TimeSpan.FromSeconds(5));
        return p.ExitCode;
    }
}
