using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;
using Aiflow.Queue;
using Aiflow.Queue.Prompts;
using static Aiflow.Core.Lang;
using static Aiflow.Service.Actions.ActionReplies;

namespace Aiflow.Service.Actions;

/// <summary>The commands of one task: a new one, its approval, cancel, pause, amendments, files, paths, order and goal rounds.</summary>
public sealed partial class PanelActions
{
    private (int, JsonObject) Retry(Store store, JsonObject body)
    {
        var tid = Id(body);
        return tid is null ? Unknown() : Ok(new JsonObject { ["undo"] = store.Command(new JsonObject { ["cmd"] = "retry", ["id"] = tid }) });
    }

    private (int, JsonObject) Approve(Store store, JsonObject body)
    {
        var tid = Id(body);
        if (tid is null)
        {
            return Unknown();
        }

        var gh = _c.Seams.Gh(store.Root);
        if (JsonRead.Truthy(body["later"]))
        {
            // the button of a notification: a queue pass approves, until then it can be taken back (undo)
            PlanApproval.ApprovePlan(store, tid, gh, checkOnly: true); // a refusal with its reason at once
            return Ok(new JsonObject { ["undo"] = store.Command(new JsonObject { ["cmd"] = "approve", ["id"] = tid }) });
        }

        PlanApproval.ApprovePlan(store, tid, gh); // open questions of the planner: refused with their list
        // The label is set; the queue pass that sees it comes seconds later. Mark the plan approved now, as the pass does
        // (AdvPlanReview takes the label or this mark), so the panel does not wait for the pass.
        // Under the lock of the queue pass: a pass keeps its own copy of the tasks and saves it at the end, it would
        // erase the mark. When the pass runs long, the mark is skipped: the label is set, the next pass approves.
        var tickLock = new FileLock(Path.Combine(store.Runs, "tick.lock"), staleMinutes: 15, _c.Clock);
        if (tickLock.Acquire(20))
        {
            try
            {
                if (store.Task(tid) is { } task && JsonRead.AsString(task["state"]) == "plan_review")
                {
                    TaskApproval.Of(task).GrantPlan();
                    store.SaveTask(task);
                }
            }
            finally
            {
                tickLock.Release();
            }
        }

        return Done(store);
    }

    private static (int, JsonObject) Undo(Store store, JsonObject body)
    {
        var gone = store.DropCommand(Value(body));
        return gone is null
            ? Error(409, L("очередь уже выполнила действие — отменять нечего", "the queue has already done it, there is nothing to cancel"))
            : Ok(new JsonObject { ["cmd"] = gone["cmd"]?.DeepClone() });
    }

    private (int, JsonObject) Cancel(Store store, JsonObject body, string origin)
    {
        var tid = Id(body);
        if (tid is null)
        {
            return Unknown();
        }

        // value: {"with_dependents": bool, "confirmed": [...]} as a JSON string (the hub passes it unchanged), or empty
        JsonObject options;
        try
        {
            options = body["value"] as JsonObject
                ?? (Value(body).Trim() is { Length: > 0 } raw ? AiflowJson.Parse(raw) as JsonObject : null) ?? [];
        }
        catch (System.Text.Json.JsonException)
        {
            return Error(400, L("неверные параметры снятия", "bad cancel options"));
        }

        var withDependents = JsonRead.Truthy(options["with_dependents"]);
        List<string>? confirmed = withDependents
            ? [.. (JsonRead.Or(options["confirmed"], null) as JsonArray ?? []).Select(x => JsonRead.Str(x))]
            : null;
        var note = ActionTexts.By(origin);
        CancelResult r;
        try
        {
            // a short wait: a running pass holds the lock for its whole length, then the cancel goes as a command
            r = TaskControl.CancelTasks(store, [tid], () => _c.Seams.Sessions(store.Root), () => _c.Seams.Gh(store.Root),
                note: note, clock: _c.Clock, withDependents: withDependents, confirmed: confirmed, lockWaitSeconds: 3,
                clisAt: root => _c.Seams.Sessions(root), ghAt: root => _c.Seams.Gh(root));
        }
        catch (QueueBusyError)
        {
            if (!Open(store, tid))
            {
                return Error(400, L("задача уже завершена", "the task is already finished"));
            }

            var cmd = new JsonObject
            {
                ["cmd"] = "cancel",
                ["id"] = tid,
                ["with_dependents"] = withDependents,
                ["confirmed"] = new JsonArray([.. (confirmed ?? []).Select(x => (JsonNode?)x)]),
                ["note"] = note,
                ["source"] = "panel",
            };
            _c.QueueOrApply(store, cmd); // wakes the service: the pass right after the current one applies it
            return Ok(new JsonObject { ["cancelled"] = new JsonArray(), ["warnings"] = new JsonArray(), ["queued"] = true });
        }

        if (r.FreedSlot)
        {
            _c.Hurry(store); // a session or a review place is free: the queue can start another task
        }

        return Ok(new JsonObject
        {
            ["cancelled"] = new JsonArray([.. r.Cancelled.Select(x => (JsonNode?)x)]),
            ["warnings"] = new JsonArray([.. r.Warnings.Select(w => (JsonNode?)w)]),
            ["queued"] = false,
        });
    }

