using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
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

    /// <summary>The Python of the fallback (<see cref="PythonLauncher.Current"/>), or null.</summary>
    public Func<string?> Python { get; init; } = PythonLauncher.Current;

    /// <summary><c>os.environ.get</c>.</summary>
    public Func<string, string?> Variable { get; init; } = Environment.GetEnvironmentVariable;

    /// <summary>The environment of the child before the variables of the launcher (<c>claude_env()</c>).</summary>
    public Func<Dictionary<string, string>> Environ { get; init; } = () => ClaudeEnv.Env();

    /// <summary>The aiflow home.</summary>
    public Func<string> Home { get; init; } = AiflowPaths.Home;

    /// <summary>The operating system is Windows (<c>aiflow.exe</c>, <c>bin/aiflow.cmd</c>).</summary>
    public bool Windows { get; init; } = OperatingSystem.IsWindows();

    /// <summary>The time of the log line.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;
}

/// <summary>
/// <c>aiflow desktop --cache &lt;dir&gt; --root &lt;dir&gt; &lt;mode&gt; [args…]</c>: what <c>launcher.py</c> and
/// <c>mcp_launcher.py</c> do, for the entries of the <c>dotnet</c> engine. It takes the newest install of the plugin
/// from the folder of the installs and runs that install's binary (or, without one, its <c>bin/aiflow</c> wrapper or
/// Python) as a separate process: the binary that the entry names may belong to an install that is gone. Modes:
/// <c>service</c>, <c>open</c> (<c>up --open</c>), <c>url &lt;address&gt;</c>, <c>cli &lt;args…&gt;</c>, <c>mcp</c>.
/// </summary>
public static class DesktopVerb
{
    private static readonly HashSet<string> Modes = new(StringComparer.Ordinal) { "service", "open", "url", "cli", "mcp" };

    /// <summary>Runs the verb with the arguments after <c>desktop</c>; → the exit code.</summary>
    public static int Run(IReadOnlyList<string> args, TextWriter stderr, DesktopVerbSeams? seams = null)
    {
        seams ??= new DesktopVerbSeams();
        string? cache = null, root = null;
        var i = 0;
        for (; i + 1 < args.Count && args[i] is "--cache" or "--root"; i += 2)
        {
            if (args[i] == "--cache")
            {
                cache = args[i + 1];
            }
            else
            {
                root = args[i + 1];
            }
        }

        if (i >= args.Count || !Modes.Contains(args[i]) || (args[i] == "url" && args.Count != i + 2)
            || (args[i] is "service" or "open" or "mcp" && args.Count != i + 1))
        {
            stderr.Write("usage: aiflow desktop --cache <dir> --root <dir> {service|open|url <address>|cli <args…>|mcp}\n");
            return 2;
        }

        var mode = args[i];
        var rest = args.Skip(i + 1).ToList();
        if (Install(cache, root) is not { } install)
        {
            if (mode == "cli")
            {
                stderr.Write("aiflow: the plugin is not installed (claude plugin install aiflow)\n");
                return 1;
            }

            return 0;
        }

        var home = seams.Home();
        Directory.CreateDirectory(home);
        var verbArgs = mode switch
        {
            "service" => ["service"],
            "open" => ["up", "--open"],
            "url" => ["url", rest[0]],
            "mcp" => ["mcp"],
            _ => rest,
        };
        var env = seams.Environ();
        var pathKey = env.Keys.FirstOrDefault(k => string.Equals(k, "PATH", StringComparison.OrdinalIgnoreCase)) ?? "PATH";
        env[pathKey] = ClaudeEnv.DedupePath(env.GetValueOrDefault(pathKey, string.Empty) + Path.PathSeparator
            + (seams.Variable("PATH") ?? string.Empty));
        env[BuildInfo.PluginRootVariable] = install;
        env["PYTHONUTF8"] = "1";

        var (command, name) = Command(install, home, mode, verbArgs, seams);
        var logged = mode is "service" or "open" or "url";
        var log = Path.Combine(home, "service.log");
        if (command is null)
        {
            var line = $"aiflow: no .NET binary for {install} and no Python";
            if (logged)
            {
                AppendLog(log, $"{Stamp(seams)} {Label(mode)}: {line}\n");
            }
            else
            {
                stderr.Write(line + "\n");
            }

            return 1;
        }

        if (logged)
        {
            AppendLog(log, $"{Stamp(seams)} {Label(mode)}: {install} ({name})\n");
            return seams.Spawn(new DesktopChild(command, home, env, log));
        }

        if (mode == "mcp")
        {
            // stdout is the MCP channel: the engine line goes to stderr, the Claude app writes it to the server log
            stderr.Write($"aiflow mcp: {name}\n");
            stderr.Flush();
        }

        return seams.Spawn(new DesktopChild(command, Directory.GetCurrentDirectory(), env, null));
    }

