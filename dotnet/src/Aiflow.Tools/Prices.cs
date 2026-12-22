using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Tools;

/// <summary>A model price, $ per million tokens: input, output and cache read.</summary>
public readonly record struct Price(double Input, double Output, double CacheRead);

/// <summary>
/// Anthropic API prices and the cost of a usage record (<c>PRICES</c>, <c>CACHE_WRITE_*</c>, <c>price_table</c>,
/// <c>model_price</c>, <c>usage_cost</c>, <c>priced</c> of <c>aiflow_usage.py</c>). A cache write is priced from the
/// input price: ×1.25 for 5 minutes, ×2 for an hour. It is an estimate of "what it would cost on the API": on a
/// subscription tokens are not paid for. Own prices are in <c>~/.aiflow/config.json</c>:
/// <c>"prices": {"&lt;model id prefix&gt;": {"input": …, "output": …, "cache_read": …}}</c>. A model takes the price of
/// the longest prefix of its id.
/// </summary>
public static class Prices
{
    /// <summary><c>CACHE_WRITE_5M</c>: the factor of a 5-minute cache write over the input price.</summary>
    public const double CacheWrite5M = 1.25;

    /// <summary><c>CACHE_WRITE_1H</c>: the factor of a one-hour cache write over the input price.</summary>
    public const double CacheWrite1H = 2.0;

    /// <summary><c>PRICES</c>: the built-in prices, in the Python order.</summary>
    public static IReadOnlyList<KeyValuePair<string, Price>> BuiltIn { get; } =
    [
        new("claude-fable-5-2", new(8.0, 40.0, 0.20)), new("claude-mythos-5-2", new(8.0, 40.0, 0.20)),
        new("claude-fable-5-1", new(10.0, 50.0, 1.0)), new("claude-mythos-5-1", new(10.0, 50.0, 1.0)),
        new("claude-fable-5", new(10.0, 50.0, 1.0)), new("claude-mythos-5", new(10.0, 50.0, 1.0)),
        new("claude-opus-5-5", new(4.0, 20.0, 0.20)), new("claude-opus-5", new(5.0, 25.0, 0.50)),
        new("claude-opus-4", new(5.0, 25.0, 0.50)),
        new("claude-sonnet-5-5", new(2.0, 10.0, 0.10)), new("claude-sonnet-5", new(2.0, 10.0, 0.20)),
        new("claude-sonnet-4", new(3.0, 15.0, 0.30)),
        new("claude-haiku-5-5", new(0.10, 0.50, 0.01)), new("claude-haiku-4-5", new(1.0, 5.0, 0.10)),
        // DeepSeek flash, the off-peak list rate of the official API (opencode reports a cost of 0 for it)
        new("deepseek-v4.1-flash", new(0.15, 0.60, 0.003)), new("deepseek-flash", new(0.15, 0.60, 0.003)),
    ];

    /// <summary><c>price_table</c>: the built-in prices plus own ones from <c>~/.aiflow/config.json</c>.</summary>
    public static OrderedDictionary<string, Price> Table()
    {
        var table = new OrderedDictionary<string, Price>(StringComparer.Ordinal);
        foreach (var (model, price) in BuiltIn)
        {
            table[model] = price;
        }

        var config = AiflowJson.Read(Path.Combine(AiflowPaths.Home(), "config.json")) as JsonObject;
        if (config?["prices"] is not JsonObject user)
        {
            return table;
        }

        foreach (var (model, p) in user)
        {
            // float(p["input"]): a missing key, a value that is not an object or not a number is skipped
            if (p is not JsonObject o || !o.ContainsKey("input") || Float(o["input"]) is not { } inp
                || !o.ContainsKey("output") || Float(o["output"]) is not { } output)
            {
                continue;
            }

            var read = o.ContainsKey("cache_read") ? Float(o["cache_read"]) : inp * 0.1;
            if (read is { } cacheRead)
            {
                table[model] = new Price(inp, output, cacheRead);
            }
        }

        return table;
    }

    /// <summary>The built-in context windows by model id prefix, tokens: every Claude family has 200 000.</summary>
    public static IReadOnlyList<KeyValuePair<string, long>> BuiltInWindows { get; } = [new("claude-", 200_000)];

    /// <summary>The built-in context windows plus own ones from <c>config.json</c> <c>"context_windows": {"&lt;prefix&gt;": tokens}</c>.</summary>
    public static Dictionary<string, long> Windows()
    {
        var table = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var (model, size) in BuiltInWindows)
        {
            table[model] = size;
        }

