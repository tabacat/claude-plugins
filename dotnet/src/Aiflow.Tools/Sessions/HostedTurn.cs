using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// One turn of a hosted session (<c>aiflow agent-host &lt;sid&gt;</c>): runs the command the CLI wrote into the record
/// (<c>turn</c>), the prompt on stdin or in its arguments, appends every line of its output to the event log, keeps the
/// thread id the reader of the CLI finds (<see cref="HostedEvents"/>), and at the end sets the status: <c>idle</c> after
/// a completed turn, <c>failed</c> with the last lines otherwise, <c>stopped</c> stays. Then <c>ended</c> runs (the service passes the project at once).
/// </summary>
public static class HostedTurn
{
    /// <summary>Runs a program: its output lines go to <paramref name="line"/>, the errors to <paramref name="error"/>; the exit code.</summary>
    public delegate int Exec(IReadOnlyList<string> argv, string cwd, IReadOnlyDictionary<string, string> env, string stdin,
        Action<string> line, Action<string> error);

    /// <summary>
    /// The turn of <paramref name="sid"/>; the record at the end, null when there is no turn to run. A busy record does not
    /// stop the turn: each change of it waits <paramref name="waitSeconds"/>, the end of the turn
    /// <paramref name="endWaitSeconds"/>; an end that could not be written goes to <paramref name="log"/>
    /// (null: stderr, which the service reads), and the result is null.
    /// </summary>
    public static JsonObject? Run(string sid, string? home = null, Exec? exec = null, Action<JsonObject>? ended = null,
        double waitSeconds = HostedSessions.LockWaitSeconds, double endWaitSeconds = 120, Action<string>? log = null)
    {
        var record = HostedSessions.Read(sid, home);
        if (record?["turn"] is not JsonObject turn || turn["argv"] is not JsonArray argvNode || argvNode.Count == 0)
        {
            return null;
        }

        HostedSessions.TryUpdate(sid, r => r["pid"] = Environment.ProcessId, home, waitSeconds);
        var argv = argvNode.Select(a => JsonRead.Str(a)).ToList();
        var env = (turn["env"] as JsonObject ?? []).ToDictionary(p => p.Key, p => JsonRead.Str(p.Value));
        var prompt = JsonRead.Str(JsonRead.Or(turn["prompt"], JsonValue.Create(string.Empty)));
        // a CLI that takes the prompt in its arguments gets an empty stdin; a turn of an older version has no stdin
        var stdin = JsonRead.AsString(turn["stdin"]) ?? prompt;
        var reader = HostedEvents.For(record);
        var thread = JsonRead.AsString(record["thread_id"]);
        var output = new Queue<string>(); // the last lines of a plain output, for the error of a failed turn
        HostedSessions.Append(sid, AiflowJson.Line(new JsonObject
        {
            ["aiflow"] = "turn",
            ["model"] = record["model"]?.DeepClone(),
            ["prompt_at"] = Time.Iso(),
            ["prompt"] = prompt,
        }), home);

        var completed = false;
        string? failure = null;
        var errors = new Queue<string>();
        int code;
        try
        {
            code = (exec ?? Default)(argv, JsonRead.Str(record["cwd"]), env, stdin, text =>
            {
                if (reader.Plain)
                {
                    if (text.Trim().Length > 0)
                    {
                        output.Enqueue(text);
                        while (output.Count > 5)
                        {
                            output.Dequeue();
                        }
                    }

                    text = AiflowJson.Line(new JsonObject { ["aiflow"] = "line", ["text"] = text });
                }

                HostedSessions.Append(sid, text, home);
                if (HostedSessions.Parse(text) is not { } e)
                {
                    return;
                }

                var signal = reader.Signal(e);
                if (signal.Thread is { Length: > 0 } id && id != thread)
                {
                    thread = id; // a CLI that repeats its session id on every event writes the record once
                    HostedSessions.TryUpdate(sid, r => r["thread_id"] = id, home, waitSeconds); // else at the end of the turn
                }

                if (signal.Completed)
                {
                    completed = true;
                }

                if (signal.Failure is not null)
                {
                    failure = signal.Failure;
                }
            }, text =>
            {
                lock (errors)
                {
                    errors.Enqueue(text);
                    while (errors.Count > 8)
                    {
                        errors.Dequeue();
                    }
                }
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            code = -1;
            failure = e.Message;
        }

        string tail;
        lock (errors)
        {
            tail = string.Join("\n", errors.Where(l => l.Trim().Length > 0).TakeLast(5));
        }

        void End(JsonObject r)
        {
            r.Remove("turn");
            r["ended_at"] = Time.Iso();
            if (thread is not null)
            {
                r["thread_id"] = thread;
            }

            if (JsonRead.AsString(r["status"]) == HostedSessions.Stopped)
            {
                return;
            }

            if (reader.Plain)
            {
                // a plain CLI: the exit code ends the turn; without a session id in its output the next turn is a new
                // run with a short history
                if (code == 0 && failure is null)
                {
                    r["status"] = HostedSessions.Idle;
                    r["error"] = null;
                    r["history"] = !JsonRead.Truthy(r["thread_id"]);
                    return;
                }

                // a failed turn may be a continuation the CLI no longer takes (the session it named is gone): the next
                // turn is a new run with the short history, not the same continuation again
                r["status"] = HostedSessions.Failed;
                r["error"] = failure ?? (tail.Length > 0 ? tail : output.Count > 0 ? string.Join("\n", output)
                    : Lang.L($"ход завершился с кодом {code}", $"the turn ended with code {code}"));
                r["thread_id"] = null;
                r["history"] = true;
                return;
            }

            if (completed && code == 0 && JsonRead.Truthy(r["thread_id"]))
            {
                r["status"] = HostedSessions.Idle;
                r["error"] = null;
                return;
            }

            r["status"] = HostedSessions.Failed;
            r["error"] = !JsonRead.Truthy(r["thread_id"])
                ? Lang.L("CLI не начал разговор", "the CLI started no conversation") + (tail.Length > 0 ? ": " + tail : string.Empty)
                : failure ?? (tail.Length > 0 ? tail : Lang.L($"ход завершился с кодом {code}", $"the turn ended with code {code}"));
        }

        JsonObject? final;
        try
        {
            final = HostedSessions.Update(sid, End, home, endWaitSeconds);
        }
        catch (AiflowError e)
        {
            (log ?? Console.Error.WriteLine)($"the end of the turn (code {code}) is not in the record: {e.Message}");
            return null;
        }

        if (final is not null)
        {
            ended?.Invoke(final);
        }

        return final;
    }

    /// <summary>The program as a child process, without a shell.</summary>
    public static int Default(IReadOnlyList<string> argv, string cwd, IReadOnlyDictionary<string, string> env, string stdin,
        Action<string> line, Action<string> error)
    {
        var info = new ProcessStartInfo(argv[0])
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
        foreach (var a in argv.Skip(1))
        {
            info.ArgumentList.Add(a);
        }

        // the folder of the turn is cwd: a shell or git in it must not trust the PWD inherited from the host
        info.Environment.Remove("PWD");
        info.Environment.Remove("OLDPWD");
        foreach (var (k, v) in env)
        {
            info.Environment[k] = v;
        }

        using var process = Process.Start(info) ?? throw new IOException($"{argv[0]} did not start");
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                error(e.Data);
            }
        };
        process.BeginErrorReadLine();
        process.StandardInput.Write(stdin);
        process.StandardInput.Close();
        while (process.StandardOutput.ReadLine() is { } text)
        {
            line(text);
        }

        process.WaitForExit();
        return process.ExitCode;
    }
}
