using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Aiflow.Core;

/// <summary>What a finished program gave back (<c>subprocess.CompletedProcess</c>).</summary>
public sealed record ProcessResult(IReadOnlyList<string> Args, int ExitCode, string Stdout, string Stderr)
{
    /// <summary>
    /// The output as the program wrote it: <see cref="Stdout"/> has <c>\n</c> line ends and no bytes that are not UTF-8.
    /// Null when the program was not started (a fake, a refused call).
    /// </summary>
    public byte[]? StdoutBytes { get; init; }
}

/// <summary>The program ran longer than its time limit; it and its children were killed.</summary>
public sealed class RunTimeoutException(IReadOnlyList<string> args, double seconds)
    : Exception($"timeout {seconds} s: {string.Join(' ', args)}")
{
    public IReadOnlyList<string> Args { get; } = args;

    public double Seconds { get; } = seconds;
}

/// <summary>
/// How the ported classes run a program: <see cref="ProcessRunner.Run"/> by default, a fake in tests. Python's
/// tests patch <c>run</c>; this is the same seam as a constructor argument.
/// </summary>
public delegate ProcessResult RunProcess(IReadOnlyList<string> cmd, string? cwd, int timeoutSeconds,
    IReadOnlyDictionary<string, string>? env);

/// <summary>Runs programs with a real time limit (<c>run_tree</c>, <c>run</c>, <c>kill_tree</c> of <c>aiflow_core.py</c>).</summary>
public static class ProcessRunner
{
    /// <summary><see cref="Run"/> as a <see cref="RunProcess"/>.</summary>
    public static readonly RunProcess Default = (cmd, cwd, timeoutSeconds, env) => Run(cmd, cwd, timeoutSeconds, env);

    /// <summary>
    /// Programs that must not run (the test library refuses <c>claude</c>, <c>gh</c> and <c>opencode</c>, as
    /// <c>REAL_TOOLS</c> of the Python tests): <see cref="Which"/> does not find them and starting one throws
    /// <see cref="FileNotFoundException"/>, the same as a program that is not installed.
    /// </summary>
    public static Func<string, bool>? Refuse { get; set; }

    /// <summary>How long a program that ended may keep its output open (a background child holds it) before the call returns.</summary>
    private static readonly TimeSpan OutputGrace = TimeSpan.FromSeconds(5);

    /// <summary>
    /// <c>run_tree</c>: runs <paramref name="cmd"/> and waits; past <paramref name="timeoutSeconds"/> (the input counts
    /// too) the whole process tree is killed and <see cref="RunTimeoutException"/> is thrown. A program that is not found throws
    /// <see cref="FileNotFoundException"/>. <paramref name="env"/>, when given, is the whole environment of the program.
    /// Output is UTF-8 text with <c>\n</c> line ends; no console window opens on Windows. A <c>gh</c> call in a project
    /// with <c>gh_account</c> runs as that account (<see cref="GhAccount.Env"/>); when the account is not signed in,
    /// gh is not started and the result is exit 1 with the hint in stderr.
    /// </summary>
    public static ProcessResult RunTree(IReadOnlyList<string> cmd, string? cwd = null, double timeoutSeconds = 120,
        IReadOnlyDictionary<string, string>? env = null, string? input = null)
    {
        var (accountEnv, error) = GhAccount.Env(cmd, cwd, env);
        if (error.Length > 0)
        {
            return new ProcessResult(cmd, 1, string.Empty, error);
        }

        return Start(cmd, cwd, timeoutSeconds, accountEnv, input);
    }

