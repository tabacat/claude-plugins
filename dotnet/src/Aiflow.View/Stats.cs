using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;

namespace Aiflow.View;

/// <summary>
/// The statistics of the project's tasks (<c>STATS_DAYS</c>, <c>STATS_STAGES</c>, <c>human_code</c>, <c>median</c>,
/// <c>percentile</c>, <c>stage_hours</c>, <c>build_stats</c>, <c>print_stats</c> of <c>aiflow_view.py</c>). The data
/// is a <see cref="JsonObject"/> with the Python keys, in the Python order; an integer stays an integer, a float a float.
/// </summary>
public static class Stats
{
    /// <summary><c>STATS_DAYS</c>: the default period.</summary>
    public const int DefaultDays = 30;

    /// <summary>The stage of the merge: not a task state, it lasts from the approval of the review to the merge of the PR.</summary>
    public const string MergeStage = "merge";

    /// <summary>
    /// <c>STATS_STAGES</c>: the stages the statistics show the time of, in the order of the pipeline. The last entry is
    /// the merge stage (<see cref="MergeStage"/>), counted by <see cref="MergeHours"/>, not by the history.
    /// </summary>
    public static IReadOnlyList<string> Stages { get; } =
        ["planning", "plan_check", "plan_review", "approved", "in_progress", "ready", "in_review", "needs_human", MergeStage];

    /// <summary>The label of a stage row.</summary>
    public static string StageLabelOf(string stage) =>
        stage == MergeStage ? Lang.L("мерж", "merge") : TaskStates.StageLabel.TryGetValue(stage, out var label) ? label : stage;

