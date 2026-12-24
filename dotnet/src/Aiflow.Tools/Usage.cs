using System.Globalization;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Tools;

/// <summary>
/// What one model used: <c>Tokens</c> is input + output + cache write, <c>AllTokens</c> also has the cache reads;
/// <c>Cost</c> is null without a price.
/// </summary>
public sealed record ModelTotal(long Output, long Tokens, long AllTokens, double? Cost);

/// <summary>
/// Token usage of tasks, of the opencode reviewer and of the coordinator chats. A usage record is a
/// <see cref="JsonObject"/> with the keys in a fixed order.
/// </summary>
public static class Usage
{
    /// <summary>
    /// The token keys of a usage record. <c>cache_write</c> is the whole cache write; <c>cache_write_1h</c> is its part
    /// with a one-hour lifetime (it costs more).
    /// </summary>
    public static IReadOnlyList<string> TokenKinds { get; } = ["input", "output", "cache_read", "cache_write", "cache_write_1h"];

    /// <summary>The roles that work on a task.</summary>
    private static readonly string[] TaskRoles = ["planner", "designer", "worker", "reviewer"];

    /// <summary>The roles that model cycles are counted by, with their names.</summary>
    public static LDict<string> CycleRoles { get; } = MakeCycleRoles();

    /// <summary>A record of zero tokens of every kind.</summary>
    public static JsonObject Zero()
    {
        var o = new JsonObject();
        foreach (var k in TokenKinds)
        {
            o[k] = 0L;
        }

        return o;
    }

    /// <summary>
    /// Adds the usage of <paramref name="models"/> (model → record) into <paramref name="into"/>. A record without the
    /// key <c>cache_write_1h</c> (an earlier version) counts its whole cache write as one-hour.
    /// </summary>
    public static JsonObject Add(JsonObject into, JsonObject models)
    {
        foreach (var (model, node) in models)
        {
            if (node is JsonObject u)
            {
                AddOne(into, model, u);
            }
        }

        return into;
    }

    /// <summary>The share of input tokens read from the cache, in percent; null without input.</summary>
    public static double? CacheHitRate(JsonObject u)
    {
        var read = Int(u["cache_read"]);
        var total = Int(u["input"]) + read + Int(u["cache_write"]);
        return total > 0 ? (double)read / total * 100 : null;
    }

    /// <summary>
    /// The runs of the reviewer of a task (<c>&lt;id&gt;/reviewer.json</c>). An entry: <c>session</c> (the CLI's own
    /// id of the conversation), <c>hosted_sid</c> (the holder session of the run; absent in a run of the old
    /// <c>opencode run</c>), <c>round</c>, <c>attempt</c>, <c>at</c>, <c>pr</c>, <c>model</c>, <c>dir</c>, the usage
    /// and the marks <c>kind</c>, <c>repair</c>, <c>resumed</c>.
    /// </summary>
    public static List<JsonObject> ReviewerRuns(Store store, string tid)
    {
        var data = AiflowJson.Read(Path.Combine(store.Runs, tid, "reviewer.json")) as JsonObject;
        return data?["runs"] is JsonArray runs ? runs.OfType<JsonObject>().ToList() : [];
    }