    /// <summary>
    /// <see cref="RunTree"/> without the <c>gh</c> account layer: <c>subprocess.run</c> of the Python helpers that call
    /// it directly (<c>gh_token</c>, <c>opencode_major</c>).
    /// </summary>
    public static ProcessResult Start(IReadOnlyList<string> cmd, string? cwd = null, double timeoutSeconds = 120,
        IReadOnlyDictionary<string, string>? env = null, string? input = null)
    {
        if (IsRefused(cmd[0]))
        {
            throw new FileNotFoundException(cmd[0], cmd[0]);
        }

        var info = new ProcessStartInfo(cmd[0])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false),
        };
        foreach (var arg in cmd.Skip(1))
        {
            info.ArgumentList.Add(arg);
        }

        if (cwd is not null)
        {
            info.WorkingDirectory = cwd;
        }

        if (env is not null)
        {
            info.Environment.Clear();
            foreach (var (key, value) in env)
            {
                info.Environment[key] = value;
            }
        }

        // A shell that started aiflow keeps its folder in PWD; a child program started in another folder (git in a
        // worktree, claude in the project) that trusts PWD would work in the shell's folder. The child's own shell
        // sets them again; the environment of aiflow itself stays as it is.
        info.Environment.Remove("PWD");
        info.Environment.Remove("OLDPWD");

        Process process;
        try
        {
            process = Process.Start(info) ?? throw new FileNotFoundException(cmd[0]);
        }
        catch (Win32Exception e)
        {
            throw new FileNotFoundException(cmd[0], cmd[0], e);
        }

        using (process)
        {
            // one deadline for the input, the run and the output: each of them can be held up by the program
            var watch = Stopwatch.StartNew();
            var stdout = new PipeOutput(process.StandardOutput.BaseStream);
            var stderr = new PipeOutput(process.StandardError.BaseStream);
            WriteInput(process.StandardInput, input);
            var left = TimeSpan.FromSeconds(timeoutSeconds) - watch.Elapsed;
            if (!process.WaitForExit(left > TimeSpan.Zero ? left : TimeSpan.Zero))
            {
                KillTree(process);
                WaitForEnd(TimeSpan.FromSeconds(10), stdout, stderr); // the killed tree closes its output
                throw new RunTimeoutException(cmd, timeoutSeconds);
            }

            // A background child of the program can keep the output open for hours: what came until now is the output of
            // the program. The child is not killed, some programs start one on purpose.
            WaitForEnd(OutputGrace, stdout, stderr);
            var bytes = stdout.Bytes();
            return new ProcessResult(cmd, process.ExitCode, Text(Decode(bytes)), Text(Decode(stderr.Bytes()))) { StdoutBytes = bytes };
        }
    }

    /// <summary><c>run</c>: <see cref="RunTree"/> whose failures to start or finish are an <see cref="AiflowError"/>.</summary>
    public static ProcessResult Run(IReadOnlyList<string> cmd, string? cwd = null, int timeoutSeconds = 120,
        IReadOnlyDictionary<string, string>? env = null, string? input = null)
    {
        try
        {
            return RunTree(cmd, cwd, timeoutSeconds, env, input);
        }
        catch (FileNotFoundException)
        {
            throw new AiflowError(Lang.L($"не найдено: {cmd[0]}", $"not found: {cmd[0]}"));
        }
        catch (RunTimeoutException)
        {
            var head = string.Join(' ', cmd.Take(3));
            throw new AiflowError(Lang.L($"таймаут {timeoutSeconds} с: {head}", $"timeout {timeoutSeconds} s: {head}"));
        }
    }

    /// <summary><c>need</c>: the full path of a program on <c>PATH</c>; throws <see cref="AiflowError"/> when there is none.</summary>
    public static string Need(string name) =>
        Which(name) ?? throw new AiflowError(Lang.L($"'{name}' не найден в PATH", $"'{name}' not found in PATH"));

    /// <summary>
    /// <c>shutil.which</c>: the first <c>PATH</c> folder that has the program. On Windows a name without an extension
    /// of <c>PATHEXT</c> is tried with each of them; elsewhere the file must be executable. A name with a folder is
    /// checked as it is.
    /// </summary>
    public static string? Which(string name) => Which(name, Environment.GetEnvironmentVariable("PATH"));

    /// <summary><see cref="Which(string)"/> with the folders of <paramref name="path"/> in place of the <c>PATH</c> of the process.</summary>
    public static string? Which(string name, string? path)
    {
        if (IsRefused(name))
        {
            return null;
        }

        var candidates = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            var exts = (Environment.GetEnvironmentVariable("PATHEXT") is { Length: > 0 } pathext ? pathext : ".COM;.EXE;.BAT;.CMD")
                .Split(';', StringSplitOptions.RemoveEmptyEntries);
            if (exts.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase)))
            {
                candidates.Add(name);
            }
            else
            {
                candidates.AddRange(exts.Select(e => name + e));
            }
        }
        else
        {
            candidates.Add(name);
        }

        if (Path.GetDirectoryName(name) is { Length: > 0 })
        {
            return candidates.FirstOrDefault(IsProgram);
        }

        var dirs = (path ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var dir in dirs)
        {
            foreach (var candidate in candidates)
            {
                var full = Path.Combine(dir, candidate);
                if (IsProgram(full))
                {
                    return full;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// <c>repo_root</c>: the main folder of the git repository of <paramref name="start"/> (default the current folder):
    /// from a worktree too, it is the folder that holds the common <c>.git</c>. Throws <see cref="AiflowError"/> outside
    /// a repository.
    /// </summary>
    public static string RepoRoot(string? start = null)
    {
        var p = Run(["git", "rev-parse", "--path-format=absolute", "--git-common-dir"], start);
        string common;
        if (p.ExitCode != 0)
        {
            // git before 2.31 has no --path-format
            p = Run(["git", "rev-parse", "--git-common-dir"], start);
            if (p.ExitCode != 0)
            {
                throw new AiflowError(Lang.L("это не git-репозиторий", "this is not a git repository"));
            }

            common = RealPath.Resolve(Path.Combine(start ?? Directory.GetCurrentDirectory(), p.Stdout.Trim()));
        }
        else
        {
            common = RealPath.Pure(p.Stdout.Trim());
        }

        if (Path.GetFileName(common) == ".git")
        {
            return Path.GetDirectoryName(common)!;
        }

        return RealPath.Pure(Run(["git", "rev-parse", "--show-toplevel"], start).Stdout.Trim());
    }

    /// <summary>
    /// <c>kill_tree</c>: kills the process with its children. A command often runs through a wrapper (a <c>.cmd</c>
    /// file runs <c>cmd.exe</c>, which runs the program): killing only the wrapper leaves the child holding the output
    /// pipes, and the wait for the end of the output never ends.
    /// </summary>
    public static void KillTree(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException or AggregateException)
        {
            // already exited, or not ours to kill (AggregateException: a part of the tree)
        }
    }

    // The input goes from its own thread: a program that does not read it would hold the caller at a full pipe.
    private static void WriteInput(StreamWriter stdin, string? input)
    {
        void Write()
        {
            try
            {
                if (input is not null)
                {
                    stdin.Write(input);
                }

                stdin.Close();
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                // the program exited without reading its input
            }
        }

        if (string.IsNullOrEmpty(input))
        {
            Write();
            return;
        }

        new Thread(Write) { IsBackground = true, Name = "aiflow-run-stdin" }.Start();
    }

    private static void WaitForEnd(TimeSpan limit, params ReadOnlySpan<PipeOutput> outputs)
    {
        var watch = Stopwatch.StartNew();
        foreach (var output in outputs)
        {
            var left = limit - watch.Elapsed;
            output.WaitForEnd(left > TimeSpan.Zero ? left : TimeSpan.Zero);
        }
    }

    private static string Decode(byte[] bytes)
    {
        using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false));
        return reader.ReadToEnd();
    }

    /// <summary>
    /// One output of a program, read on its own thread (a busy thread pool must not cost the output), with what was read
    /// until now at any time. The thread ends with the last process that holds the pipe.
    /// </summary>
    private sealed class PipeOutput
    {
        private readonly MemoryStream _all = new();
        private readonly Thread _thread;

        public PipeOutput(Stream stream)
        {
            _thread = new Thread(() => Read(stream)) { IsBackground = true, Name = "aiflow-run-output" };
            _thread.Start();
        }

        public void WaitForEnd(TimeSpan limit) => _thread.Join(limit);

        public byte[] Bytes()
        {
            lock (_all)
            {
                return _all.ToArray();
            }
        }

        private void Read(Stream stream)
        {
            var buffer = new byte[16 * 1024];
            try
            {
                using (stream)
                {
                    while (stream.Read(buffer) is var n and > 0)
                    {
                        lock (_all)
                        {
                            _all.Write(buffer, 0, n);
                        }
                    }
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                // a broken pipe is the end of the output
            }
        }
    }

    private static bool IsRefused(string program) => Refuse?.Invoke(program) == true;

    private static bool IsProgram(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            return true;
        }

        const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        return (File.GetUnixFileMode(path) & execute) != 0;
    }

    // text=True of subprocess: universal newlines
    private static string Text(string s) => s.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
}
