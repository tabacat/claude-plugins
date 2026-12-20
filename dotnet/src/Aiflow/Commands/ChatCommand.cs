using Aiflow.Core;
using Aiflow.Queue;
using Aiflow.Tools;
using static Aiflow.Core.Lang;

namespace Aiflow.Commands;

/// <summary>
/// <c>aiflow chat</c> (<c>cmd_chat</c> of <c>aiflow.py</c>): the chat with the coordinator of the project in this
/// terminal. The title of the terminal tab is the project name and stays: Claude Code would rename the tab by the topic
/// of the talk, here that is turned off.
/// </summary>
public static class ChatCommand
{
    public static int Run(CliContext c)
    {
        var root = c.Root;
        var store = c.Store(root);
        if (!store.Initialized)
        {
            throw new AiflowError(L("репозиторий не инициализирован: aiflow init", "the repository is not set up: aiflow init"));
        }

        var clis = Aiflow.Tools.Sessions.SessionClis.Of((c.Seams.Claude ?? Claude.Create)(root), root, c.Seams.Hosted);
        var (sid, started) = Coordinator.Open(store, clis);
        c.Print(started ? L("Запустил координатора.", "Started the coordinator.") : L("Подключаюсь к координатору.", "Connecting to the coordinator."));
        c.Stdout.Write($"\u001b]0;{CliContext.Name(root)}\u0007"); // OSC 0: the title of the terminal tab
        c.Stdout.Flush();
        var env = ClaudeEnv.Env();
        env["CLAUDE_CODE_DISABLE_TERMINAL_TITLE"] = "1";
        if (Aiflow.Tools.Sessions.HostedSessions.ToolOf(sid) is not null)
        {
            // a hosted chat: its live turn, then the conversation of its CLI
            return c.Seams.Attach([.. clis.Of(sid).AttachCommand(sid, running: true)], root, env);
        }

        return c.Seams.Attach([c.Seams.Need("claude"), "attach", sid], root, env);
    }
}