        if (AiflowJson.Read(Path.Combine(AiflowPaths.Home(), "config.json")) is JsonObject { } config
            && config["context_windows"] is JsonObject user)
        {
            foreach (var (model, v) in user)
            {
                if (JsonRead.Int(v) is { } n && n > 0)
                {
                    table[model] = n;
                }
            }
        }

        return table;
    }

    /// <summary>The context window of the longest matching prefix of the model id; null when none matches.</summary>
    public static long? ContextWindow(string? model, IReadOnlyDictionary<string, long> table)
    {
        string? best = null;
        foreach (var key in table.Keys)
        {
            if ((model ?? string.Empty).StartsWith(key, StringComparison.Ordinal) && (best is null || key.Length > best.Length))
            {
                best = key;
            }
        }

        return best is null ? null : table[best];
    }

    /// <summary>
    /// <c>model_price</c>: the price of the longest prefix of the model id; when none matches and the id has a
    /// provider prefix (<c>opencode-go/deepseek-v4.1-flash</c>), the longest prefix of the part after the last
    /// <c>/</c>; null when none matches.
    /// </summary>
    public static Price? ModelPrice(string? model, IReadOnlyDictionary<string, Price> table)
    {
        var id = model ?? string.Empty;
        if (LongestPrefix(id, table) is { } found)
        {
            return found;
        }

        var slash = id.LastIndexOf('/');
        return slash < 0 ? null : LongestPrefix(id[(slash + 1)..], table);
    }

    private static Price? LongestPrefix(string id, IReadOnlyDictionary<string, Price> table)
    {
        string? best = null;
        foreach (var key in table.Keys)
        {
            if (id.StartsWith(key, StringComparison.Ordinal) && (best is null || key.Length > best.Length))
            {
                best = key;
            }
        }

        return best is null ? null : table[best];
    }

    /// <summary>
    /// The cost of one reviewer run: a positive <c>cost</c> the tool reported is kept; a run with no tokens costs 0;
    /// otherwise the tokens are priced by the table (opencode writes 0 for a subscription model). Null: no price.
    /// </summary>
    public static double? RunCost(JsonObject run, string model, IReadOnlyDictionary<string, Price> table)
    {
        if (JsonRead.Truthy(run["cost"]) && (Float(run["cost"]) ?? 0) > 0)
        {
            return Float(run["cost"]);
        }

        return UsageCost(model, run, table);
    }

    /// <summary>
    /// <c>usage_cost</c>: the cost of one model's usage in dollars; null when the model has no price. A positive
    /// <c>reported_cost</c> is returned as is; 0 or none is priced from the tokens; no tokens cost 0.
    /// </summary>
    public static double? UsageCost(string? model, JsonObject u, IReadOnlyDictionary<string, Price> table)
    {
        if (u["reported_cost"] is { } reported && reported.GetValueKind() != JsonValueKind.Null
            && (Float(reported) ?? 0) > 0)
        {
            return Float(reported);  // the tool counted the price itself (a model opencode bills per token)
        }

        if (Usage.Int(u["input"]) + Usage.Int(u["output"]) + Usage.Int(u["cache_read"]) + Usage.Int(u["cache_write"]) == 0)
        {
            return 0;
        }

        if (ModelPrice(model, table) is not { } price)
        {
            return null;
        }

        var write = Usage.Int(u["cache_write"]);
        var hour = Math.Min(write, Usage.Int(u["cache_write_1h"]));
        var tokens = (Usage.Int(u["input"]) * price.Input) + (Usage.Int(u["output"]) * price.Output)
            + (Usage.Int(u["cache_read"]) * price.CacheRead) + ((write - hour) * price.Input * CacheWrite5M)
            + (hour * price.Input * CacheWrite1H);
        return tokens / 1_000_000;
    }

    /// <summary><c>priced</c>: the usage by model with the field <c>cost</c>, the total cost and the models without a price.</summary>
    public static (JsonObject Usage, double Total, List<string> Unknown) Priced(JsonObject usage, IReadOnlyDictionary<string, Price> table)
    {
        var output = new JsonObject();
        var total = 0.0;
        var unknown = new List<string>();
        foreach (var (model, node) in usage)
        {
            if (node is not JsonObject u)
            {
                continue;
            }

            var cost = UsageCost(model, u, table);
            var copy = (JsonObject)u.DeepClone();
            copy["cost"] = cost is { } c ? JsonValue.Create(c) : null;
            output[model] = copy;
            if (cost is null)
            {
                unknown.Add(model);
            }
            else
            {
                total += cost.Value;
            }
        }

        return (output, total, unknown);
    }

    /// <summary><c>float(x)</c> of a JSON value: numbers, bools and number strings; null when Python raises.</summary>
    internal static double? Float(JsonNode? node) => JsonRead.Float(node);
}
