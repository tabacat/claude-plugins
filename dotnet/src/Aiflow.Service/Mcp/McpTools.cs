using System.Globalization;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Service.Mcp;

/// <summary>
/// The two read-only tools of the MCP server: <c>aiflow_tasks</c> and <c>aiflow_usage</c>. Each gives the text for the
/// model and the data for the board drawn in the chat.
/// </summary>
public sealed class McpTools(IMcpProjects projects, TimeProvider? clock)
{
    private static readonly string[] TaskKeys =
    [
        "id", "title", "state", "label", "kind", "stage", "complexity", "pr", "pr_state", "pr_url", "needs", "action",
        "activity", "tokens", "cost", "created_at", "updated_at",
    ];

    private static readonly string[] Families = ["opus", "sonnet", "haiku", "fable"];
    private static readonly string[] TokenKinds = ["input", "output", "cache_read", "cache_write"];

    /// <summary>The projects by the exact name (any case) or the key, else by a part of the name; empty: all.</summary>
    public static List<JsonObject> Pick(List<JsonObject> all, JsonNode? want)
    {
        var w = (JsonRead.Truthy(want) ? JsonRead.Str(want) : string.Empty).Trim().ToLowerInvariant();
        if (w.Length == 0)
        {
            return all;
        }

        var exact = all.Where(p => JsonRead.Str(p["name"] ?? string.Empty).ToLowerInvariant() == w || JsonRead.Str(p["key"]) == w).ToList();
        return exact.Count > 0 ? exact : [.. all.Where(p => JsonRead.Str(p["name"] ?? string.Empty).ToLowerInvariant().Contains(w, StringComparison.Ordinal))];
    }

    /// <summary>
    /// The family of a model: <c>Opus</c>, <c>Sonnet</c>, <c>Haiku</c>, <c>Fable</c>; a model with a <c>/</c> is the
    /// reviewer's.
    /// </summary>
    public static string ModelFamily(string model)
    {
        var m = model.ToLowerInvariant();
        foreach (var name in Families)
        {
            if (m.Contains(name, StringComparison.Ordinal))
            {
                return char.ToUpperInvariant(name[0]) + name[1..];
            }
        }

        return model.Contains('/', StringComparison.Ordinal) ? Reviewer() : Other();
    }

    /// <summary>The data and the text of <c>aiflow_tasks</c>.</summary>
    public (JsonObject Data, string Text) Tasks(JsonObject args)
    {
        var scope = JsonRead.AsString(args["scope"]) == "all" ? "all" : "active";
        var found = Pick(projects.Load(), args["project"]);
        var board = new JsonArray();
        var lines = new List<string>();
        foreach (var p in found)
        {
            var tasks = Objects(p["tasks"]);
            var shown = tasks
                .Where(t => scope == "all" || !IsActiveDone(t) || Time.AgeMinutes(JsonRead.AsString(JsonRead.Or(t["updated_at"], t["state_at"])), clock) < 24 * 60)
                .OrderBy(IsActiveDone)
                .ThenBy(t => -Stamp(t["updated_at"]))
                .Take(McpServer.MaxTasks)
                .ToList();
            var waiting = shown.Count(t => JsonRead.Truthy(t["needs"]));
            board.Add(new JsonObject
            {
                ["name"] = p["name"]?.DeepClone(),
                ["key"] = p["key"]?.DeepClone(),
                ["paused"] = JsonRead.Truthy(p["paused"]),
                ["error"] = p["error"]?.DeepClone(),
                ["total"] = tasks.Count,
                ["hidden"] = tasks.Count - shown.Count,
                ["tasks"] = new JsonArray([.. shown.Select(Row)]),
            });
            var active = shown.Where(t => !IsActiveDone(t)).ToList();
            lines.Add($"{JsonRead.Str(p["name"])}: {active.Count} in work, {waiting} wait for the user, {tasks.Count} tasks in total"
                + (JsonRead.Truthy(p["paused"]) ? " (queue paused)" : string.Empty));
            lines.AddRange(active.Select(t => $"  - {JsonRead.Str(t["id"])} [{JsonRead.Str(JsonRead.Or(t["label"], t["state"]))}]"
                + (JsonRead.Truthy(t["pr"]) ? $" PR #{JsonRead.Str(t["pr"])}" : string.Empty)
                + (JsonRead.Truthy(t["needs"]) ? $" — waits: {JsonRead.Str(t["needs"])}" : string.Empty)));
        }

        if (found.Count == 0)
        {
            lines.Add(JsonRead.Truthy(args["project"]) ? "No such project in aiflow." : "aiflow has no projects yet.");
        }

        var data = new JsonObject
        {
            ["view"] = "tasks",
            ["scope"] = scope,
            ["lang"] = Lang.Current,
            ["generated"] = Time.Iso(clock),
            ["projects"] = board,
        };
        return (data, string.Join("\n", lines));
    }

