using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Queue.Review;

/// <summary>The reviewer gave no event for too long and was stopped: a holder session or a one-shot run (<c>ReviewerStalled</c>).</summary>
public sealed class ReviewerStalled(string message) : ReviewError(message);

/// <summary>The reviewer was stopped: its answer is not needed any more (<c>ReviewCancelled</c>).</summary>
public sealed class ReviewCancelled() : Exception("the review was cancelled");

/// <summary>What a one-shot run of a reviewer CLI gave: the exit code, the JSON events, the other stdout lines and stderr.</summary>
public sealed record StreamResult(int Code, IReadOnlyList<JsonObject> Events, string Other, string Err);

/// <summary>The seam of <see cref="ReviewerProcess.StreamEvents"/> (the tests give scripted runs).</summary>
public delegate StreamResult StreamEventsCall(IReadOnlyList<string> cmd, IReadOnlyDictionary<string, string>? env,
    string cwd, string input, double timeoutSeconds, double idleSeconds, Action<JsonObject>? onEvent, Func<bool>? cancel);

/// <summary>
/// The one-shot run of a reviewer CLI without a session holder: starts the program and reads its output as it comes
/// (<c>stream_events</c>). A reviewer in a holder does not come here, see <see cref="Reviewer.CallReviewer"/>.
/// </summary>
public static partial class ReviewerProcess
{
    /// <summary><c>ANSI_RE</c>: colour and cursor codes.</summary>
    [GeneratedRegex(@"\x1b\[[0-9;?]*[A-Za-z]")]
    public static partial Regex Ansi();

    /// <summary>
    /// <c>stream_events</c>: starts <paramref name="cmd"/>, writes <paramref name="input"/> to its stdin and reads its
    /// stdout line by line. A JSON object with a <c>type</c> is an event (it goes to <paramref name="onEvent"/>); other
    /// lines are kept apart. No line for longer than <paramref name="idleSeconds"/> (0: no limit): the tree is killed
    /// and <see cref="ReviewerStalled"/> is thrown; past <paramref name="timeoutSeconds"/> in all,
    /// <see cref="RunTimeoutException"/>; <paramref name="cancel"/> answered true, <see cref="ReviewCancelled"/>.
    /// <paramref name="env"/>, when given, is the whole environment of the program.
    /// </summary>
    public static StreamResult StreamEvents(IReadOnlyList<string> cmd, IReadOnlyDictionary<string, string>? env,
        string cwd, string input, double timeoutSeconds, double idleSeconds, Action<JsonObject>? onEvent = null,
        Func<bool>? cancel = null, TimeProvider? clock = null)
    {
        clock ??= TimeProvider.System;
        if (ProcessRunner.Refuse?.Invoke(cmd[0]) == true)
        {
            throw new FileNotFoundException(cmd[0], cmd[0]);
        }

        var utf8 = new UTF8Encoding(false);
        var info = new ProcessStartInfo(cmd[0])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = utf8,
            StandardErrorEncoding = utf8,
            StandardInputEncoding = utf8,
            WorkingDirectory = cwd,
        };
        foreach (var arg in cmd.Skip(1))
        {
            info.ArgumentList.Add(arg);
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
            // not disposed: a reader that outlives this method (a surviving child holds the pipe) still adds to it
            var lines = new BlockingCollection<string?>();
            var err = new StringBuilder();
            var pumps = new[]
            {
                new Thread(() => Pump(process.StandardOutput, lines.Add)) { IsBackground = true },
                new Thread(() => Pump(process.StandardError, line =>
                {
                    if (line is not null)
                    {
                        lock (err)
                        {
                            err.Append(line).Append('\n');
                        }
                    }
                })) { IsBackground = true },
            };
            foreach (var pump in pumps)
            {
                pump.Start();
            }

            // Closes the pipes only when both readers ended: closing a pipe that is still read (a surviving child
            // holds it open) would itself wait for the end of the read.
            void Close()
            {
                foreach (var pump in pumps)
                {
                    pump.Join(TimeSpan.FromSeconds(5));
                }

                if (pumps.Any(p => p.IsAlive))
                {
                    return;
                }

                process.StandardOutput.Close();
                process.StandardError.Close();
            }

            void Stop()
            {
                ProcessRunner.KillTree(process);
                process.WaitForExit(TimeSpan.FromSeconds(10));
                Close();
            }

            try
            {
                process.StandardInput.Write(input);
                process.StandardInput.Close();
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                // the program exited without reading its input
            }

            var events = new List<JsonObject>();
            var other = new List<string>();
            var started = clock.GetUtcNow();
            var last = started;
            while (true)
            {
                var now = clock.GetUtcNow();
                if ((now - started).TotalSeconds > timeoutSeconds)
                {
                    // checked on every step: the stream of events may never pause
                    Stop();
                    throw new RunTimeoutException(cmd, timeoutSeconds);
                }

                if (idleSeconds > 0 && (now - last).TotalSeconds > idleSeconds)
                {
                    Stop();
                    var minutes = (long)Math.Floor(idleSeconds / 60);
                    throw new ReviewerStalled(Lang.L($"ревьюер молчит {minutes} мин и был остановлен",
                        $"the reviewer was silent for {minutes} min and was stopped"));
                }

                if (cancel?.Invoke() == true)
                {
                    Stop();
                    throw new ReviewCancelled();
                }

                if (!lines.TryTake(out var line, TimeSpan.FromSeconds(1)))
                {
                    continue;
                }

                if (line is null)
                {
                    break;
                }

                last = clock.GetUtcNow();
                var text = Ansi().Replace(line, string.Empty).Trim();
                if (text.Length == 0)
                {
                    continue;
                }

                if (AiflowJson.TryParse(text, out var node) && node is JsonObject ev && JsonRead.Truthy(ev["type"]))
                {
                    events.Add(ev);
                    onEvent?.Invoke(ev);
                }
                else
                {
                    other.Add(text);
                }
            }

            int code;
            if (process.WaitForExit(TimeSpan.FromSeconds(30)))
            {
                process.WaitForExit();
                code = process.ExitCode;
            }
            else
            {
                ProcessRunner.KillTree(process);
                code = -1;
            }

            Close();
            string stderr;
            lock (err)
            {
                stderr = err.ToString();
            }

            return new StreamResult(code, events, string.Join("\n", other), Ansi().Replace(stderr, string.Empty).Trim());
        }
    }

    private static void Pump(StreamReader stream, Action<string?> sink)
    {
        try
        {
            while (stream.ReadLine() is { } line)
            {
                sink(line);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // the pipe was closed
        }
        finally
        {
            try
            {
                sink(null);
            }
            catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException)
            {
                // nobody reads any more: an exception on this background thread would end the process
            }
        }
    }
}