    /// <summary>
    /// The install to run: the newest folder of <paramref name="cache"/> with the manifest of aiflow, by
    /// <see cref="BuildInfo.InstallRank"/>; none: <paramref name="root"/> when it is one; else null.
    /// </summary>
    public static string? Install(string? cache, string? root)
    {
        string? best = null;
        var bestRank = string.Empty;
        if (!string.IsNullOrEmpty(cache) && Directory.Exists(cache))
        {
            foreach (var dir in Directory.GetDirectories(cache).Order(StringComparer.Ordinal))
            {
                if (!IsAiflow(dir))
                {
                    continue;
                }

                var rank = BuildInfo.InstallRank(dir);
                if (best is null || ServiceClient.CompareVersions(rank, bestRank) >= 0)
                {
                    (best, bestRank) = (dir, rank);
                }
            }
        }

        if (best is not null)
        {
            return Path.GetFullPath(best);
        }

        return !string.IsNullOrEmpty(root) && IsAiflow(root) ? Path.GetFullPath(root) : null;
    }

    /// <summary>
    /// The .NET binary of an install (<c>binary()</c> of <c>launcher.py</c>): an install of the plugin cache has it in
    /// <c>&lt;home&gt;/bin/&lt;install folder&gt;</c>, a working copy of the repository in <c>dotnet/artifacts/aiflow</c>.
    /// </summary>
    public static string Binary(string install, string home, bool windows)
    {
        var exe = windows ? "aiflow.exe" : "aiflow";
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(install));
        return BuildInfo.InPluginCache(full)
            ? Path.Combine(home, "bin", Path.GetFileName(full), exe)
            : Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(full)!)!, "dotnet", "artifacts", "aiflow", exe);
    }

    /// <summary>
    /// <c>command()</c> of <c>launcher.py</c>: the binary with the <c>dotnet</c> engine; without it the wrapper
    /// <c>bin/aiflow</c> of the install, only for the modes with constant arguments (it downloads the binary or picks
    /// Python); else Python directly, never through <c>cmd</c> (it breaks the <c>&amp;</c> of an address). → the argv
    /// (null: nothing to run) and the engine for the log.
    /// </summary>
    private static (List<string>? Command, string Name) Command(string install, string home, string mode, List<string> verbArgs,
        DesktopVerbSeams seams)
    {
        if (Engine(home, seams) == "dotnet")
        {
            var exe = Binary(install, home, seams.Windows);
            if (File.Exists(exe))
            {
                return ([exe, .. verbArgs], "dotnet " + exe);
            }

            var wrapper = Path.Combine(install, "bin", seams.Windows ? "aiflow.cmd" : "aiflow");
            if (mode is "service" or "open" && File.Exists(wrapper))
            {
                List<string> run = seams.Windows ? ["cmd", "/d", "/c", wrapper] : [wrapper];
                return ([.. run, .. verbArgs], "dotnet " + wrapper);
            }
        }

        var script = Path.Combine(install, "scripts", mode == "mcp" ? "aiflow_mcp.py" : "aiflow.py");
        if (seams.Python() is not { } python)
        {
            return (null, string.Empty);
        }

        return (mode == "mcp" ? [python, "-X", "utf8", script] : [python, "-X", "utf8", script, .. verbArgs], "python " + script);
    }

    // engine() of launcher.py: AIFLOW_ENGINE, else "engine" of config.json, else dotnet (python only when it is set)
    private static string Engine(string home, DesktopVerbSeams seams) =>
        seams.Variable("AIFLOW_ENGINE") is { Length: > 0 } name ? (name == "python" ? "python" : "dotnet") : DesktopCommands.Engine(home);

    private static bool IsAiflow(string dir)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dir, ".claude-plugin", "plugin.json")));
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String && n.GetString() == "aiflow";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException
            or NotSupportedException)
        {
            return false;
        }
    }

    private static string Label(string mode) => mode switch
    {
        "open" => "ярлык",
        "url" => "адрес",
        _ => "автозапуск",
    };

    // time.strftime("%Y-%m-%dT%H:%M:%S%z") of launcher.py
    private static string Stamp(DesktopVerbSeams seams)
    {
        var now = seams.Clock.GetLocalNow();
        var offset = now.Offset;
        var sign = offset < TimeSpan.Zero ? '-' : '+';
        offset = offset.Duration();
        return now.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture)
            + string.Create(CultureInfo.InvariantCulture, $"{sign}{offset.Hours:00}{offset.Minutes:00}");
    }

    private static void AppendLog(string path, string line) => File.AppendAllText(path, line, new UTF8Encoding(false));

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