    /// <summary>
    /// <c>cancel_preview</c>: the open tasks that a cancel of the task would take with it (also in other projects), for
    /// the confirm dialog. Read only, no lock.
    /// </summary>
    private static (int, JsonObject) CancelPreview(Store store, JsonObject body)
    {
        var tid = Id(body);
        if (tid is null)
        {
            return Unknown();
        }

        var list = TaskControl.Dependents(store, tid).Select(d => (JsonNode?)new JsonObject
        {
            ["project"] = d.Project,
            ["id"] = d.Id,
            ["title"] = d.Title,
            ["label"] = d.Label,
        });
        return Ok(new JsonObject { ["dependents"] = new JsonArray([.. list]) });
    }

    /// <summary>The pause of one task (<c>hold</c>) or its end (<c>unhold</c>); a queue pass applies it.</summary>
    private (int, JsonObject) Hold(Store store, JsonObject body, string origin)
    {
        var tid = Id(body);
        if (tid is null)
        {
            return Unknown();
        }

        if (!Open(store, tid))
        {
            return Error(400, L("задача уже завершена", "the task is already finished"));
        }

        var on = JsonRead.AsString(body["action"]) == "hold";
        return Command(store, new JsonObject
        {
            ["cmd"] = on ? "hold" : "unhold",
            ["id"] = tid,
            ["reason"] = on ? ActionTexts.By(origin) : string.Empty,
        });
    }

    private (int, JsonObject) Amend(Store store, JsonObject body, string origin)
    {
        var tid = Id(body);
        if (tid is null)
        {
            return Unknown();
        }

        var text = Value(body).Trim();
        if (!Open(store, tid))
        {
            return Error(400, L("задача уже завершена — поставьте новую", "the task is already finished — give a new one"));
        }

        if (text.Length == 0 || text.Length > 20000)
        {
            return Error(400, L("пустое или слишком длинное дополнение", "the amendment is empty or too long"));
        }

        var cmd = new JsonObject { ["cmd"] = "amend", ["id"] = tid, ["text"] = text, ["source"] = "panel" };
        if (ActionTexts.RemoteUser(origin) is { } user)
        {
            cmd["author"] = $"remote: {user}";
        }

        return Command(store, cmd);
    }

    /// <summary>
    /// <c>add_files</c>: files of the user's computer to the task (<see cref="TaskControl.AttachFiles"/>). The value is
    /// <c>{files: [{name, data}], note}</c>, data in base64. The local panel only: the files land on this machine.
    /// </summary>
    private (int, JsonObject) AddFiles(Store store, JsonObject body)
    {
        var tid = Id(body);
        if (tid is null)
        {
            return Unknown();
        }

        var value = body["value"] as JsonObject ?? [];
        var items = value["files"] as JsonArray ?? [];
        var files = new List<(string Name, byte[] Data)>();
        try
        {
            foreach (var f in items.OfType<JsonObject>())
            {
                var name = JsonRead.Truthy(f["name"]) ? JsonRead.Str(f["name"]) : "file";
                files.Add((name, Convert.FromBase64String(JsonRead.Truthy(f["data"]) ? JsonRead.Str(f["data"]) : string.Empty)));
            }
        }
        catch (FormatException)
        {
            return Error(400, L("файл повреждён при передаче", "a file was damaged in transfer"));
        }

        var note = JsonRead.Truthy(value["note"]) ? JsonRead.Str(value["note"]) : string.Empty;
        var paths = TaskControl.AttachFiles(store, tid, files, note.Length > 20000 ? note[..20000] : note, source: "panel");
        var (code, output) = Done(store);
        output["files"] = new JsonArray([.. paths.Select(p => (JsonNode?)Path.GetFileName(p))]);
        return (code, output);
    }

    private (int, JsonObject) AllowPaths(Store store, JsonObject body)
    {
        var tid = Id(body);
        if (tid is null)
        {
            return Unknown();
        }

        var paths = body["value"] is JsonArray list
            ? list.Select(x => JsonRead.Str(x)).ToList()
            : ListSplitRegex().Split(Value(body)).ToList();
        TaskControl.AllowPaths(store, tid, paths.Where(p => p.Trim().Length > 0), cmd => _c.QueueOrApply(store, cmd), _c.Clock);
        return Done(store);
    }

