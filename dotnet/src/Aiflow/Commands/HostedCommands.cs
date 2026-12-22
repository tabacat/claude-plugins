using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Hooks;
using Aiflow.Tools;
using Aiflow.Tools.Sessions;
using static Aiflow.Core.Lang;

namespace Aiflow.Commands;

/// <summary>
/// The hidden commands of the sessions aiflow hosts for agent CLIs without background sessions (Codex):
/// <c>aiflow agent-host &lt;sid&gt;</c> runs one turn detached; <c>aiflow session-view &lt;sid&gt;</c> is the console of
/// the session: the running turn read only, then the conversation of the CLI.
/// </summary>
public static class HostedCommands
{
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(400);

    /// <summary>
    /// <c>agent-host</c>: the turn of the record, then the service passes the project of the session at once, as the
    /// <c>Stop</c> hook of Claude Code makes it.
    /// </summary>
    public static int AgentHost(CliContext c)
    {
        var sid = c.Args.Str("sid") ?? string.Empty;
        if (HostedSessions.ToolOf(sid) is null)
        {
            throw new AiflowError(L($"некорректный id сессии: {sid}", $"invalid session id: {sid}"));
        }

        if (HostedSessions.Unified(sid))
        {
            throw new AiflowError(L($"сессия {sid} работает в держателе, а не в agent-host", $"the session {sid} runs in a holder, not in agent-host"));
        }

        var final = HostedTurn.Run(sid, ended: record =>
        {
            try
            {
                SessionEndHook.Poke(new JsonObject { ["cwd"] = record["cwd"]?.DeepClone(), ["session_id"] = sid }, c.Seams);
            }
            catch (Exception e) when (e is AiflowError or IOException or UnauthorizedAccessException)
            {
                // the queue sees the end in its next pass anyway
            }
        });
        return final is null ? 1 : 0;
    }

