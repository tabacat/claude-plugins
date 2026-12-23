using System.Globalization;
using Aiflow.Core;
using Aiflow.Queue.Dispatch;

namespace Aiflow.Commands;

/// <summary>
/// <c>aiflow serve</c>: a long-running process of a task (a dev server) that the service keeps.
/// <c>--stop</c> and <c>--list</c> work for any task; a finished task starts nothing, and a task at the stage
/// "interface design" only the preview of the project (<see cref="DesignCommands.Preview"/>).
/// </summary>
public static class ServeCommand
{
    public static int Run(CliContext c)
    {
        var store = c.Store(c.Root);
        var tid = c.Args.Str("id")!;
        var task = store.Task(tid) ?? throw new AiflowError(Lang.L($"нет задачи {tid}", $"no task {tid}"));
        if (c.Args.Flag("stop"))
        {
            var names = ServeProcesses.Stop(store, tid, c.Args.Str("name"));
            var joined = string.Join(", ", names);
            c.Print(Lang.L("Остановлены: ", "Stopped: ") + (joined.Length > 0 ? joined : Lang.L("ничего", "nothing")));
            if (names.Count > 0)
            {
                store.Event("serve", tid, Lang.L($"{tid}: остановлены {joined}", $"{tid}: stopped {joined}"));
            }

            return 0;
        }

        if (c.Args.Flag("list"))
        {
            var rows = ServeFile.View(store, tid);
            foreach (var r in rows)
            {
                c.Print($"{JsonRead.Str(r["name"])}: {JsonRead.Str(r["url"])} "
                    + (JsonRead.Truthy(r["alive"]) ? Lang.L("работает", "running") : Lang.L("не работает", "not running")));
            }

            if (rows.Count == 0)
            {
                c.Print(Lang.L("Процессов нет.", "No processes."));
            }

            return 0;
        }

        if (task["state"] is { } state && TaskStates.Terminal.Contains(JsonRead.Str(state)))
        {
            throw new AiflowError(Lang.L($"задача {tid} уже закончена", $"task {tid} is already finished"));
        }

        var parts = c.Args.List("command").ToList();
        if (parts.Count > 0 && parts[0] == "--")
        {
            parts.RemoveAt(0);
        }

        var command = (parts.Count == 1 ? parts[0] : ServeProcesses.JoinCommand(parts)).Trim();
        var stage = DesignCommands.ServeTask(store, task, c.Seams.CurrentDirectory());
        if (stage is null && command.Length == 0)
        {
            var dev = store.Config()["dev_server"];
            command = JsonRead.Truthy(dev) ? JsonRead.Str(dev).Trim() : string.Empty;
        }

        var dir = c.Args.Str("dir");
        var cwd = string.IsNullOrEmpty(dir) ? c.Seams.CurrentDirectory() : Path.GetFullPath(c.FilePath(dir));
        var name = c.Args.Str("name") ?? "dev";
        if (stage is not null)
        {
            (command, cwd) = DesignCommands.Preview(c, store, stage, tid, command.Length > 0);
            name = DesignStage.PreviewName;
        }

        var port = c.Args.Int("port") is { } p ? (int)p : (int?)null;
        var entry = ServeProcesses.Start(store, tid, name, command, cwd, port);
        var wait = c.Args.Float("wait") ?? 60.0;
        var result = ServeProcesses.WaitReady(entry, wait);
        name = JsonRead.Str(entry["name"]);
        var (url, log) = (JsonRead.Str(entry["url"]), JsonRead.Str(entry["log"]));
        var portText = JsonRead.Str(entry["port"]);
        if (result == "exited")
        {
            ServeProcesses.Stop(store, tid, name);
            c.Print(Lang.L($"Процесс завершился, не открыв порт {portText}. Конец журнала {log}:",
                $"The process exited before it opened the port {portText}. The end of the log {log}:"));
            c.Print(ServeProcesses.LogTail(log));
            return 1;
        }

        store.Event("serve", tid, $"{tid}: {name} — {url}");
        c.Print($"{name}: {url} (pid {JsonRead.Str(entry["pid"])}, " + Lang.L("журнал", "log") + $" {log})");
        if (result == "timeout")
        {
            var seconds = ((long)Math.Truncate(wait)).ToString(CultureInfo.InvariantCulture);
            c.Print(Lang.L(
                $"Порт {portText} ещё не открыт за {seconds} с: процесс работает, проверьте журнал. Если команда слушает другой порт, задайте его: {{port}} в команде или --port.",
                $"The port {portText} is not open yet after {seconds} s: the process runs, read the log. If the command listens on another port, set it: {{port}} in the command or --port."));
        }

        return 0;
    }
}
