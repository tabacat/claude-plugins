using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Queue.Prompts;
using static Aiflow.Core.Lang;

namespace Aiflow.Commands;

/// <summary><c>aiflow model</c>: the planner, designer and worker model, effort and context window of a task.</summary>
public static class ModelCommand
{
    public static int Run(CliContext c)
    {
        var a = c.Args;
        var changes = new List<(string Field, string Value)>();
        foreach (var (field, dest) in new[]
                 {
                     ("planner_model", "planner"), ("planner_effort", "planner_effort"), ("planner_context", "planner_context"),
                     ("designer_model", "designer"), ("designer_effort", "designer_effort"), ("designer_context", "designer_context"),
                     ("worker_model", "worker"), ("worker_effort", "worker_effort"), ("worker_context", "worker_context"),
                 })
        {
            if (a.Str(dest) is { } value)
            {
                changes.Add((field, value));
            }
        }

        var (st, tid) = Prompts.TaskRef(c.Store(c.Root), a.Str("id")!);
        var (now, notes) = SetModels(st, tid, changes, c.Clock);
        c.PokeOwner(st);
        var shown = string.Join(", ", now.Where(kv => JsonRead.Truthy(kv.Value)).Select(kv => $"{kv.Key} = {JsonRead.Str(kv.Value)}"));
        c.Print($"{a.Str("id")}: {(shown.Length > 0 ? shown : L("всё по настройкам проекта", "all from the project settings"))}");
        foreach (var n in notes)
        {
            c.Print(L("Внимание: ", "Warning: ") + n);
        }

        return 0;
    }

    /// <summary>
    /// Sets the model, effort and context window of the planner, designer and worker of a task (<c>default</c>: back to the
    /// project settings). Works for the sessions that are not started yet. Returns the settings and the warnings.
    /// </summary>
    public static (JsonObject Settings, List<string> Notes) SetModels(Store store, string tid,
        IReadOnlyList<(string Field, string Value)> changes, TimeProvider? clock = null)
    {
        var clean = new List<(string Field, string? Value)>();
        foreach (var (field, value) in changes)
        {
            if (Models.ModelFields.Contains(field))
            {
                clean.RemoveAll(x => x.Field == field);
                clean.Add((field, Models.CheckModelField(field, value)));
            }
        }

        if (clean.Count == 0)
        {
            throw new AiflowError(L(
                "укажите, что менять: --planner, --planner-effort, --planner-context, --worker, --worker-effort, --worker-context (или --designer, --designer-effort, --designer-context)",
                "say what to change: --planner, --planner-effort, --planner-context, --worker, --worker-effort, --worker-context (or --designer, --designer-effort, --designer-context)"));
        }

        var tickLock = new FileLock(Path.Combine(store.Runs, "tick.lock"), staleMinutes: 15, clock);
        if (!tickLock.Acquire(120))
        {
            throw new AiflowError(L("очередь занята дольше 2 минут, повторите позже", "the queue is busy for more than 2 minutes, try again later"));
        }

        try
        {
            var t = store.Task(tid);
            if (!JsonRead.Truthy(t))
            {
                throw new AiflowError(L($"нет задачи {tid}", $"no task {tid}"));
            }

            var state = JsonRead.AsString(t!["state"]);
            if (state is not null && TaskStates.Terminal.Contains(state))
            {
                throw new AiflowError(L($"задача {tid} уже завершена", $"task {tid} is already finished"));
            }

            var notes = new List<string>();
            var sessions = t["sessions"] as JsonObject;
            foreach (var (field, value) in clean)
            {
                var role = field.Split('_')[0];
                if (value is null)
                {
                    t.Remove(field);
                }
                else
                {
                    t[field] = value;
                }

                if (JsonRead.Truthy(sessions?[role]) && !(role == "planner" && JsonRead.AsString(t["state"]) == "new"))
                {
                    var who = Core.CliTools.CliCatalog.RoleName(role);
                    var note = L($"{who} этой задачи уже запущен: новая настройка подействует только на следующую его сессию",
                        $"the {who} of this task is already running: the new setting works only for its next session");
                    if (!notes.Contains(note))
                    {
                        notes.Add(note);
                    }
                }
            }

            string Shown(string sep) => string.Join(", ", clean.Select(x => $"{x.Field}{sep}{x.Value ?? L("по умолчанию", "default")}"));
            if (t["history"] is not JsonArray history)
            {
                t["history"] = history = [];
            }

            history.Add(new JsonObject
            {
                ["at"] = Time.Iso(clock),
                ["from"] = t["state"]?.DeepClone(),
                ["to"] = t["state"]?.DeepClone(),
                ["note"] = L("модели: ", "models: ") + Shown("="),
            });
            store.SaveTask(t);
            store.Event("config", tid, $"{tid}: " + Shown(" = "));
            var settings = new JsonObject();
            foreach (var f in Models.ModelFields)
            {
                settings[f] = t[f]?.DeepClone();
            }

            return (settings, notes);
        }
        finally
        {
            tickLock.Release();
        }
    }
}