    /// <summary>
    /// The usage of the opencode reviewer of a task, in the shape of a Claude session's usage.
    /// With <paramref name="step"/> ("run time → board step") the answer has <c>steps</c>, the reviewer's cycles by step.
    /// </summary>
    public static JsonObject? ReviewerUsage(Store store, string tid, Func<string?, string?>? step = null,
        IReadOnlyDictionary<string, Price>? prices = null)
    {
        prices ??= Prices.Table();
        var models = new JsonObject();
        var steps = new JsonObject();
        foreach (var run in ReviewerRuns(store, tid))
        {
            var key = step?.Invoke(JsonRead.AsString(run["at"]));
            if (key is not null && JsonRead.Truthy(run["steps"]))
            {
                var s = steps[key] as JsonObject ?? NewStep(steps, key);
                s["cycles"] = Int(s["cycles"]) + Int(run["steps"]);
            }

            var name = JsonRead.Truthy(run["model"]) ? JsonRead.Str(run["model"]) : "opencode";
            if (models[name] is not JsonObject m)
            {
                m = Zero();
                models[name] = m;
            }

            foreach (var k in (string[])["input", "output", "cache_read", "cache_write"])
            {
                m[k] = Int(m[k]) + Int(run[k]);
            }

            // the run's own price, or its tokens by the table; a run without a price adds nothing
            if (Prices.RunCost(run, name, prices) is { } runCost)
            {
                m["reported_cost"] = (Prices.Float(m["reported_cost"]) ?? 0) + runCost;
            }

            m["cycles"] = Int(m["cycles"]) + Int(run["steps"]);  // an opencode step is the same model cycle
        }

        if (models.Count == 0)
        {
            return null;
        }

        var result = new JsonObject
        {
            ["role"] = "reviewer",
            ["model"] = MaxBy(models, "output"),
            ["models"] = models,
            ["cycles"] = models.Sum(p => Int((p.Value as JsonObject)?["cycles"])),
        };
        if (step is not null)
        {
            result["steps"] = steps;
        }

        return result;
    }

    /// <summary>The usage of a task by model; old records without models belong to the session's model.</summary>
    public static JsonObject TaskUsage(JsonObject t)
    {
        var output = new JsonObject();
        foreach (var u in Records(t))
        {
            AddRecord(output, u);
        }

        return output;
    }

    /// <summary>The coordinator chats aiflow started: Claude session id → record with usage.</summary>
    public static JsonObject CoordinatorSessions(Store store)
    {
        var data = AiflowJson.Read(CoordinatorPath(store)) as JsonObject;
        if (data?["sessions"] is not JsonObject sessions)
        {
            return [];
        }

        data.Remove("sessions");
        return sessions;
    }

    /// <summary>Remembers a coordinator chat; its usage counts with the project's tasks.</summary>
    public static void TrackCoordinator(Store store, string? sessionId, string? sid = null, TimeProvider? clock = null)
    {
        if (string.IsNullOrEmpty(sessionId))
        {
            return;
        }

        var sessions = CoordinatorSessions(store);
        if (!sessions.ContainsKey(sessionId))
        {
            sessions[sessionId] = new JsonObject { ["sid"] = sid, ["started_at"] = Time.Iso(clock) };
            AiflowJson.Write(CoordinatorPath(store), new JsonObject { ["sessions"] = sessions });
        }
    }

    /// <summary>
    /// Updates the usage of the coordinator chats from their transcripts. A chat silent for more than an hour is not
    /// read again.
    /// </summary>
    public static void CollectCoordinatorUsage(Store store, TimeProvider? clock = null)
    {
        var sessions = CoordinatorSessions(store);
        var changed = false;
        foreach (var (sessionId, node) in sessions)
        {
            if (node is not JsonObject e)
            {
                continue;
            }

            var age = Transcripts.AgeMinutes(sessionId, clock);
            if (age is null || (JsonRead.Truthy(e["usage"]) && age > 60))
            {
                continue;
            }

            var u = Transcripts.Usage(sessionId);
            if (u is not null && !JsonNode.DeepEquals(u, e["usage"]))
            {
                e["usage"] = u;
                e["at"] = Time.Iso(clock);
                changed = true;
            }
        }

        if (changed)
        {
            AiflowJson.Write(CoordinatorPath(store), new JsonObject { ["sessions"] = sessions });
        }
    }

