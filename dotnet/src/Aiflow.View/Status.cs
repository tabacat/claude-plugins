using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.View;

/// <summary>The text of <c>aiflow status</c> (<c>print_status</c> of <c>aiflow_view.py</c>).</summary>
public static class Status
{
    /// <summary>
    /// <c>print_status</c>: the head line, the table of tasks, the coordinator, the project total and what waits for
    /// the user. Lines end with <c>\n</c>. The columns are as wide as Python counts them: by code points.
    /// </summary>
    public static string Text(JsonObject state, TimeProvider? clock = null)
    {
        var output = new StringBuilder();
        void Print(string line) => output.Append(line).Append('\n');

        var p = state["paused"] as JsonObject;
        var head = $"aiflow · {Py.Str(state["repo"])} · " + Lang.L("база ", "base ") + Py.Str(state["base"]);
        if (Py.Truthy(p))
        {
            var reasons = Py.Truthy(p!["reasons"]) ? (p["reasons"] as JsonArray ?? []).Select(Py.Str) : [Py.Str(p["reason"])];
            head += Lang.L(" · ПАУЗА", " · PAUSED") + $" ({string.Join(", ", reasons)})";
        }

        if (state["review_hold"] is JsonObject hold && hold.Count > 0)
        {
            // its own reason: a red branch or failed runners, not always "the branch is red"
            var what = Py.Truthy(hold["title"]) ? Py.Str(hold["title"]) : Lang.L("базовая ветка красная", "base branch is red");
            head += " · " + what + Lang.L(": ревью и мерж ждут", ": review and merge wait");
        }

        head += Py.Truthy(state["monitor_pid"]) ? string.Empty : Lang.L(" · монитор не запущен", " · monitor is not running");
        Print(head);
        var tasks = (state["tasks"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        if (tasks.Count == 0)
        {
            Print(Lang.L("Задач нет. Добавьте их через /aiflow:intake.", "No tasks. Add them with /aiflow:intake."));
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

        var widths = Enumerable.Range(0, rows[0].Length).Select(i => rows.Max(r => Width(r[i]))).ToArray();
        foreach (var r in rows)
        {
            Print(string.Join("  ", r.Select((c, i) => c + new string(' ', Math.Max(0, widths[i] - Width(c))))));
        }

        var co = state["coordinator"] as JsonObject ?? [];
        if (Py.Truthy(co["tokens"]))
        {
            var tokens = Formats.Tokens(Py.Int(co["tokens"]) ?? 0);
            var hit = Formats.Hit(co["usage"] as JsonObject);
            Print(Lang.L($"Координатор: {tokens} токенов", $"Coordinator: {tokens} tokens")
                + Lang.L($", кэш {hit}", $", cache hit {hit}")
                + (Py.Truthy(co["cost"]) ? $", ${Money(co["cost"])}" : string.Empty));
        }

        if (Py.Truthy(state["cost"]))
        {
            var cost = Money(state["cost"]);
            var unpriced = state["unpriced"] as JsonArray ?? [];
            Print(Lang.L($"Всего по проекту: ${cost} по ценам API", $"Project total: ${cost} at API prices")
                + (unpriced.Count > 0 ? Lang.L(" (без цены: ", " (no price: ") + string.Join(", ", unpriced.Select(Py.Str)) + ")" : string.Empty));
        }

        var waiting = tasks.Where(t => Py.Truthy(t["needs"])).ToList();
        if (waiting.Count > 0)
        {
            Print(Lang.L("\nЖдут вас:", "\nWaiting for you:"));
            foreach (var t in waiting)
            {
                Print($"  {Py.Str(t["id"])}: {Py.Str(t["needs"])}" + (Py.Truthy(t["pr_url"]) ? $" — {Py.Str(t["pr_url"])}" : string.Empty));
                if (Py.Truthy(t["action"]))
                {
                    Print(Lang.L("    что сделать: ", "    what to do: ") + Py.Str(t["action"]));
                }
            }
        }

        return output.ToString();
    }

    private static string[] Row(JsonObject t, TimeProvider? clock)
    {
        var s = t["session"] as JsonObject;
        var session = "—";
        if (Py.Truthy(s))
        {
            session = $"{Py.Str(s!["role"])} {Py.Str(s["id"])} {(Py.Truthy(s["state"]) ? Py.Str(s["state"]) : string.Empty)}".Trim();
            if (Py.Truthy(t["active_at"]))
            {
                var at = Formats.When(Py.Str(t["active_at"]), clock);
                session += Lang.L($", работа в {at}", $", active at {at}");
            }
        }

        var cycles = (t["cycles"] as JsonObject ?? []).Sum(x => Py.Int(x.Value) ?? 0);
        return
        [
            Py.Str(t["id"]),
            Py.Str(t["label"]) + (Py.Truthy(t["review_lock"]) ? " 🔒" : string.Empty)
                + (Py.Truthy(t["activity"]) && Py.AsString(t["state"]) == "in_review" ? $" · {Py.Str(t["activity"])}" : string.Empty),
            Py.Truthy(t["pr"]) ? $"#{Py.Str(t["pr"])}" : "—",
            Py.Truthy(t["rounds"]) ? $"{Py.Str(t["rounds"])}/{Py.Str(t["max_rounds"])}" : "—",
            Formats.Tokens(Py.Int(t["tokens"]) ?? 0),
            Formats.Hit(t["usage"] as JsonObject),
            cycles != 0 ? cycles.ToString(System.Globalization.CultureInfo.InvariantCulture) : "—",
            Py.Truthy(t["cost"]) ? $"${Money(t["cost"])}" : "—",
            Formats.When(Py.AsString(t["created_at"]), clock),
            Formats.When(Py.AsString(t["updated_at"]), clock),
            session,
        ];
    }

    // f"{x:.2f}"
    private static string Money(JsonNode? x) => Py.Fixed(Py.Float(x) ?? 0, 2);

    // len(): Python counts code points, not UTF-16 units
    private static int Width(string s) => s.EnumerateRunes().Count();
}
