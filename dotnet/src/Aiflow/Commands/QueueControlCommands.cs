using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Queue.Prompts;
using static Aiflow.Core.Lang;

namespace Aiflow.Commands;

/// <summary>
/// The short commands of the queue (<c>pause</c>, <c>resume</c>, <c>fix-base</c>, <c>hold</c> with <c>unhold</c>,
/// <c>retry</c>): each puts one command into the queue through <see cref="TickCommand.QueueOrApply"/>.
/// </summary>
public static class QueueControlCommands
{
    public static int Pause(CliContext c)
    {
        TickCommand.QueueOrApply(c, c.Store(c.Root), new JsonObject { ["cmd"] = "pause", ["reason"] = c.Args.Str("reason") ?? string.Empty });
        c.Print(L("Пауза поставлена (новые сессии не запускаются, работающие продолжают).",
            "The queue is paused (new sessions do not start, running ones continue)."));
        return 0;
    }

    /// <summary>Lifts the manual pauses; <c>--red</c> lets review and merge go on with a red base branch.</summary>
    public static int Resume(CliContext c)
    {
        var store = c.Store(c.Root);
        var pauses = JsonRead.Or(store.Queue()["pauses"], null) as JsonObject;
        if (c.Args.Flag("red"))
        {
            // a red base branch: review and merge go on by the user's decision, another task already fixes it or the
            // build fails not because of the code
            if (pauses?.ContainsKey("integration_red") != true)
            {
                c.Print(L("Базовая ветка не держит ревью и мерж: продолжать нечего.",
                    "The base branch does not hold review and merge: nothing to continue."));
                return 0;
            }

            TickCommand.QueueOrApply(c, store, new JsonObject { ["cmd"] = "accept_red" });
            c.Print(L("Ревью и мерж продолжают, хотя базовая ветка красная. Покраснеет следующий коммит — пауза вернётся.",
                "Review and merge continue though the base branch is red. If the next commit turns red, the pause returns."));
            return 0;
        }

        var queuePauses = TaskStates.QueuePauses(pauses);
        var kept = TaskStates.KeptPauses(pauses).Where(queuePauses.Contains).ToList();
        var held = (pauses ?? []).Select(p => p.Key).Where(TaskStates.ReviewPauses.Contains).ToList();
        TickCommand.QueueOrApply(c, store, new JsonObject { ["cmd"] = "resume" });
        if (kept.Count > 0)
        {
            c.Print(L("Очередь всё ещё на паузе, эта команда её не снимает: ",
                "The queue is still paused, this command does not lift it: ") + TaskStates.KeptPauseText(kept) + ".");
        }
        else
        {
            c.Print(L("Очередь возобновлена.", "The queue continues.")
                + (held.Count > 0 ? L(" Ревью и мерж ждут: ", " The review and the merge wait: ") + TaskStates.KeptPauseText(held) + "." : string.Empty)
                + (held.Contains("integration_red")
                    ? L(" Продолжить их при красной ветке: aiflow resume --red; поставить задачу на починку: aiflow fix-base.",
                        " To continue them with the red branch: aiflow resume --red; to add a task that fixes it: aiflow fix-base.")
                    : string.Empty));
        }

        var waits = LimitHolds.Read().Select(h => Subscriptions.Name(h.Key)).ToList();
        if (waits.Count > 0)
        {
            var names = string.Join(", ", waits);
            c.Print(L($"Шаги на подписке ждут вашего разрешения по лимиту: {names}. Эта команда его не даёт: нажмите «Разрешить работу» в панели aiflow.",
                $"The steps on a subscription wait for your permission at its limit: {names}. This command does not give it: press \"Allow the work\" in the aiflow panel."));
        }

        return 0;
    }

    /// <summary>Adds a task that fixes the red base branch (with <c>base_fix</c> "ask" the queue does not).</summary>
    public static int FixBase(CliContext c)
    {
        var store = c.Store(c.Root);
        if ((JsonRead.Or(store.Queue()["pauses"], null) as JsonObject)?.ContainsKey("integration_red") != true)
        {
            c.Print(L("Базовая ветка не держит ревью и мерж: чинить нечего.",
                "The base branch does not hold review and merge: nothing to fix."));
            return 0;
        }

        TickCommand.QueueOrApply(c, store, new JsonObject { ["cmd"] = "fix_base" });
        c.Print(L("Задача на починку базовой ветки будет поставлена на ближайшем проходе очереди.",
            "The task that fixes the base branch is added on the next queue pass."));
        return 0;
    }

    /// <summary>
    /// Pauses one task (<c>hold</c>) or lifts its pause (<c>unhold</c>); "project/id" is a task of a neighbour.
    /// </summary>
    public static int Hold(CliContext c)
    {
        var on = c.Args.Str("cmd") == "hold";
        var id = c.Args.Str("id")!;
        var (store, tid) = Prompts.TaskRef(c.Store(c.Root), id);
        var t = store.Task(tid) ?? throw new AiflowError(L($"нет задачи {id}", $"no task {id}"));
        if (TaskStates.Terminal.Contains(JsonRead.Str(t["state"])))
        {
            throw new AiflowError(L($"{id} уже завершена", $"{id} is already finished"));
        }

        TickCommand.QueueOrApply(c, store, new JsonObject
        {
            ["cmd"] = on ? "hold" : "unhold",
            ["id"] = tid,
            ["reason"] = on ? c.Args.Str("reason") ?? string.Empty : string.Empty,
        });
        c.Print(on
            ? L($"{id}: на паузе — очередь её не двигает, идущий ход сессии доработает. Снять: aiflow unhold {id}",
                $"{id}: paused — the queue does not move it, a running session turn finishes. Lift: aiflow unhold {id}")
            : L($"{id}: продолжает работу", $"{id}: resumed"));
        return 0;
    }

    /// <summary>Queues a retry; "project/id" is a task of a neighbour.</summary>
    public static int Retry(CliContext c)
    {
        var id = c.Args.Str("id")!;
        var (store, tid) = Prompts.TaskRef(c.Store(c.Root), id);
        if (store.Task(tid) is null)
        {
            throw new AiflowError(L($"нет задачи {id}", $"no task {id}"));
        }

        TickCommand.QueueOrApply(c, store, new JsonObject { ["cmd"] = "retry", ["id"] = tid });
        c.Print(L($"Повтор {id} поставлен.", $"Retry of {id} is queued."));
        return 0;
    }
}