    /// <summary>
    /// The coordinator's usage for the panel: in total by model and by chat (the day is when the chat last worked).
    /// </summary>
    public static JsonObject CoordinatorState(Store store, IReadOnlyDictionary<string, Price> prices)
    {
        var total = new JsonObject();
        var chats = new JsonArray();
        foreach (var (_, node) in CoordinatorSessions(store))
        {
            var e = node as JsonObject;
            var models = (JsonRead.Or(e?["usage"], null) as JsonObject)?["models"] as JsonObject;
            if (e is null || models is null || models.Count == 0)
            {
                continue;
            }

            Add(total, models);
            var (usage, cost, _) = Prices.Priced(models, prices);
            chats.Add(new JsonObject
            {
                ["at"] = JsonRead.Or(e["at"], e["started_at"])?.DeepClone(),
                ["usage"] = usage,
                ["cost"] = Round(cost, 4),
            });
        }

        var (totalUsage, totalCost, _) = Prices.Priced(total, prices);
        return new JsonObject
        {
            ["usage"] = totalUsage,
            ["cost"] = Round(totalCost, 4),
            ["raw"] = total,
            ["chats"] = chats,
            ["tokens"] = Tokens(total),
        };
    }

    /// <summary>The result of a task finished without a PR: the report line it went to done with.</summary>
    public static string? DoneNote(JsonObject t)
    {
        var history = (t["history"] as JsonArray ?? []).OfType<JsonObject>().Reverse();
        var note = history.FirstOrDefault(h => JsonRead.AsString(h["to"]) == "done" && JsonRead.Truthy(h["note"]))?["note"];
        return note is null ? null : JsonRead.Str(note);
    }

    /// <summary>
    /// The model cycles of a task by role (keys of <see cref="CycleRoles"/>): how often the context went to the
    /// server. Empty when the usage was written by a version that did not count cycles.
    /// </summary>
    public static JsonObject TaskCycles(JsonObject t)
    {
        var counts = new Dictionary<string, long>();
        foreach (var u in Records(t))
        {
            var role = Role(u);
            foreach (var (key, n) in (ReadOnlySpan<(string, JsonNode?)>)[(role, u["cycles"]), ("subagents", u["sub_cycles"])])
            {
                if (JsonRead.Truthy(n))
                {
                    counts[key] = counts.GetValueOrDefault(key) + Int(n);
                }
            }
        }

        return InRoleOrder(counts);
    }

    /// <summary>
    /// The board steps the task stood on: the minutes there (of them waiting for a person) and the model cycles there,
    /// by role. A task whose usage an older version wrote has only the time.
    /// </summary>
    public static List<JsonObject> TaskSteps(JsonObject t, TimeProvider? clock = null)
    {
        var steps = new SortedDictionary<int, (double Minutes, double Human, Dictionary<string, long> Cycles)>();

        (double Minutes, double Human, Dictionary<string, long> Cycles) At(int i)
        {
            if (!steps.TryGetValue(i, out var s))
            {
                steps[i] = s = (0.0, 0.0, []);
            }

            return s;
        }

        foreach (var span in TaskStates.StepSpans(t, clock))
        {
            var minutes = Math.Max(0.0, (span.End - span.Start).TotalSeconds / 60);
            var s = At(span.Station);
            steps[span.Station] = (s.Minutes + minutes, span.Human ? s.Human + minutes : s.Human, s.Cycles);
        }

        foreach (var u in Records(t))
        {
            var role = Role(u);
            if (JsonRead.Or(u["steps"], null) is not JsonObject byStep)
            {
                continue;
            }

            foreach (var (key, node) in byStep)
            {
                if (!int.TryParse(key.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var i)
                    || node is not JsonObject n)
                {
                    continue;
                }

                var cycles = At(i).Cycles;
                foreach (var (name, count) in (ReadOnlySpan<(string, JsonNode?)>)[(role, n["cycles"]), ("subagents", n["sub"])])
                {
                    if (JsonRead.Truthy(count))
                    {
                        cycles[name] = cycles.GetValueOrDefault(name) + Int(count);
                    }
                }
            }
        }

        return steps.Select(p => new JsonObject
        {
            ["step"] = p.Key,
            ["minutes"] = Round(p.Value.Minutes, 1),
            ["human_minutes"] = Round(p.Value.Human, 1),
            ["cycles"] = InRoleOrder(p.Value.Cycles),
        }).ToList();
    }

