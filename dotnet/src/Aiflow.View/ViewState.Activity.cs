using System.Globalization;
using System.Text.Json.Nodes;
using Aiflow.Core;
using static Aiflow.View.ViewNodes;

namespace Aiflow.View;

/// <summary>What the review and the plan check of a task are busy with.</summary>
public static partial class ViewState
{
    /// <summary><c>limit_text</c>: the line of a task whose session stopped at the usage limit.</summary>
    public static string LimitText(JsonObject q, TimeProvider? clock = null)
    {
        var until = Time.ParseIso(Text(Obj(Obj(q["pauses"])?["rate_limit"])?["until"]));
        if (until is { } u)
        {
            var at = TimeZoneInfo.ConvertTime(u, (clock ?? TimeProvider.System).LocalTimeZone)
                .ToString("HH:mm", CultureInfo.InvariantCulture);
            return Lang.L($"остановилась на лимите использования — продолжит сама в {at}",
                $"stopped at the usage limit — resumes on its own at {at}");
        }

        return Lang.L("остановилась на лимите использования — продолжит сама после сброса",
            "stopped at the usage limit — resumes on its own after the reset");
    }

    /// <summary>
    /// <c>review_activity</c>: what the review of the task is busy with: waiting for CI, the opencode reviewer, the merge
    /// or the worker. <c>aiflow review</c> writes its phase (<c>.aiflow/&lt;id&gt;/phase.json</c>) while it works.
    /// <paramref name="reviews"/>: <c>review.json</c> by task id (default: read from <paramref name="store"/>).
    /// </summary>
    public static string? ReviewActivity(Store store, JsonObject t, string? sessionState, long maxRounds, TimeProvider? clock = null,
        Func<string, JsonNode?>? reviews = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        reviews ??= store.Review;
        var st = JsonRead.AsString(t["state"]);
        var ci = Ci.CiText(Obj(t["ci"]));
        var ciTail = ci.Length > 0 ? $"; CI: {ci}" : string.Empty;
        if (st == "ready")
        {
            var wait = t["review_wait"];
            return (JsonRead.Truthy(wait)
                ? Lang.L($"ждёт ревью {JsonRead.Str(wait)}: общие файлы", $"waits for review {JsonRead.Str(wait)}: shared files")
                : Lang.L("в очереди на ревью", "queued for review")) + ciTail;
        }

        if (st != "in_review")
        {
            return null;
        }

        var id = JsonRead.Str(t["id"]);
        var ph = Phase(store, id);
        if (ph.Count > 0 && ProcessInfo.OwnerAlive(ph) != 0)
        {
            var mins = (long)Time.AgeMinutes(Text(JsonRead.Or(ph["since"], ph["at"])), clock);
            var took = mins >= 1 ? Lang.L($" ({mins} мин)", $" ({mins} min)") : string.Empty;
            switch (JsonRead.AsString(ph["phase"]))
            {
                case "ci_appear":
                    return Lang.L("ждёт, пока GitHub запустит CI", "waiting for GitHub to start CI") + took;
                case "ci":
                    return (JsonRead.Truthy(ph["reviewed"])
                        ? Lang.L("ревьюер ответил, ждёт CI", "reviewer answered, waiting for CI")
                        : Lang.L("ждёт CI", "waiting for CI")) + (ci.Length > 0 ? $": {ci}" : string.Empty) + took;
                case "reviewer":
                    var more = PhaseProgress(ph);
                    var rnd = $"{JsonRead.Str(JsonRead.Or(ph["round"], "?"))}/{maxRounds}";
                    return Lang.L($"ревьюер opencode, раунд {rnd}", $"opencode reviewer, round {rnd}")
                        + (more.Count > 0 ? ": " + string.Join(", ", more) : string.Empty) + took + ciTail;
                case "merge":
                    return Lang.L("мерж", "merging") + took;
            }
        }

        if (TaskApproval.Of(t).Reviewed)
        {
            return Lang.L("одобрен, ждёт мержа", "approved, waiting for merge") + ciTail;
        }

        if (JsonRead.Truthy(t["auto_review"]))
        {
            return Lang.L("aiflow запускает ревью", "aiflow is starting the review");
        }

        if (sessionState == "working")
        {
            var rv = Obj(reviews(id)) ?? [];
            if (JsonRead.AsString(rv["status"]) == "ci_failed")
            {
                var failed = JsonRead.Truthy(rv["failed"])
                    ? ": " + string.Join(", ", (rv["failed"] as JsonArray ?? []).Select(JsonRead.Str))
                    : string.Empty;
                return Lang.L($"CI упал{failed} — исполнитель чинит", $"CI failed{failed} — the worker is fixing it");
            }

            if (JsonRead.AsString(rv["status"]) == "changes_requested")
            {
                var rnd = $"{JsonRead.Str(JsonRead.Or(rv["round"], "?"))}/{maxRounds}";
                return Lang.L($"исполнитель правит замечания ревьюера (раунд {rnd})",
                    $"the worker is addressing review comments (round {rnd})");
            }

            return Lang.L("исполнитель: слияние с базой, тесты или правки", "worker: merging the base branch, tests or fixes");
        }

        return null;
    }

