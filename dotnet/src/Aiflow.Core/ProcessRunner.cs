using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Aiflow.Core;

/// <summary>What a finished program gave back (<c>subprocess.CompletedProcess</c>).</summary>
public sealed record ProcessResult(IReadOnlyList<string> Args, int ExitCode, string Stdout, string Stderr);

/// <summary>The program ran longer than its time limit; it and its children were killed.</summary>
public sealed class RunTimeoutException(IReadOnlyList<string> args, double seconds)
    : Exception($"timeout {seconds} s: {string.Join(' ', args)}")
{
    public IReadOnlyList<string> Args { get; } = args;

    public double Seconds { get; } = seconds;
}

/// <summary>Runs programs with a real time limit (<c>run_tree</c>, <c>run</c>, <c>kill_tree</c> of <c>aiflow_core.py</c>).</summary>
public static class ProcessRunner
{
    /// <summary>
    /// <c>run_tree</c>: runs <paramref name="cmd"/> and waits; past <paramref name="timeoutSeconds"/> the whole
    /// process tree is killed and <see cref="RunTimeoutException"/> is thrown. A program that is not found throws
    /// <see cref="FileNotFoundException"/>. <paramref name="env"/>, when given, is the whole environment of the program.
    /// Output is UTF-8 text with <c>\n</c> line ends; no console window opens on Windows.
    /// </summary>
    public static ProcessResult RunTree(IReadOnlyList<string> cmd, string? cwd = null, double timeoutSeconds = 120,
        IReadOnlyDictionary<string, string>? env = null, string? input = null)
    {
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
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            try
            {
                if (input is not null)
                {
                    process.StandardInput.Write(input);
                }

                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // the program exited without reading its input
            }

            if (!process.WaitForExit(TimeSpan.FromSeconds(timeoutSeconds)))
            {
                KillTree(process);
                Task.WaitAll([stdout, stderr], TimeSpan.FromSeconds(10)); // take the rest of the output
                throw new RunTimeoutException(cmd, timeoutSeconds);
            }

            process.WaitForExit();
            return new ProcessResult(cmd, process.ExitCode, Text(stdout.Result), Text(stderr.Result));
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
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // already exited, or not ours to kill
        }
    }

    // text=True of subprocess: universal newlines
    private static string Text(string s) => s.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
}