    /// <summary>Input + output + cache write of the whole task.</summary>
    public static long TaskTokens(JsonObject t) => Tokens(TaskUsage(t));

    /// <summary>
    /// The task's tokens (input + output + cache write) by the roles planner, designer, worker and reviewer; the sum equals
    /// <see cref="TaskTokens"/>. Another role (a session) counts as the worker.
    /// </summary>
    public static JsonObject TaskTokensByRole(JsonObject t)
    {
        var byModel = TaskByModel(t);
        var output = new JsonObject();
        foreach (var role in TaskRoles)
        {
            output[role] = byModel.TryGetValue(role, out var models) ? models.Values.Sum(u => u.Tokens) : 0L;
        }

        return output;
    }

    /// <summary>
    /// A model name as the statistics group it: without a suffix in brackets (<c>[1m]</c>), "?" without a name. A provider
    /// prefix stays.
    /// </summary>
    public static string ModelName(string? model)
    {
        var name = model ?? string.Empty;
        var open = name.EndsWith(']') ? name.LastIndexOf('[') : -1;
        name = open < 0 ? name : name[..open];
        return name.Length > 0 ? name : "?";
    }

    /// <summary>
    /// The usage of a task by role (planner, designer, worker, reviewer; another one counts as the worker) and model
    /// (<see cref="ModelName"/>). The output counts only for the model that led a session: the record's <c>model</c>, or
    /// the one with the most output; the tokens and the cost count for every model. The cost is null without
    /// <paramref name="prices"/> or a price.
    /// </summary>
    public static Dictionary<string, OrderedDictionary<string, ModelTotal>> TaskByModel(JsonObject t,
        IReadOnlyDictionary<string, Price>? prices = null)
    {
        var roles = new Dictionary<string, OrderedDictionary<string, ModelTotal>>(StringComparer.Ordinal);
        foreach (var u in Records(t))
        {
            var role = JsonRead.AsString(u["role"]) is { } r && TaskRoles.Contains(r) ? r : "worker";
            if (!roles.TryGetValue(role, out var models))
            {
                roles[role] = models = new OrderedDictionary<string, ModelTotal>(StringComparer.Ordinal);
            }

            var raw = new JsonObject();
            AddRecord(raw, u);
            var names = new JsonObject();  // the output by normalized name, to find the leading model
            foreach (var (model, node) in raw)
            {
                var name = ModelName(model);
                names[name] = new JsonObject { ["output"] = Int((names[name] as JsonObject)?["output"]) + Int(node?["output"]) };
            }

            var lead = JsonRead.Truthy(u["model"]) ? ModelName(JsonRead.Str(u["model"])) : null;
            if (lead is null || !names.ContainsKey(lead))
            {
                lead = MaxBy(names, "output");
            }

            foreach (var (model, node) in raw)
            {
                if (node is not JsonObject m)
                {
                    continue;
                }

                var name = ModelName(model);
                var tokens = Int(m["input"]) + Int(m["output"]) + Int(m["cache_write"]);
                var one = new ModelTotal(name == lead ? Int(m["output"]) : 0, tokens, tokens + Int(m["cache_read"]),
                    prices is null ? null : Prices.UsageCost(model, m, prices));
                if (one.AllTokens == 0 && (one.Cost ?? 0) == 0)
                {
                    continue;
                }

                models[name] = models.TryGetValue(name, out var had)
                    ? new ModelTotal(had.Output + one.Output, had.Tokens + one.Tokens, had.AllTokens + one.AllTokens, had.Cost + one.Cost)
                    : one;
            }

            if (models.Count == 0)
            {
                roles.Remove(role);
            }
        }

        return roles;
    }

