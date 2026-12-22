using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Args;
using Aiflow.Core;
using Aiflow.Service;
using static Aiflow.Core.Lang;

namespace Aiflow.Commands;

/// <summary>One run of a command that works outside a git repository: <see cref="Root"/> is null there.</summary>
public sealed record RootlessContext(ParsedArgs Args, string? Root, Stream Stdin, TextWriter Stdout, TextWriter Stderr, CliSeams Seams)
{
    /// <summary><c>print</c>: one line with <c>\n</c>.</summary>
    public void Print(string line) => Stdout.Write(line + "\n");

    /// <summary>The context of a command in the project <paramref name="root"/>.</summary>
    public CliContext In(string root) => new(Args, root, Stdin, Stdout, Stderr, Seams);
}

/// <summary><c>aiflow notify</c> and <c>aiflow statusline</c> (<c>cmd_notify</c>, <c>cmd_statusline</c>).</summary>
public static class RootlessCommands
{
    /// <summary>
    /// <c>cmd_notify</c>: the event goes to the service (<c>POST /api/notify</c>: it wakes the session at once); without
    /// an answer of the service it is delivered here, and a pass runs when the monitor of the project does not.
    /// </summary>
    public static int Notify(RootlessContext c)
    {
        var a = c.Args;
        var file = a.Str("file");
        string text;
        if (!string.IsNullOrEmpty(file))
        {
            text = file == "-"
                ? ReadStdin(c.Stdin)
                : CliContext.Newlines(File.ReadAllText(Path.Combine(c.Seams.CurrentDirectory(), file), new UTF8Encoding(false)));
        }
        else
        {
            text = string.Join(" ", a.List("text") ?? []);
        }

        if (text.Trim().Length == 0)
        {
            throw new AiflowError(L("пустое событие: передайте текст аргументом или --file", "empty event: give the text as an argument or with --file"));
        }

        var port = a.Int("port");
        var ev = new JsonObject
        {
            ["text"] = text,
            ["source"] = a.Str("source"),
            ["key"] = a.Str("key"),
            ["task"] = a.Str("task"),
            ["project"] = a.Str("project"),
            ["port"] = port,
            ["branch"] = a.Str("branch"),
            ["path"] = a.Str("path"),
        };
        if (string.IsNullOrEmpty(a.Str("task")) && port is null or 0 && string.IsNullOrEmpty(a.Str("branch"))
            && string.IsNullOrEmpty(a.Str("path")))
        {
            ev["path"] = c.Seams.CurrentDirectory();
        }

        if (a.Flag("no_fallback"))
        {
            ev["fallback"] = false;
        }

        foreach (var key in ev.Where(p => p.Value is null || JsonRead.AsString(p.Value) == string.Empty).Select(p => p.Key).ToList())
        {
            ev.Remove(key);
        }

        var res = c.Seams.Service.Notify(ev);
        if (res is null)
        {
            res = Events.Submit(c.Seams.Service.Projects(), ev, ServiceClient.Home(), clock: c.Seams.Time);
            if (JsonRead.Truthy(res["ok"]) && JsonRead.Truthy(res["project"]))
            {
                var project = c.In(JsonRead.Str(res["project"]));
                var store = project.Store(project.Root);
                if (!CliContext.MonitorRuns(store))
                {
                    TickCommand.RunTickNow(project, store);
                }
            }
        }

        if (!JsonRead.Truthy(res["ok"]))
        {
            throw new AiflowError(L("событие не доставлено: ", "the event is not delivered: ") + JsonRead.Str(res["error"]));
        }

        c.Print(JsonRead.Truthy(res["duplicate"])
            ? L("это событие уже доставлено", "this event is already delivered")
            : $"{CliContext.Name(JsonRead.Str(res["project"]))}/{JsonRead.Str(res["task"])}: " + L("событие принято", "the event is accepted"));
        return 0;
    }

    /// <summary><c>cmd_statusline</c>: one line for the status line; nothing outside a set-up repository.</summary>
    public static int Statusline(RootlessContext c)
    {
        if (c.Root is null)
        {
            return 0;
        }

        var store = new Store(c.Root, c.Seams.Time);
        if (!store.Initialized)
        {
            return 0;
        }

        var tasks = store.Tasks();
        var q = store.Queue();
        var states = tasks.Select(t => JsonRead.Str(t["state"])).ToList();
        var working = states.Count(s => s is "planning" or "plan_check" or "in_progress" or "in_review");
        var waiting = tasks.Count(t => JsonRead.Str(t["state"]) == "needs_human"
            || (JsonRead.Str(t["state"]) == "plan_review" && !TaskApproval.Of(t).Plan));
        var queued = states.Count(s => s is "new" or "approved" or "ready");
        var parts = new List<string>();
        if (working > 0)
        {
            parts.Add(L($"{working} в работе", $"{working} in work"));
        }

        if (queued > 0)
        {
            parts.Add(L($"{queued} в очереди", $"{queued} queued"));
        }

        if (waiting > 0)
        {
            parts.Add(L($"{waiting} ждут вас", $"{waiting} wait for you"));
        }

        if (JsonRead.Truthy(q["paused"]))
        {
            parts.Add(L("пауза", "paused"));
        }

        if (!CliContext.MonitorRuns(store) && states.Any(s => !TaskStates.Terminal.Contains(s)))
        {
            parts.Add(L("монитор остановлен", "monitor stopped"));
        }

        if (parts.Count > 0)
        {
            c.Print("aiflow: " + string.Join(", ", parts));
        }

        return 0;
    }

    private static string ReadStdin(Stream stdin)
    {
        using var reader = new StreamReader(stdin, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        return CliContext.Newlines(reader.ReadToEnd());
    }
}