    /// <summary>
    /// The hours from the approval of the review to the merge of the PR (the last history entry
    /// <c>to: merged</c>, else <c>state_at</c>); null for a task that was not merged or was merged without an approval.
    /// </summary>
    public static double? MergeHours(JsonObject t)
    {
        if (JsonRead.AsString(t["state"]) != "merged" || Time.ParseIso(TaskApproval.Of(t).ReviewedAt) is not { } approved)
        {
            return null;
        }

        var merged = (t["history"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(h => JsonRead.AsString(h["to"]) == "merged")
            .Select(h => Time.ParseIso(JsonRead.AsString(h["at"])))
            .Where(at => at is not null)
            .OrderBy(at => at!.Value)
            .LastOrDefault() ?? Time.ParseIso(JsonRead.AsString(t["state_at"]));
        return merged is { } m && m >= approved ? (m - approved).TotalSeconds / 3600 : null;
    }

    /// <summary><c>human_code</c>: the code of the reason a task went to "needs a human" (a key of <c>HumanCodes.Codes</c>).</summary>
    public static string HumanCode(JsonObject h)
    {
        if (JsonRead.AsString(h["code"]) is { } code && HumanCodes.Codes.ContainsKey(code))
        {
            return code;
        }

        var note = (JsonRead.Truthy(h["note"]) ? JsonRead.Str(h["note"]) : string.Empty).ToLowerInvariant();
        foreach (var (candidate, words) in HumanCodes.CodeWords)
        {
            if (words.Any(w => note.Contains(w, StringComparison.Ordinal)))
            {
                return candidate;
            }
        }

        return "other";
    }

    /// <summary><c>median</c>; null for no values.</summary>
    public static double? Median(IEnumerable<double> values)
    {
        var v = values.Order().ToList();
        if (v.Count == 0)
        {
            return null;
        }

        var mid = v.Count / 2;
        return v.Count % 2 == 1 ? v[mid] : (v[mid - 1] + v[mid]) / 2;
    }

    /// <summary><c>percentile</c>: the value that the share <paramref name="q"/> of the values does not exceed (the nearest rank).</summary>
    public static double? Percentile(IEnumerable<double> values, double q)
    {
        var v = values.Order().ToList();
        return v.Count == 0 ? null : v[Math.Max(0, Math.Min(v.Count - 1, (int)Math.Ceiling(q * v.Count) - 1))];
    }

    /// <summary>
    /// <c>stage_hours</c>: the hours a task spent in each stage, by the history of its transitions. The unfinished stage
    /// of a running task lasts until now. The history keeps the last <c>HISTORY_KEEP</c> transitions: the start of a
    /// task that went round longer is not counted.
    /// </summary>
    public static OrderedDictionary<string, double> StageHours(JsonObject t, TimeProvider? clock = null)
    {
        var output = new OrderedDictionary<string, double>(StringComparer.Ordinal);
        var hist = (t["history"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Select(h => (Entry: h, At: Time.ParseIso(JsonRead.AsString(h["at"]))))
            .Where(h => h.At is not null)
            .OrderBy(h => h.At!.Value)
            .ToList();
        for (var i = 0; i < hist.Count; i++)
        {
            var start = hist[i].At!.Value;
            var to = JsonRead.AsString(hist[i].Entry["to"]);
            DateTimeOffset end;
            if (i + 1 < hist.Count)
            {
                end = hist[i + 1].At!.Value;
            }
            else if (to is not null && TaskStates.Terminal.Contains(to))
            {
                continue;
            }
            else
            {
                end = Time.Now(clock);
            }

            if (!string.IsNullOrEmpty(to))
            {
                output[to] = output.GetValueOrDefault(to) + Math.Max(0.0, (end - start).TotalSeconds / 3600);
            }
        }

        return output;
    }

    /// <summary>
    /// <c>build_stats</c>: the summary of the tasks created in the last <paramref name="days"/> days (0: all time): how
    /// often and why they went to a person, the review rounds, the time by stage, the price. Questions and
    /// discussions (kinds <c>ask</c>, <c>discuss</c>) do not count: they have no review and no merge.
    /// <paramref name="reviews"/>: <c>review.json</c> by task id, already read by the caller (the panel state's cache);
    /// default: read from <paramref name="store"/>.
    /// </summary>
    public static JsonObject Build(Store store, int days = DefaultDays, IReadOnlyList<JsonObject>? tasks = null,
        TimeProvider? clock = null, Func<string, JsonNode?>? reviews = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        reviews ??= store.Review;
        DateTimeOffset? since = days != 0 ? Time.Now(clock) - TimeSpan.FromDays(days) : null;
        var picked = new List<JsonObject>();
        foreach (var t in tasks ?? store.Tasks())
        {
            var created = Time.ParseIso(JsonRead.AsString(t["created_at"]));
            var kind = JsonRead.AsString(t["kind"]);
            if (kind is not null && (TaskStates.TalkKinds.Contains(kind) || kind == "session")
                || (since is { } from && created is { } at && at < from))
            {
                continue;
            }

            picked.Add(t);
        }

        var prices = Prices.Table();
        var codes = new Dictionary<string, int>(StringComparer.Ordinal);
        var asked = 0;
        var rounds = new SortedDictionary<long, int>();
        var lead = new List<double>();
        var costs = new List<double>();
        var cycles = new Dictionary<string, List<double>>(StringComparer.Ordinal);
        var stages = new Dictionary<string, List<double>>(StringComparer.Ordinal);
        foreach (var t in picked)
        {
            var toHuman = (t["history"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(h => JsonRead.AsString(h["to"]) == "needs_human").ToList();
            asked += toHuman.Count > 0 ? 1 : 0;
            foreach (var h in toHuman)
            {
                var code = HumanCode(h);
                codes[code] = codes.GetValueOrDefault(code) + 1;
            }

            foreach (var (stage, hours) in StageHours(t, clock))
            {
                if (Stages.Contains(stage))
                {
                    Add(stages, stage, hours);
                }
            }

            if (MergeHours(t) is { } mergeHours)
            {
                Add(stages, MergeStage, mergeHours);
            }

            var state = JsonRead.AsString(t["state"]);
            if (state is null || !TaskStates.Finished.Contains(state))
            {
                continue;
            }

            var round = (reviews(JsonRead.Str(t["id"])) as JsonObject)?["round"];
            if (state == "merged" && IsInt(round) is { } n && n > 0)
            {
                rounds[n] = rounds.GetValueOrDefault(n) + 1;
            }

            var done = (t["history"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(h => JsonRead.AsString(h["to"]) is { } to && TaskStates.Finished.Contains(to))
                .Select(h => JsonRead.AsString(h["at"])).ToList();
            var finishedAt = done.Count > 0 ? done[^1] : JsonRead.AsString(t["state_at"]);
            if (Time.ParseIso(JsonRead.AsString(t["created_at"])) is { } a && Time.ParseIso(finishedAt) is { } b)
            {
                lead.Add(Math.Max(0.0, (b - a).TotalSeconds / 3600));
            }

            var cost = Prices.Priced(Usage.TaskUsage(t), prices).Total;
            if (cost != 0)
            {
                costs.Add(cost);
            }

            foreach (var (role, count) in Usage.TaskCycles(t))
            {
                Add(cycles, role, Formats.Count(count));
            }
        }

        var reviewed = rounds.Values.Sum();
        var byRound = new JsonObject();
        foreach (var (k, count) in rounds)
        {
            byRound[k.ToString(CultureInfo.InvariantCulture)] = count;
        }

        var codeRows = new JsonArray();
        foreach (var (code, count) in codes.OrderByDescending(c => c.Value).ThenBy(c => c.Key, StringComparer.Ordinal))
        {
            codeRows.Add(new JsonObject { ["code"] = code, ["label"] = HumanCodes.Codes[code], ["n"] = count });
        }

        var stageRows = new JsonArray();
        foreach (var st in Stages.Where(st => stages.TryGetValue(st, out var l) && l.Count > 0))
        {
            var list = stages[st];
            stageRows.Add(new JsonObject
            {
                ["state"] = st,
                ["label"] = StageLabelOf(st),
                ["tasks"] = list.Count,
                ["median"] = ExactNumbers.Round(Median(list) ?? 0.0, 2),
                ["total"] = R1(list.Sum()),
            });
        }

        var cycleRows = new JsonArray();
        foreach (var (role, label) in Usage.CycleRoles)
        {
            if (cycles.TryGetValue(role, out var list) && list.Count > 0)
            {
                cycleRows.Add(new JsonObject
                {
                    ["role"] = role,
                    ["label"] = label,
                    ["tasks"] = list.Count,
                    ["median"] = ExactNumbers.RoundInt(Median(list) ?? 0),
                });
            }
        }

        return new JsonObject
        {
            ["days"] = days,
            ["tasks"] = picked.Count,
            ["finished"] = picked.Count(t => JsonRead.AsString(t["state"]) is { } s && TaskStates.Finished.Contains(s)),
            ["cancelled"] = picked.Count(t => JsonRead.AsString(t["state"]) == "cancelled"),
            ["active"] = picked.Count(t => JsonRead.AsString(t["state"]) is not { } s || !TaskStates.Terminal.Contains(s)),
            ["human"] = new JsonObject { ["tasks"] = asked, ["times"] = codes.Values.Sum(), ["codes"] = codeRows },
            ["rounds"] = new JsonObject
            {
                ["by_round"] = byRound,
                ["reviewed"] = reviewed,
                ["average"] = reviewed > 0 ? R1(rounds.Sum(p => (double)p.Key * p.Value) / reviewed) : null,
            },
            ["hours"] = new JsonObject
            {
                ["median"] = R1(Median(lead)),
                ["p90"] = R1(Percentile(lead, 0.9)),
                ["tasks"] = lead.Count,
            },
            ["stages"] = stageRows,
            ["cost"] = new JsonObject
            {
                // round(sum([]), 2) is the integer 0
                ["total"] = costs.Count == 0 ? JsonValue.Create(0) : JsonValue.Create(ExactNumbers.Round(costs.Sum(), 2)),
                ["median"] = costs.Count == 0 ? null : ExactNumbers.Round(Median(costs) ?? 0.0, 2),
                ["tasks"] = costs.Count,
            },
            // the model cycles per done task, by role: where a task spends its time
            ["cycles"] = cycleRows,
        };
    }

    /// <summary><c>print_stats</c>: the text of <c>aiflow stats</c>, every line ends with <c>\n</c>.</summary>
    public static string Text(string name, JsonObject s)
    {
        var o = new StringBuilder();
        var days = Formats.Count(s["days"]);
        var span = days != 0 ? Lang.L($"за {days} дн", $"for {days} days") : Lang.L("за всё время", "for all time");
        o.Append("aiflow · ").Append(name).Append(" · ").Append(Lang.L("статистика ", "stats ")).Append(span).Append('\n');
        var total = Formats.Count(s["tasks"]);
        if (total == 0)
        {
            return o.Append(Lang.L("Задач за это время нет.", "No tasks in this period.")).Append('\n').ToString();
        }

        var (finished, cancelled, active) = (Formats.Count(s["finished"]), Formats.Count(s["cancelled"]), Formats.Count(s["active"]));
        o.Append(Lang.L(
            $"Задач: {total} — выполнено {finished}, снято {cancelled}, идут {active}",
            $"Tasks: {total} — {finished} done, {cancelled} cancelled, {active} active")).Append('\n');
        var h = (JsonObject)s["human"]!;
        var (asked, times) = (Formats.Count(h["tasks"]), Formats.Count(h["times"]));
        var share = asked * 100 / total;
        o.Append(Lang.L(
            $"Уходили к человеку: {asked} из {total} ({share}%), всего {times} раз",
            $"Needed you: {asked} of {total} ({share}%), {times} times in all")).Append('\n');
        foreach (var c in (JsonArray)h["codes"]!)
        {
            o.Append("  ").Append(Formats.Count(c!["n"]).ToString(CultureInfo.InvariantCulture).PadLeft(3)).Append("  ")
                .Append(JsonRead.Str(c["label"])).Append('\n');
        }

        var r = (JsonObject)s["rounds"]!;
        if (Formats.Count(r["reviewed"]) != 0)
        {
            var parts = string.Join(", ", ((JsonObject)r["by_round"]!).Select(p => $"{p.Key} — {JsonRead.Str(p.Value)}"));
            var average = JsonRead.Str(r["average"]);
            o.Append(Lang.L("Раундов ревью до одобрения: ", "Review rounds before approval: ")).Append(parts)
                .Append(Lang.L($" (в среднем {average})", $" (average {average})")).Append('\n');
        }

        var hours = (JsonObject)s["hours"]!;
        if (Formats.Count(hours["tasks"]) != 0)
        {
            var med = Formats.Hours(JsonRead.Float(hours["median"]));
            var p90 = Formats.Hours(JsonRead.Float(hours["p90"]));
            o.Append(Lang.L(
                $"От постановки до готовности: медиана {med}, 90% задач — до {p90}",
                $"From queued to done: median {med}, 90% of tasks within {p90}")).Append('\n');
        }

        var stageRows = (JsonArray)s["stages"]!;
        if (stageRows.Count > 0)
        {
            o.Append(Lang.L(
                "Время в стадии (медиана по задачам, которые в ней были):",
                "Time in stage (median over the tasks that were in it):")).Append('\n');
            foreach (var st in stageRows)
            {
                o.Append("  ").Append(Formats.Hours(JsonRead.Float(st!["median"])).PadLeft(8)).Append("  ").Append(JsonRead.Str(st["label"]))
                    .Append(" (").Append(JsonRead.Str(st["tasks"])).Append(")\n");
            }
        }

        var cost = (JsonObject)s["cost"]!;
        if (Formats.Count(cost["tasks"]) != 0)
        {
            var med = "$" + ExactNumbers.Fixed(Float(cost["median"]), 2);
            var sum = "$" + ExactNumbers.Fixed(Float(cost["total"]), 2);
            o.Append(Lang.L(
                $"Цена выполненной задачи по тарифам API: медиана {med}, всего {sum}",
                $"Cost of a done task at API prices: median {med}, total {sum}")).Append('\n');
        }

        if (s["cycles"] is JsonArray { Count: > 0 } cycleRows)
        {
            o.Append(Lang.L("Циклов модели на выполненную задачу (медиана): ", "Model cycles per done task (median): "))
                .Append(string.Join(", ", cycleRows.Select(c => $"{JsonRead.Str(c!["label"])} — {JsonRead.Str(c["median"])}"))).Append('\n');
        }

        return o.ToString();
    }

    private static double? R1(double? x) => x is { } v ? ExactNumbers.Round(v, 1) : null;

    private static double Float(JsonNode? node) => JsonRead.Float(node) ?? 0;

    private static void Add(Dictionary<string, List<double>> into, string key, double value)
    {
        if (!into.TryGetValue(key, out var list))
        {
            into[key] = list = [];
        }

        list.Add(value);
    }

    // isinstance(x, int): a JSON integer (not a float, not a bool)
    private static long? IsInt(JsonNode? node) =>
        node is JsonValue v && v.GetValueKind() == JsonValueKind.Number
        && long.TryParse(AiflowJson.NumberText(v), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)
            ? n
            : null;
}
