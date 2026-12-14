using System.Text.Json.Nodes;

namespace Aiflow.Tools.Tests;

/// <summary><c>test_dispatcher.Cost</c>: the price of a usage record by model and cache.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class PricesTests : IDisposable
{
    private const long M = 1_000_000;
    private readonly TempEnv _env = new();

    public void Dispose() => _env.Dispose();

    [Fact]
    public void PriceDependsOnModelAndCache()
    {
        var table = Prices.Table();
        var u = Record(M, M, M, M, 0);
        // sonnet 5.5: input 2, output 10, cache read 0.10, a 5-minute write 2 × 1.25
        Assert.Equal(2 + 10 + 0.10 + 2.5, Prices.UsageCost("claude-sonnet-5-5", u, table)!.Value, 7);
        // opus 5.5: 4, 20, 0.20, write 4 × 1.25
        Assert.Equal(4 + 20 + 0.20 + 5, Prices.UsageCost("claude-opus-5-5", u, table)!.Value, 7);
        var hour = Record(M, M, M, M, M);  // the whole write is for an hour: × 2
        Assert.Equal(2 + 10 + 0.10 + 4, Prices.UsageCost("claude-sonnet-5-5", hour, table)!.Value, 7);
        var half = Record(M, M, M, M, M / 2);
        Assert.Equal(2 + 10 + 0.10 + 1.25 + 2, Prices.UsageCost("claude-sonnet-5-5", half, table)!.Value, 7);
    }

    [Fact]
    public void ModelIsMatchedByTheLongestPrefix()
    {
        var table = Prices.Table();
        Assert.Equal(4.0, Prices.ModelPrice("claude-opus-5-5", table)!.Value.Input);
        Assert.Equal(5.0, Prices.ModelPrice("claude-opus-5", table)!.Value.Input);
        Assert.Equal(2.0, Prices.ModelPrice("claude-sonnet-5-5[1m]", table)!.Value.Input);
        Assert.Equal(5.0, Prices.ModelPrice("claude-opus-4-8", table)!.Value.Input);
        Assert.Null(Prices.ModelPrice("deepseek-chat", table));
        Assert.Null(Prices.UsageCost("?", new JsonObject { ["input"] = 5 }, table));
    }

    [Fact]
    public void OwnPricesFromTheGlobalConfig()
    {
        PyJson.Write(Path.Combine(_env.AiflowHome, "config.json"), PyJson.Parse(
            """{"prices": {"deepseek": {"input": 1, "output": 2}, "claude-opus-5-5": {"input": 40, "output": 0, "cache_read": 0}, "bad": 5}}"""));
        var table = Prices.Table();
        Assert.Equal(new Price(1.0, 2.0, 0.1), table["deepseek"]);
        Assert.Equal(40, Prices.UsageCost("claude-opus-5-5", new JsonObject { ["input"] = M }, table)!.Value, 7);
        Assert.False(table.ContainsKey("bad"));
    }

    [Fact]
    public void PricedAddsTheCostAndNamesModelsWithoutAPrice()
    {
        var usage = new JsonObject
        {
            ["claude-sonnet-5-5"] = Record(M, 0, 0, 0, 0),
            ["mystery"] = Record(M, 0, 0, 0, 0),
            ["opencode/x"] = new JsonObject { ["input"] = 5, ["reported_cost"] = 0.5 },
        };
        var (priced, total, unknown) = Prices.Priced(usage, Prices.Table());
        Assert.Equal(2.5, total, 7);
        Assert.Equal(["mystery"], unknown);
        Assert.Equal("""{"input": 1000000, "output": 0, "cache_read": 0, "cache_write": 0, "cache_write_1h": 0, "cost": null}""",
            PyJson.Line(priced["mystery"]));
        Assert.Equal(0.5, (double)priced["opencode/x"]!["cost"]!);
        Assert.False(usage["mystery"]!.AsObject().ContainsKey("cost"));
    }

    private static JsonObject Record(long input, long output, long read, long write, long hour) => new()
    {
        ["input"] = input,
        ["output"] = output,
        ["cache_read"] = read,
        ["cache_write"] = write,
        ["cache_write_1h"] = hour,
    };
}