    /// <summary>A JSON value as an integer (<see cref="JsonRead.Int"/>); 0 when there is none.</summary>
    internal static long Int(JsonNode? node) => JsonRead.Truthy(node) ? JsonRead.Int(node) ?? 0 : 0;

    /// <summary>The first model with the most of the field; empty without models.</summary>
    internal static string MaxBy(JsonObject models, string field)
    {
        string? best = null;
        var most = long.MinValue;
        foreach (var (model, node) in models)
        {
            var n = Int((node as JsonObject)?[field]);
            if (best is null || n > most)
            {
                (best, most) = (model, n);
            }
        }

        return best ?? string.Empty;
    }

    /// <summary>Adds one model's record.</summary>
    internal static void AddOne(JsonObject into, string model, JsonObject u)
    {
        if (into[model] is not JsonObject m)
        {
            m = Zero();
            into[model] = m;
        }

        foreach (var k in TokenKinds)
        {
            m[k] = Int(m[k]) + Int(u[k]);
        }

        if (u["reported_cost"] is { } reported && reported.GetValueKind() != System.Text.Json.JsonValueKind.Null)
        {
            m["reported_cost"] = (Prices.Float(m["reported_cost"]) ?? 0) + (Prices.Float(reported) ?? 0);
        }

        if (!u.ContainsKey("cache_write_1h"))
        {
            // an old record without the split by lifetime: Claude Code writes the cache for an hour, priced so
            m["cache_write_1h"] = Int(m["cache_write_1h"]) + Int(u["cache_write"]);
        }

        if (JsonRead.Truthy(u["cycles"]))
        {
            m["cycles"] = Int(m["cycles"]) + Int(u["cycles"]);
        }
    }

    private static double Round(double x, int digits) => ExactNumbers.Round(x, digits);

    private static string CoordinatorPath(Store store) => Path.Combine(store.Runs, "coordinator.json");

    private static JsonObject NewStep(JsonObject steps, string key)
    {
        var s = new JsonObject { ["cycles"] = 0L, ["sub"] = 0L };
        steps[key] = s;
        return s;
    }

    // the usage records of the task, one per session
    private static IEnumerable<JsonObject> Records(JsonObject t) =>
        (t["usage"] as JsonObject ?? []).Select(p => p.Value).OfType<JsonObject>();

    // adds a record by its models; one without models goes whole to its model, "?" when it names none
    private static void AddRecord(JsonObject into, JsonObject u)
    {
        if (JsonRead.Or(u["models"], null) is JsonObject models)
        {
            Add(into, models);
        }
        else if (!JsonRead.Truthy(u["models"]))
        {
            AddOne(into, JsonRead.Truthy(u["model"]) ? JsonRead.Str(u["model"]) : "?", u);
        }
    }

    private static string Role(JsonObject u) =>
        JsonRead.AsString(u["role"]) is { } role && CycleRoles.ContainsKey(role) ? role : "worker";

    private static JsonObject InRoleOrder(Dictionary<string, long> counts)
    {
        var output = new JsonObject();
        foreach (var key in CycleRoles.Keys)
        {
            if (counts.TryGetValue(key, out var n))
            {
                output[key] = n;
            }
        }

        return output;
    }

    private static long Tokens(JsonObject usage) =>
        usage.Select(p => p.Value as JsonObject).OfType<JsonObject>()
            .Sum(u => Int(u["input"]) + Int(u["output"]) + Int(u["cache_write"]));

    private static LDict<string> MakeCycleRoles()
    {
        var roles = new LDict<string>();
        roles.Add("planner", "планировщик", "planner");
        roles.Add("designer", "дизайнер", "designer");
        roles.Add("worker", "исполнитель", "worker");
        roles.Add("reviewer", "ревьюер", "reviewer");
        roles.Add("subagents", "сабагенты", "subagents");
        return roles;
    }
}
