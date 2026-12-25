using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.View;

/// <summary>The text of <c>aiflow status</c>.</summary>
public static class Status
{
    /// <summary>
    /// The head line, the table of tasks, the coordinator, the project total and what waits for the user. Lines end
    /// with <c>\n</c>. The width of the columns is counted in code points. <paramref name="active"/>: the state has only
    /// the unfinished tasks; the table gets their links, so the coordinator needs no second call to name a task.
    /// </summary>
    public static string Text(JsonObject state, TimeProvider? clock = null, bool active = false)
    {
        var output = new StringBuilder();
        void Print(string line) => output.Append(line).Append('\n');

        var p = state["paused"] as JsonObject;
        var head = $"aiflow · {JsonRead.Str(state["repo"])} · " + Lang.L("база ", "base ") + JsonRead.Str(state["base"]);
        if (JsonRead.Truthy(p))
        {
            var reasons = JsonRead.Truthy(p!["reasons"]) ? (p["reasons"] as JsonArray ?? []).Select(JsonRead.Str) : [JsonRead.Str(p["reason"])];
            head += Lang.L(" · ПАУЗА", " · PAUSED") + $" ({string.Join(", ", reasons)})";
        }

        if (state["review_hold"] is JsonObject hold && hold.Count > 0)
        {
            // its own reason: a red branch or failed runners, not always "the branch is red"
            var what = JsonRead.Truthy(hold["title"]) ? JsonRead.Str(hold["title"]) : Lang.L("базовая ветка красная", "base branch is red");
            head += " · " + what + Lang.L(": ревью и мерж ждут", ": review and merge wait");
        }

        var held = (state["limit_holds"] as JsonArray ?? []).Select(p => Subscriptions.Name(JsonRead.Str(p))).ToList();
        if (held.Count > 0)
        {
            head += Lang.L(" · ждёт разрешения по лимиту: ", " · waits for your permission at the limit: ") + string.Join(", ", held);
        }

        head += JsonRead.Truthy(state["monitor_pid"]) ? string.Empty : Lang.L(" · монитор не запущен", " · monitor is not running");
        Print(head);
        var tasks = (state["tasks"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        if (tasks.Count == 0)
        {
            Print(active ? Lang.L("Незавершённых задач нет.", "No unfinished tasks.")
                : Lang.L("Задач нет. Добавьте их через /aiflow:intake.", "No tasks. Add them with /aiflow:intake."));
            return output.ToString();
        }

        var rows = new List<string[]>
        {
            new[]
            {
                Lang.L("задача", "task"), Lang.L("состояние", "state"), "PR", Lang.L("раунды", "rounds"), Lang.L("токены", "tokens"),
                Lang.L("кэш", "cache hit"), Lang.L("циклы", "cycles"), Lang.L("цена", "cost"), Lang.L("создана", "created"),
                Lang.L("обновлена", "updated"), Lang.L("сессия", "session"),
            },
        };
        foreach (var t in tasks)
        {
            rows.Add(Row(t, clock));
        }

        if (active)
        {
            rows = [.. rows.Select((r, i) => (string[])[.. r, i == 0 ? Lang.L("ссылка", "link") : JsonRead.AsString(tasks[i - 1]["open_url"]) ?? "—"])];
        }

        var widths = Enumerable.Range(0, rows[0].Length).Select(i => rows.Max(r => Width(r[i]))).ToArray();
        foreach (var r in rows)
        {
            Print(string.Join("  ", r.Select((c, i) => c + new string(' ', Math.Max(0, widths[i] - Width(c))))));
        }

        var co = state["coordinator"] as JsonObject ?? [];
        if (JsonRead.Truthy(co["tokens"]))
        {
            var tokens = Formats.Tokens(JsonRead.Int(co["tokens"]) ?? 0);
            var hit = Formats.Hit(co["usage"] as JsonObject);
            Print(Lang.L($"Координатор: {tokens} токенов", $"Coordinator: {tokens} tokens")
                + Lang.L($", кэш {hit}", $", cache hit {hit}")
                + (JsonRead.Truthy(co["cost"]) ? $", ${Money(co["cost"])}" : string.Empty));
        }

        if (JsonRead.Truthy(state["cost"]))
        {
            var cost = Money(state["cost"]);
            var unpriced = state["unpriced"] as JsonArray ?? [];
            Print(Lang.L($"Всего по проекту: ${cost} по ценам API", $"Project total: ${cost} at API prices")
                + (unpriced.Count > 0 ? Lang.L(" (без цены: ", " (no price: ") + string.Join(", ", unpriced.Select(JsonRead.Str)) + ")" : string.Empty));
        }

        var standing = tasks.Where(t => JsonRead.Truthy(t["limit_hold"])).ToList();
        if (standing.Count > 0)
        {
            Print(Lang.L("\nСтоят до кнопки «Разрешить работу» в панели:", "\nStand until the button \"Allow the work\" in the panel:"));
            foreach (var t in standing)
            {
                Print($"  {JsonRead.Str(t["id"])}: {QueueHolds.LimitHoldText(JsonRead.Str(t["limit_hold"]!["provider"]))}");
            }
        }

        var waiting = tasks.Where(t => JsonRead.Truthy(t["needs"])).ToList();
        if (waiting.Count > 0)
        {
            Print(Lang.L("\nЖдут вас:", "\nWaiting for you:"));
            foreach (var t in waiting)
            {
                Print($"  {JsonRead.Str(t["id"])}: {JsonRead.Str(t["needs"])}" + (JsonRead.Truthy(t["pr_url"]) ? $" — {JsonRead.Str(t["pr_url"])}" : string.Empty));
                if (JsonRead.Truthy(t["action"]))
                {
                    Print(Lang.L("    что сделать: ", "    what to do: ") + JsonRead.Str(t["action"]));
                }
            }
        }

        return output.ToString();
    }

    private static string[] Row(JsonObject t, TimeProvider? clock)
    {
        var s = t["session"] as JsonObject;
        var session = "—";
        if (JsonRead.Truthy(s))
        {
            session = $"{JsonRead.Str(s!["role"])} {JsonRead.Str(s["id"])} {(JsonRead.Truthy(s["state"]) ? JsonRead.Str(s["state"]) : string.Empty)}".Trim();
            if (JsonRead.Truthy(t["active_at"]))
            {
                var at = Formats.When(JsonRead.Str(t["active_at"]), clock);
                session += Lang.L($", работа в {at}", $", active at {at}");
            }
        }

        var cycles = (t["cycles"] as JsonObject ?? []).Sum(x => JsonRead.Int(x.Value) ?? 0);
        return
        [
            JsonRead.Str(t["id"]),
            JsonRead.Str(t["label"]) + (JsonRead.Truthy(t["review_lock"]) ? " 🔒" : string.Empty)
                + (JsonRead.Truthy(t["activity"]) && JsonRead.AsString(t["state"]) == "in_review" ? $" · {JsonRead.Str(t["activity"])}" : string.Empty),
            JsonRead.Truthy(t["pr"]) ? $"#{JsonRead.Str(t["pr"])}" : "—",
            JsonRead.Truthy(t["rounds"]) ? $"{JsonRead.Str(t["rounds"])}/{JsonRead.Str(t["max_rounds"])}" : "—",
            Formats.Tokens(JsonRead.Int(t["tokens"]) ?? 0),
            Formats.Hit(t["usage"] as JsonObject),
            cycles != 0 ? cycles.ToString(System.Globalization.CultureInfo.InvariantCulture) : "—",
            JsonRead.Truthy(t["cost"]) ? $"${Money(t["cost"])}" : "—",
            Formats.When(JsonRead.AsString(t["created_at"]), clock),
            Formats.When(JsonRead.AsString(t["updated_at"]), clock),
            session,
        ];
    }

    // two digits after the point
    private static string Money(JsonNode? x) => ExactNumbers.Fixed(JsonRead.Float(x) ?? 0, 2);

    // the length in code points, not UTF-16 units
    private static int Width(string s) => s.EnumerateRunes().Count();
}
