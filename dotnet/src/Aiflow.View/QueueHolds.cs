using System.Globalization;
using System.Text.Json.Nodes;
using Aiflow.Core;
using static Aiflow.View.ViewNodes;

namespace Aiflow.View;

/// <summary>What holds the queue, the review or a task in the panel state, and what lets it go.</summary>
internal static class QueueHolds
{
    /// <summary>What aiflow does with a red base branch, or what a person does when it does not fix it.</summary>
    public static string BaseFixNote(JsonObject q, JsonObject? cfg, IReadOnlyDictionary<string, JsonObject>? byId, TimeProvider? clock = null)
    {
        var byHand = Lang.L("почините ветку или перезапустите упавшую сборку", "fix the branch or rerun the failed build");
        var mode = Goals.BaseFixMode(cfg, byId?.Values ?? []);
        var fix = Obj(q["base_fix"]) ?? [];
        if (mode == "off" && !JsonRead.Truthy(fix["wanted"]) && !JsonRead.Truthy(fix["task"]))
        {
            return byHand;
        }

        var decide = Lang.L("решите: поставить задачу на починку или продолжить ревью и мерж, если ветку уже чинит другая задача",
            "decide: add a task to fix it, or continue review and merge if another task already fixes the branch");
        var network = JsonRead.Truthy(fix["infra"]) && JsonRead.AsString(fix["infra_kind"]) == "network";
        if (network && !JsonRead.Truthy(fix["wanted"]) && !JsonRead.Truthy(fix["task"]))
        {
            var minutes = BaseInfra.Minutes(cfg);
            var count = JsonRead.Int(JsonRead.Or(fix["infra_reruns"], 0)) ?? 0;
            var next = JsonRead.Truthy(fix["rerun_at"]) && DateTimeOffset.TryParse(JsonRead.Str(fix["rerun_at"]), out var last)
                ? Formats.When(last.AddMinutes(minutes).ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture), clock)
                : Lang.L("на ближайшем проходе", "on the next pass");
            return Lang.L($"сбой сети GitHub, не кода; aiflow перезапускает упавшие задания раз в {minutes} мин: "
                    + $"перезапусков {count}, следующий {(JsonRead.Truthy(fix["rerun_at"]) ? "в " : string.Empty)}{next}",
                $"GitHub network failure, not the code; aiflow reruns the failed jobs every {minutes} min: "
                    + $"{count} reruns so far, the next one {(JsonRead.Truthy(fix["rerun_at"]) ? "at " : string.Empty)}{next}");
        }

        if (JsonRead.Truthy(fix["infra"]) && !network)
        {
            var infra = JsonRead.Str(fix["infra"]);
            var at = JsonRead.Truthy(fix["rerun_at"]) ? Formats.When(JsonRead.Str(fix["rerun_at"]), clock) : string.Empty;
            return Lang.L($"{infra}; aiflow перезапускает упавшие задания сам" + (at.Length > 0 ? $" (последний раз в {at})" : string.Empty)
                    + ", задачу на починку не ставит. Если раннеры офлайн — поднимите их",
                $"{infra}; aiflow reruns the failed jobs itself" + (at.Length > 0 ? $" (last at {at})" : string.Empty)
                    + " and queues no fix task. If the runners are offline, bring them back");
        }

        if (JsonRead.Truthy(fix["task"]))
        {
            var task = JsonRead.Str(fix["task"]);
            var state = byId?.GetValueOrDefault(task)?["state"];
            if (IsIn(state, TaskStates.Terminal))
            {
                return Lang.L($"задача {task} закончилась, а ветка всё ещё красная — {decide}",
                    $"task {task} has ended, but the branch is still red — {decide}");
            }

            return JsonRead.AsString(state) == "needs_human"
                ? Lang.L($"чинит задача {task}, и ей нужны вы", $"task {task} is fixing it and needs you")
                : Lang.L($"чинит задача {task}", $"task {task} is fixing it");
        }

        if (JsonRead.Truthy(fix["wanted"]))
        {
            return Lang.L("задача на починку будет поставлена на ближайшем проходе очереди",
                "the task to fix it is added on the next queue pass");
        }

        if (JsonRead.Truthy(fix["asked"]))
        {
            return Lang.L($"сборка упала и после перезапуска — {decide}", $"the build failed after the rerun too — {decide}");
        }

        var then = mode == "auto"
            ? Lang.L("поставит задачу на починку", "it queues a task to fix them")
            : Lang.L("спросит вас, что делать", "it asks you what to do");
        if (JsonRead.Truthy(fix["reruns"]))
        {
            var failed = Text(fix["failed"]) ?? string.Empty;
            var at = JsonRead.Truthy(fix["rerun_at"]) ? Formats.When(JsonRead.Str(fix["rerun_at"]), clock) : string.Empty;
            if (Lang.Current == "en")
            {
                var whatEn = failed.Length > 0 ? $"{failed} failed, " : string.Empty;
                return $"{whatEn}aiflow reran the failed build jobs{(at.Length > 0 ? " at " + at : string.Empty)} and waits for the result; "
                    + $"if they fail again, {then}";
            }

            var what = failed.Length > 0 ? $"упал{(char.IsDigit(failed[0]) ? "и" : string.Empty)} {failed}, " : string.Empty;
            return $"{what}aiflow перезапустил упавшие задания сборки{(at.Length > 0 ? " в " + at : string.Empty)}"
                + $" и ждёт их итога; упадут снова — {then}";
        }