    /// <summary>The data and the text of <c>aiflow_usage</c>.</summary>
    public (JsonObject Data, string Text) Usage(JsonObject args)
    {
        var days = (int)Math.Max(1, Math.Min(90, JsonRead.Int(JsonRead.Or(args["days"], 14)) ?? 14));
        var found = Pick(projects.Load(), args["project"]);
        var byDay = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        var byModel = new OrderedDictionary<string, ModelSum>(StringComparer.Ordinal);
        var byProject = new JsonArray();
        var top = new List<(double Cost, JsonObject Row)>();
        var limit = days * 24 * 60;

        void Add(string day, JsonNode? usage, ref double cost, ref long coordinatorTokens, bool coordinator)
        {
            foreach (var (model, node) in usage as JsonObject ?? [])
            {
                var u = node as JsonObject ?? throw new InvalidOperationException($"usage of {model} is not an object");
                var fam = ModelFamily(model);
                var c = Float(u["cost"]);
                var tokens = TokenKinds.Sum(k => Int(u[k]));
                if (!byDay.TryGetValue(day, out var perDay))
                {
                    byDay[day] = perDay = new Dictionary<string, double>(StringComparer.Ordinal);
                }

                perDay[fam] = perDay.GetValueOrDefault(fam) + c;
                if (!byModel.TryGetValue(fam, out var m))
                {
                    byModel[fam] = m = new ModelSum();
                }

                m.Cost += c;
                m.Tokens += tokens;
                m.Output += Int(u["output"]);
                m.CacheRead += Int(u["cache_read"]);
                if (coordinator)
                {
                    cost += c;
                    coordinatorTokens += Int(u["input"]) + Int(u["output"]) + Int(u["cache_write"]);
                }
            }
        }

        foreach (var p in found)
        {
            double pCost = 0;
            long pTokens = 0;
            foreach (var t in Objects(p["tasks"]))
            {
                // the day of the spending is the day the task last changed: the queue keeps no hourly spending
                var day = Day(JsonRead.Or(t["updated_at"], t["created_at"]));
                if (day.Length == 0 || Time.AgeMinutes(day + "T00:00:00+00:00", clock) > limit)
                {
                    continue;
                }

                double unused = 0;
                long unusedTokens = 0;
                Add(day, t["usage"], ref unused, ref unusedTokens, coordinator: false);
                pCost += Float(t["cost"]);
                pTokens += Int(t["tokens"]);
                top.Add((ExactNumbers.Round(Float(t["cost"]), 2), new JsonObject
                {
                    ["id"] = t["id"]?.DeepClone(),
                    ["title"] = t["title"]?.DeepClone(),
                    ["project"] = p["name"]?.DeepClone(),
                    ["pr_url"] = t["pr_url"]?.DeepClone(),
                    ["cost"] = ExactNumbers.Round(Float(t["cost"]), 2),
                    ["tokens"] = Int(t["tokens"]),
                }));
            }

            double coCost = 0;
            long coTokens = 0;
            foreach (var chat in Objects((p["coordinator"] as JsonObject)?["chats"]))
            {
                // the chats of the coordinator: the day is when the chat last worked
                var day = Day(chat["at"]);
                if (day.Length == 0 || Time.AgeMinutes(day + "T00:00:00+00:00", clock) > limit)
                {
                    continue;
                }

                Add(day, chat["usage"], ref coCost, ref coTokens, coordinator: true);
            }

            if (coCost != 0 || coTokens != 0)
            {
                top.Add((ExactNumbers.Round(coCost, 2), new JsonObject
                {
                    ["id"] = Lang.L("координатор", "coordinator"),
                    ["title"] = Lang.L("Чат «Дать задачу»", "“Give a task” chat"),
                    ["project"] = p["name"]?.DeepClone(),
                    ["pr_url"] = null,
                    ["cost"] = ExactNumbers.Round(coCost, 2),
                    ["tokens"] = coTokens,
                }));
            }

            byProject.Add(new JsonObject
            {
                ["name"] = p["name"]?.DeepClone(),
                ["cost"] = ExactNumbers.Round(pCost + coCost, 2),
                ["tokens"] = pTokens + coTokens,
            });
        }

        var sortedTop = top.OrderByDescending(x => x.Cost).Select(x => x.Row).ToList();
        var order = new[] { "Opus", "Sonnet", "Haiku", "Fable", Reviewer(), Other() }.Where(byModel.ContainsKey).ToList();
        double sum = 0;
        foreach (var m in byModel.Values)
        {
            sum += m.Cost;
        }

        var total = ExactNumbers.Round(sum, 2);
        var lines = new List<string> { $"aiflow usage for the last {days} days: ${ExactNumbers.Fixed(total, 2)} in total." };
        lines.AddRange(order.Select(f => $"  - {f}: ${ExactNumbers.Fixed(byModel[f].Cost, 2)}, {byModel[f].Tokens.ToString("N0", CultureInfo.InvariantCulture)} tokens"));
        if (sortedTop.Count > 0)
        {
            lines.Add($"  most expensive task: {JsonRead.Str(sortedTop[0]["id"])} (${ExactNumbers.Fixed(Float(sortedTop[0]["cost"]), 2)})");
        }

        var byDayRows = new JsonArray();
        foreach (var d in TextTools.Sorted(byDay.Keys))
        {
            var row = new JsonObject { ["day"] = d };
            foreach (var f in order)
            {
                row[f] = ExactNumbers.Round(byDay[d].GetValueOrDefault(f), 2);
            }

            byDayRows.Add(row);
        }

        var data = new JsonObject
        {
            ["view"] = "usage",
            ["days"] = days,
            ["lang"] = Lang.Current,
            ["generated"] = Time.Iso(clock),
            ["total"] = total,
            ["models"] = new JsonArray([.. order.Select(f => (JsonNode)f)]),
            ["by_day"] = byDayRows,
            ["by_model"] = new JsonArray([.. order.Select(f => (JsonNode)new JsonObject
            {
                ["model"] = f,
                ["cost"] = ExactNumbers.Round(byModel[f].Cost, 2),
                ["tokens"] = byModel[f].Tokens,
                ["output"] = byModel[f].Output,
                ["cache_read"] = byModel[f].CacheRead,
            })]),
            ["by_project"] = byProject,
            ["top"] = new JsonArray([.. sortedTop.Take(8)]),
        };
        return (data, string.Join("\n", lines));
    }