    /// <summary><c>plan_check_activity</c>: what the plan review is busy with, the line under the task title in the panel.</summary>
    public static string PlanCheckActivity(JsonObject t, Store? store = null, TimeProvider? clock = null)
    {
        var pc = Obj(t["plan_check"]) ?? [];
        var phase = Text(pc["phase"]) ?? string.Empty;
        if (phase == "reviewing" && store is not null)
        {
            // a plan review runs for tens of minutes: without steps and minutes it looks stuck in the panel
            var ph = Phase(store, JsonRead.Str(t["id"]));
            var more = PhaseProgress(ph);
            var mins = (long)Time.AgeMinutes(Text(JsonRead.Or(ph["since"], pc["started_at"])), clock);
            if (JsonRead.AsString(ph["phase"]) == "plan_reviewer" && more.Count > 0)
            {
                var took = mins >= 1 ? Lang.L($" ({mins} мин)", $" ({mins} min)") : string.Empty;
                return Lang.L("ревьюер проверяет план: ", "the reviewer is checking the plan: ") + string.Join(", ", more) + took
                    + Lang.L("; одобрение — после ревью", "; approval after the review");
            }
        }

        if (phase == "reviewing")
        {
            return Lang.L("ревьюер проверяет план, одобрение — после ревью", "the reviewer is checking the plan, approval after the review");
        }

        if (phase == "answering")
        {
            var n = JsonRead.Str(JsonRead.Or(pc["findings"], 0));
            return Lang.L($"планировщик отвечает на замечания ревьюера ({n})", $"the planner is answering the reviewer's comments ({n})");
        }

        return Lang.L("план ждёт ревьюера, одобрение — после ревью", "the plan waits for the reviewer, approval after the review");
    }

    /// <summary><c>phase_progress</c>: what the reviewer does now, its steps and tokens: parts of the activity line.</summary>
    public static List<string> PhaseProgress(JsonObject ph)
    {
        var more = new List<string>();
        if (JsonRead.Truthy(ph["doing"]))
        {
            more.Add(JsonRead.Str(ph["doing"]));
        }

        if (JsonRead.Truthy(ph["steps"]))
        {
            var steps = JsonRead.Str(ph["steps"]);
            more.Add(Lang.L($"шаг {steps}", $"step {steps}"));
        }

        if (JsonRead.Truthy(ph["tokens"]))
        {
            var tokens = Formats.Tokens(JsonRead.Int(ph["tokens"]) ?? 0);
            more.Add(Lang.L($"{tokens} токенов", $"{tokens} tokens"));
        }

        return more;
    }

    /// <summary>
    /// The review process of the task is merging the PR right now (live <c>phase.json</c> with the phase <c>merge</c>):
    /// <c>awaiting_merge</c> is not set yet, the merge goes straight to <c>merged</c>.
    /// </summary>
    public static bool IsMerging(Store store, JsonObject t)
    {
        if (State(t) != "in_review")
        {
            return false;
        }

        var ph = Phase(store, JsonRead.Str(t["id"]));
        return ph.Count > 0 && JsonRead.AsString(ph["phase"]) == "merge" && ProcessInfo.OwnerAlive(ph) != 0;
    }

    /// <summary>
    /// The reviewer approved and the queue has not read it yet: the newest report is the worker's <c>approved</c> one and
    /// <c>report_seen</c> is not its id. The review process already removed <c>phase.json</c>, and the dispatcher sets
    /// <c>awaiting_merge</c> (or sees the PR merged) only on its next pass: until then the board stays on "Merge".
    /// </summary>
    public static bool ApprovalPending(Store store, JsonObject t)
    {
        if (State(t) != "in_review")
        {
            return false;
        }

        return Obj(store.Report(JsonRead.Str(t["id"]))) is { Count: > 0 } rep && JsonRead.AsString(rep["role"]) == "worker"
            && JsonRead.AsString(rep["status"]) == "approved" && !JsonNode.DeepEquals(rep["rid"], t["report_seen"]);
    }
}