        return mode == "auto"
            ? Lang.L("aiflow чинит сам: перезапускает упавшие задания сборки, а если они падают снова — ставит задачу на починку",
                "aiflow fixes it on its own: it reruns the failed build jobs, and if they fail again, it queues a task to fix them")
            : Lang.L("aiflow перезапускает упавшие задания сборки, а если они падают снова — спросит вас, что делать",
                "aiflow reruns the failed build jobs, and if they fail again, it asks you what to do");
    }

    /// <summary>
    /// The queue pause for the panel. <c>kept</c>: the reasons the "Resume queue" button does not lift (no base
    /// branch), each with what lifts it.
    /// </summary>
    public static JsonObject? PausedState(JsonObject q)
    {
        if (!JsonRead.Truthy(q["paused"]))
        {
            return null;
        }

        var output = q["paused"] is JsonObject paused ? (JsonObject)paused.DeepClone() : [];
        var pauses = Obj(q["pauses"]);
        var lifts = Lang.L("пауза снимется сама", "the pause lifts on its own");
        var queue = TaskStates.QueuePauses(pauses);
        var kept = new JsonArray();
        foreach (var r in TaskStates.KeptPauses(pauses).Where(queue.Contains))
        {
            kept.Add(new JsonObject { ["reason"] = r, ["lifts"] = TaskStates.PauseLifts.TryGetValue(r, out var l) ? l : lifts });
        }

        output["kept"] = kept;
        return output;
    }

    /// <summary>
    /// Review and merge wait while the queue works (a red base branch): what lets them go, what aiflow already does and
    /// the address of the failed build when it is known.
    /// </summary>
    public static JsonObject? ReviewHoldState(JsonObject q, JsonObject? cfg = null, IReadOnlyDictionary<string, JsonObject>? byId = null,
        TimeProvider? clock = null)
    {
        if (Obj(q["review_hold"]) is not { } hold)
        {
            return null;
        }

        var note = Text(hold["note"]) ?? string.Empty;
        var fix = Obj(q["base_fix"]) ?? [];
        var reasons = Items(hold["reasons"]).Select(JsonRead.Str).ToList();
        var reasonsNode = new JsonArray([.. reasons.Select(r => (JsonNode?)r)]);
        if (!reasons.Contains("integration_red"))
        {
            // only failed runners hold it: the panel needs its own title
            return new JsonObject
            {
                ["reasons"] = reasonsNode,
                ["at"] = C(hold["at"]),
                ["rerun"] = false,
                ["url"] = string.Empty,
                ["title"] = reasons.Count > 0 ? (TaskStates.PauseNames.TryGetValue(reasons[0], out var name) ? name : reasons[0]) : string.Empty,
                ["lifts"] = string.Join("; ", reasons.Select(r => TaskStates.PauseLifts.TryGetValue(r, out var l) ? l : string.Empty)),
            };
        }

        var task = JsonRead.Truthy(fix["task"]) ? JsonRead.Str(fix["task"]) : null;
        var loop = JsonRead.AsString(fix["infra_kind"]) == "network" && JsonRead.Truthy(fix["infra"]); // reruns until green: nothing to decide
        return new JsonObject
        {
            ["reasons"] = reasonsNode,
            ["at"] = C(hold["at"]),
            ["rerun"] = JsonRead.Truthy(fix["reruns"]) && task is null && !JsonRead.Truthy(fix["asked"]) && !JsonRead.Truthy(fix["wanted"])
                && TaskStates.BaseFixMode(cfg) != "off",
            ["ask"] = JsonRead.Truthy(fix["asked"]) && task is null && !JsonRead.Truthy(fix["wanted"]) && !loop,
            ["can_fix"] = !JsonRead.Truthy(fix["wanted"])
                && (task is null || IsIn(byId?.GetValueOrDefault(task)?["state"], TaskStates.Terminal)),
            ["lifts"] = TaskStates.PauseLifts["integration_red"] + ": " + BaseFixNote(q, cfg, byId, clock),
            ["url"] = note.StartsWith("http", StringComparison.Ordinal) ? note : string.Empty,
        };
    }

    /// <summary>The line of a task whose next step waits for the permission of the user (<see cref="LimitHolds"/>).</summary>
    public static string LimitHoldText(string provider)
    {
        var name = Subscriptions.Name(provider);
        return Lang.L($"ждёт разрешения: лимит {name}", $"waits for your permission: the limit of {name}");
    }

    /// <summary>The line of a paused task: why, and what to do so that it goes on.</summary>
    public static string HoldText(JsonObject t)
    {
        var h = Obj(t["hold"]) ?? [];
        var reason = JsonRead.Truthy(h["reason"]) ? $" ({JsonRead.Str(h["reason"])})" : string.Empty;
        return Lang.L($"на паузе{reason}: очередь её не двигает, идущий ход сессии доработает — нажмите «Продолжить»",
            $"paused{reason}: the queue does not move it, a running session turn finishes — press “Resume”");
    }
}
