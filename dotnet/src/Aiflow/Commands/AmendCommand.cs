using System.Globalization;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Queue.Prompts;
using static Aiflow.Core.Lang;

namespace Aiflow.Commands;

/// <summary><c>aiflow amend</c>: an amendment of a running task, or amendments moved to another task.</summary>
public static class AmendCommand
{
    public static int Run(CliContext c)
    {
        var a = c.Args;
        var id = a.Str("id")!;
        // "project/id": a task of a neighbour project, which the coordinator or the planner queued there itself
        var (store, tid) = Prompts.TaskRef(c.Store(c.Root), id);
        var moved = a.Str("moved");
        var to = a.Str("to");
        if (!string.IsNullOrEmpty(moved) || !string.IsNullOrEmpty(to))
        {
            if (string.IsNullOrEmpty(moved) || string.IsNullOrEmpty(to))
            {
                throw new AiflowError(L("--moved и --to задаются вместе", "--moved and --to go together"));
            }

            if (a.List("text") is { Count: > 0 } || !string.IsNullOrEmpty(a.Str("file")))
            {
                throw new AiflowError(L("--moved не сочетается с текстом дополнения", "--moved cannot be combined with amendment text"));
            }

            var numbers = new SortedSet<long>();
            foreach (var x in moved.Split(','))
            {
                if (x.Trim().Length == 0)
                {
                    continue;
                }

                numbers.Add(Args.ArgNumbers.Int(x) ?? throw new AiflowError(L("--moved: номера дополнений через запятую, например 1,2",
                    "--moved: amendment numbers separated by commas, for example 1,2")));
            }

            if (numbers.Count == 0)
            {
                throw new AiflowError(L("--moved: нет номеров", "--moved: no numbers"));
            }

            MoveAmendments(store, tid, [.. numbers], to, c.Clock);
            c.PokeOwner(store);
            var nums = string.Join(", ", numbers);
            c.Print(L($"{id}: дополнение {nums} вынесено в задачу {to}: оно больше не часть этой задачи. Назовите новую задачу в отчёте и в ответе в PR",
                $"{id}: amendment {nums} is moved to task {to}: it is no longer a part of this task. Name the new task in the report and in the PR reply"));
            return 0;
        }

        var t = store.Task(tid) ?? throw new AiflowError(L($"задача {id} не найдена", $"task {id} is not found"));
        var state = JsonRead.Str(t["state"]);
        if (TaskStates.Terminal.Contains(state))
        {
            var label = TaskStates.StageLabel.TryGetValue(state, out var l) ? l : state;
            throw new AiflowError(L($"задача {id} уже завершена ({label}) — поставьте новую",
                $"task {id} is already finished ({label}): queue a new one"));
        }

        var file = a.Str("file");
        var text = !string.IsNullOrEmpty(file)
            ? file == "-" ? c.ReadStdin() : c.ReadText(file)
            : string.Join(" ", a.List("text") ?? []);
        if (text.Trim().Length == 0)
        {
            throw new AiflowError(L("пустое дополнение: передайте текст аргументом или --file",
                "empty amendment: give the text as an argument or with --file"));
        }

        TickCommand.QueueOrApply(c, store, new JsonObject { ["cmd"] = "amend", ["id"] = tid, ["text"] = text, ["source"] = "cli" });
        EnqueueCommand.ForgetUserPrompts(c.Root);
        var who = state is "discussing" or "answered" ? L("сессия вопроса или обсуждения", "question or discussion session")
            : state == DesignStage.State || (state == "new" && DesignStage.Pending(t)) ? L("дизайнер", "designer")
            : state is "new" or "planning" or "plan_check" or "plan_review" && !TaskApproval.Of(t).Plan ? L("планировщик", "planner")
            : L("исполнитель", "worker");
        c.Print(L($"{id}: дополнение принято — его получит ", $"{id}: the amendment is accepted; it goes to the ") + who + ".");
        return 0;
    }

    /// <summary>
    /// Marks amendments of a task as moved to another task: they stop being a part of this one (the reviewer does not
    /// require them, the session does not get them). Writes at once, under <c>tick.lock</c>: the errors are
    /// synchronous, and on an error nothing changes.
    /// </summary>
    public static void MoveAmendments(Store store, string tid, IReadOnlyList<long> numbers, string target, TimeProvider? clock = null)
    {
        var tickLock = new FileLock(Path.Combine(store.Runs, "tick.lock"), staleMinutes: 15, clock);
        if (!tickLock.Acquire(120))
        {
            throw new AiflowError(L("очередь занята дольше 2 минут, повторите позже", "the queue is busy for more than 2 minutes, try again later"));
        }

        try
        {
            var t = store.Task(tid) ?? throw new AiflowError(L($"задача {tid} не найдена", $"task {tid} is not found"));
            if (TaskStates.Terminal.Contains(JsonRead.Str(t["state"])))
            {
                throw new AiflowError(L($"задача {tid} уже завершена", $"task {tid} is already finished"));
            }

            JsonObject? other;
            bool same;
            var (project, depId) = Deps.SplitDep(target);
            if (project is not null)
            {
                other = Deps.DepTask(store, target).Task;
                same = project == CliContext.Name(store.Root) && depId == tid;
            }
            else
            {
                other = store.Task(target);
                same = target == tid;
            }

            if (same)
            {
                throw new AiflowError(L("нельзя вынести дополнение в ту же задачу", "an amendment cannot be moved to the same task"));
            }

            if (other is null || other.Count == 0)
            {
                throw new AiflowError(L($"задачи {target} нет", $"there is no task {target}"));
            }

            var items = new Dictionary<long, JsonObject>();
            foreach (var am in (t["amendments"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if (JsonRead.Int(am["n"]) is { } n)
                {
                    items[n] = am;
                }
            }

            foreach (var n in numbers)
            {
                if (!items.TryGetValue(n, out var item))
                {
                    throw new AiflowError(L($"у задачи {tid} нет дополнения №{n}", $"task {tid} has no amendment #{n}"));
                }

                if (JsonRead.Truthy(item["moved_to"]))
                {
                    var was = JsonRead.Str(item["moved_to"]);
                    throw new AiflowError(L($"дополнение №{n} уже вынесено в задачу {was}", $"amendment #{n} is already moved to task {was}"));
                }
            }

            var stamp = Time.Iso(clock);
            foreach (var n in numbers)
            {
                items[n]["moved_to"] = target;
                items[n]["moved_at"] = stamp;
            }

            if (t["history"] is not JsonArray history)
            {
                t["history"] = history = [];
            }

            history.Add(new JsonObject
            {
                ["at"] = stamp,
                ["event"] = "amendment_moved",
                ["n"] = new JsonArray([.. numbers.Select(n => (JsonNode?)JsonValue.Create(n))]),
                ["to"] = target,
            });
            store.SaveTask(t);
            var nums = string.Join(", ", numbers.Select(n => n.ToString(CultureInfo.InvariantCulture)));
            store.Event("amend_moved", tid, L($"{tid}: дополнение {nums} вынесено в задачу {target}", $"{tid}: amendment {nums} moved to task {target}"));
        }
        finally
        {
            tickLock.Release();
        }
    }
}
