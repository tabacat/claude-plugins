using System.Text.Json.Nodes;

namespace Aiflow.Core.Tests;

/// <summary><c>OldSettings</c> of <c>test_dispatcher.py</c>, the first two tests: advice about defaults of earlier versions.</summary>
public sealed class OldSettingsTests : IDisposable
{
    private readonly TempProject _p = new();

    public void Dispose() => _p.Dispose();

    [Fact]
    public void OldDefaultsAreNamed()
    {
        Assert.Empty(Settings.StaleSettings(Settings.DefaultConfig()));
        var advice = Settings.StaleSettings(new JsonObject
        {
            ["notify"] = "important",
            ["worker_model"] = "sonnet",
            ["protected_paths"] = new JsonArray(".github/**", "**/auth/**"),
        });
        Assert.Equal(new[] { "auth_path", "notify", "worker_model" }, advice.Keys.Order(StringComparer.Ordinal));
        Assert.Contains("0.2.47", advice["notify"], StringComparison.Ordinal);
        Assert.Contains("\"worker_model\": \"sonnet\"", advice["worker_model"], StringComparison.Ordinal);
    }

    [Fact]
    public void EachAdviceIsGivenOnceAndTheSettingsStay()
    {
        var config = Path.Combine(_p.Store.Runs, "config.json");
        AiflowJson.Write(config, new JsonObject { ["notify"] = "important" });
        Assert.Equal(new[] { "notify" }, _p.Store.NewAdvice().Keys);
        Assert.Empty(_p.Store.NewAdvice());

        AiflowJson.Write(config, new JsonObject { ["notify"] = "important", ["worker_model"] = "opus" });
        Assert.Equal(new[] { "worker_model" }, _p.Store.NewAdvice().Keys);
        Assert.Equal(new[] { "notify", "worker_model" }, _p.Store.Advice().Keys.Order(StringComparer.Ordinal));
        Assert.Equal("important", (string)_p.Store.Config()["notify"]!);
    }
}