    private static string Reviewer() => Lang.L("Ревьюер", "Reviewer");

    private static string Other() => Lang.L("Другое", "Other");

    private static bool IsActiveDone(JsonObject t) => McpServer.ActiveDone.Contains(JsonRead.AsString(t["state"]) ?? string.Empty);

    private static List<JsonObject> Objects(JsonNode? node) => node is JsonArray a ? [.. a.OfType<JsonObject>()] : [];

    // the time as seconds, 0 when it is not a time
    private static double Stamp(JsonNode? node) =>
        Time.ParseIso(JsonRead.AsString(node)) is { } when ? (when - DateTimeOffset.UnixEpoch).TotalSeconds : 0;

    // the date of an ISO time: its first 10 characters; empty without a time
    private static string Day(JsonNode? node)
    {
        var s = JsonRead.Truthy(node) ? JsonRead.Str(node) : string.Empty;
        return s.Length > 10 ? s[..10] : s;
    }

    // an absent or empty value is 0; a value that is not a number is an error of the tool
    private static double Float(JsonNode? node) =>
        JsonRead.Float(JsonRead.Or(node, 0)) ?? throw new InvalidOperationException($"not a number: {JsonRead.Str(node)}");

    private static long Int(JsonNode? node) =>
        JsonRead.Int(JsonRead.Or(node, 0)) ?? throw new InvalidOperationException($"not a number: {JsonRead.Str(node)}");

    // a task of the board: only the fields of TaskKeys, null for a missing one
    private static JsonObject Row(JsonObject t)
    {
        var row = new JsonObject();
        foreach (var k in TaskKeys)
        {
            row[k] = t[k]?.DeepClone();
        }

        return row;
    }

    private sealed class ModelSum
    {
        public double Cost { get; set; }

        public long Tokens { get; set; }

        public long Output { get; set; }

        public long CacheRead { get; set; }
    }
}