    /// <summary>
    /// <c>session-view</c>: while a turn runs, its events as they come (nothing can be typed: the queue drives the turn);
    /// then the interactive conversation of the CLI in the same console. The marker beside the record tells the queue
    /// that the session is open, so it does not resume it.
    /// </summary>
    public static int SessionView(CliContext c)
    {
        var sid = c.Args.Str("sid") ?? string.Empty;
        var record = HostedSessions.Read(sid) ?? throw new AiflowError(L($"нет сессии {sid}", $"there is no session {sid}"));
        if (HolderEvents.IsFormat(record))
        {
            // a holder session has no TUI of the CLI: its events with the input of the user, a reviewer read only
            return HolderCli.FixedLaunch(record) ? PrintEvents(sid, follow: true, c.Stdout) : Chat(c, record);
        }

        var marker = HostedSessions.ViewMarker(sid);
        AiflowJson.Write(marker, new JsonObject { ["pid"] = Environment.ProcessId });
        try
        {
            var shown = Follow(sid, c.Stdout);
            record = HostedSessions.Read(sid) ?? record;
            if (JsonRead.AsString(record["status"]) == HostedSessions.Failed && JsonRead.AsString(record["error"]) is { Length: > 0 } error)
            {
                c.Stdout.Write("! " + error + "\n");
            }

            var cli = SessionClis.OwnerOf(sid, JsonRead.Str(record["root"]), c.Seams.Hosted);
            if (cli is CustomSessionCli)
            {
                c.Stdout.Write(L("Интерактивное продолжение для своего CLI недоступно.\n",
                    "An interactive continuation is not available for a CLI you added.\n"));
                c.Stdout.Flush();
                return 1;
            }

            if (cli?.Interactive(sid) is not { } command)
            {
                c.Stdout.Write(shown == 0
                    ? L("У сессии ещё нет разговора: откройте её после первого хода.\n", "The session has no conversation yet: open it after its first turn.\n")
                    : L("Разговор CLI открыть нельзя.\n", "The conversation of the CLI cannot be opened.\n"));
                c.Stdout.Flush();
                return 1;
            }

            c.Stdout.Write(L("── разговор CLI ──\n", "── the conversation of the CLI ──\n"));
            c.Stdout.Flush();
            var env = ClaudeEnv.Env();
            foreach (var (key, value) in cli.TurnEnv(record))
            {
                env[key] = JsonRead.Str(value);
            }

            var cwd = JsonRead.Str(record["cwd"]);
            return c.Seams.Attach(command, Directory.Exists(cwd) ? cwd : Environment.CurrentDirectory, env);
        }
        finally
        {
            try
            {
                File.Delete(marker);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>
    /// <c>session-events &lt;sid&gt; [--follow | --chat]</c>: the event log of a hosted session as text; with
    /// <c>--follow</c> it keeps printing new events until it is stopped, with <c>--chat</c> it also takes messages and
    /// answers for a session in a holder (<see cref="SessionChat"/>).
    /// </summary>
    public static int SessionEvents(CliContext c)
    {
        var sid = c.Args.Str("sid") ?? string.Empty;
        if (HostedSessions.Read(sid) is not { } record)
        {
            throw new AiflowError(L($"нет сессии {sid}", $"there is no session {sid}"));
        }

        return c.Args.Flag("chat") ? Chat(c, record) : PrintEvents(sid, c.Args.Flag("follow"), c.Stdout);
    }

    // --chat: --follow with the input of the user (SessionChat); a session that takes no messages is refused
    private static int Chat(CliContext c, JsonObject record)
    {
        var sid = JsonRead.Str(record["sid"]);
        if (HolderCli.FixedLaunch(record))
        {
            throw new AiflowError(L($"{sid} — сессия ревьюера, она только для чтения: aiflow session-events {sid} --follow",
                $"{sid} is a reviewer session, it is read-only: aiflow session-events {sid} --follow"));
        }

        if (SessionClis.OwnerOf(sid, JsonRead.Str(record["root"]), c.Seams.Hosted) is not HolderCli cli)
        {
            throw new AiflowError(L("эта сессия не работает в держателе", "this session does not run in a holder"));
        }

        var chat = new SessionChat(sid, cli, c.Seams.Hosted?.Home, c.Stdout);
        chat.Listen(c.Seams.StdinIsTerminal() ? Console.In : new StreamReader(c.Stdin, new UTF8Encoding(false)));
        return PrintEvents(sid, follow: true, c.Stdout, chat);
    }

    private static int PrintEvents(string sid, bool follow, TextWriter stdout, SessionChat? chat = null)
    {
        var path = HostedSessions.EventLog(sid);
        var reader = HostedSessions.Reader(sid);
        long offset = 0;
        var rest = string.Empty;
        string? lastError = null;
        void Print(JsonObject e)
        {
            foreach (var shown in reader.Feed(e))
            {
                if (shown.Show is { } s)
                {
                    stdout.Write(s + "\n");
                }
            }
        }

        while (true)
        {
            var ended = chat is { Input.IsCompleted: true }; // before the read: what the last line caused is still printed
            var (text, next) = ReadFrom(path, offset);
            offset = next;
            var lines = (rest + text).Split('\n');
            rest = lines[^1];
            foreach (var line in lines[..^1])
            {
                if (HostedSessions.Parse(line.TrimEnd('\r')) is { } e && chat?.Take(e, Print) != true)
                {
                    Print(e);
                }
            }

            chat?.ShowAsk();

            var record = HostedSessions.Read(sid);
            if (JsonRead.AsString(record?["status"]) == HostedSessions.Failed && JsonRead.AsString(record?["error"]) is { Length: > 0 } error
                && error != lastError)
            {
                stdout.Write("! " + error + "\n");
                lastError = error;
            }

            stdout.Flush();
            if (!follow || ended)
            {
                return 0;
            }

            if (chat is null || chat.Input.IsCompleted)
            {
                Thread.Sleep(Poll);
            }
            else if (chat.Input.TryTake(out var said, Poll))
            {
                chat.Say(said);
            }
        }
    }

    // prints the event log and follows it while a turn runs; the number of lines shown
    private static int Follow(string sid, TextWriter stdout)
    {
        var path = HostedSessions.EventLog(sid);
        long offset = 0;
        var shown = 0;
        var rest = string.Empty;
        var noted = false;
        var reader = HostedEvents.ForSid(sid);
        void Print(IEnumerable<HostedLine> lines)
        {
            foreach (var line in lines)
            {
                if (line.Show is { } text)
                {
                    stdout.Write(text + "\n");
                    shown++;
                }
            }
        }

        while (true)
        {
            var running = JsonRead.AsString(HostedSessions.Read(sid)?["status"]) == HostedSessions.Running;
            var (text, next) = ReadFrom(path, offset);
            offset = next;
            var lines = (rest + text).Split('\n');
            rest = lines[^1];
            foreach (var line in lines[..^1])
            {
                if (HostedSessions.Parse(line.TrimEnd('\r')) is { } e)
                {
                    Print(reader.Feed(e));
                }
            }

            if (!running)
            {
                Print(reader.Flush()); // the message still open when the turn ended
                stdout.Flush();
                return shown;
            }

            stdout.Flush();

            if (!noted)
            {
                stdout.Write(L("Идёт ход сессии: вывод только для чтения.\n", "A turn of the session runs: the output is read only.\n"));
                noted = true;
            }

            Thread.Sleep(Poll);
        }
    }

    private static (string Text, long Offset) ReadFrom(string path, long offset)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length <= offset)
            {
                return (string.Empty, stream.Length < offset ? 0 : offset);
            }

            stream.Seek(offset, SeekOrigin.Begin);
            var buffer = new byte[stream.Length - offset];
            var read = stream.Read(buffer, 0, buffer.Length);
            return (Encoding.UTF8.GetString(buffer, 0, read), offset + read);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (string.Empty, offset);
        }
    }
}