    private (int, JsonObject) After(Store store, JsonObject body)
    {
        var tid = Id(body);
        if (tid is null)
        {
            return Unknown();
        }

        var value = Value(body).Trim();
        var dep = value.TrimStart('-').Trim();
        if (dep.Length == 0)
        {
            return Error(400, L("впишите id задачи или проект/id", "enter a task id or project/id"));
        }

        Prompts.SetAfter(store, tid, dep, remove: value.StartsWith('-'), clock: _c.Clock);
        return Done(store);
    }

    /// <summary>
    /// <c>goal_rounds</c>: more rounds for a goal; the value is their number (1 to 100). A goal whose rounds ran out goes
    /// on; the queue pass applies the command.
    /// </summary>
    private (int, JsonObject) GoalRounds(Store store, JsonObject body)
    {
        var tid = Id(body);
        if (tid is null)
        {
            return Unknown();
        }

        if (store.Task(tid) is not { } t || JsonRead.AsString(t["kind"]) != "goal")
        {
            return Error(400, L("это не цель", "this is not a goal"));
        }

        if (!Open(store, tid))
        {
            return Error(400, L("цель уже завершена", "the goal is already finished"));
        }

        if (body["value"] is not JsonValue v || JsonRead.Int(v) is not { } n || n is < 1 or > 100 || v.TryGetValue<bool>(out _))
        {
            return Error(400, L("число кругов — от 1 до 100", "the number of rounds is 1 to 100"));
        }

        return Command(store, new JsonObject { ["cmd"] = "goal_rounds", ["id"] = tid, ["n"] = n, ["source"] = "panel" });
    }

    /// <summary>
    /// <c>enqueue</c>: the value is <c>{title, text}</c>: a new task with an id from the title. <c>kind</c> (<c>task</c>
    /// by default, or <c>goal</c>) and, for a goal, <c>goal_rounds</c> go to the intake as they are. <c>design</c>: the
    /// task begins with the interface design; refused in a project without a UI preview.
    /// </summary>
    private (int, JsonObject) Enqueue(Store store, JsonObject body, string origin)
    {
        if (body["value"] is not JsonObject value)
        {
            return Error(400, L("нужны название и текст задачи", "a task title and text are needed"));
        }

        var title = OneLine(JsonRead.Truthy(value["title"]) ? JsonRead.Str(value["title"]) : string.Empty, 200);
        var text = (JsonRead.Truthy(value["text"]) ? JsonRead.Str(value["text"]) : string.Empty).Trim();
        if (text.Length == 0 || text.Length > 20000)
        {
            return Error(400, L("пустой или слишком длинный текст задачи", "the task text is empty or too long"));
        }

        var kind = JsonRead.Truthy(value["kind"]) ? JsonRead.Str(value["kind"]) : "task";
        if (kind is not ("task" or "goal"))
        {
            return Error(400, L("тип задачи: task или goal", "task type: task or goal"));
        }

        var design = kind == "task" && value["design"] is JsonValue dv && dv.TryGetValue<bool>(out var asked) && asked;
        if (design && !DesignStage.Available(store.Config()))
        {
            return Error(400, DesignStage.NoPreviewText()); // the page showed the settings from before
        }

        long? goalRounds = null;
        if (kind == "goal" && value["goal_rounds"] is { } gr)
        {
            if (gr is not JsonValue grv || JsonRead.Int(grv) is not { } g || g is < 1 or > 100 || grv.TryGetValue<bool>(out _))
            {
                return Error(400, L("число кругов — от 1 до 100", "the number of rounds is 1 to 100"));
            }

            goalRounds = g;
        }

        var tickLock = new FileLock(Path.Combine(store.Runs, "tick.lock"), staleMinutes: 15, _c.Clock);
        if (!tickLock.Acquire(120))
        {
            return Error(400, L("очередь занята дольше 2 минут, повторите позже", "the queue is busy for more than 2 minutes, try again later"));
        }

        string tid;
        try
        {
            tid = ActionTexts.TaskIdFor(store, title.Length > 0 ? title : TextTools.SplitLines(text)[0]);
            var raw = new JsonObject
            {
                ["id"] = tid,
                ["title"] = title.Length > 0 ? title : tid,
                ["text"] = text,
            };
            if (kind == "goal")
            {
                raw["kind"] = kind;
                if (goalRounds is { } g)
                {
                    raw["goal_rounds"] = g;
                }
            }

            if (design)
            {
                raw[TaskKeys.Design] = true;
            }

            store.SaveTask(TaskIntake.NormalizeTask(raw, _c.Clock));
            var (ru, en) = ActionTexts.Source(origin);
            store.Event("enqueued", tid, L($"{tid}: поставлена в очередь ({ru})", $"{tid}: queued ({en})"));
        }
        finally
        {
            tickLock.Release();
        }

        _c.Hurry(store);
        return Ok(new JsonObject { ["id"] = tid });
    }

    [GeneratedRegex(@"[,\n]+")]
    private static partial Regex ListSplitRegex();
}
