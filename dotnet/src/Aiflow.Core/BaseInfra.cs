using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>The rerun loop of a red base branch whose build failed because of the GitHub network.</summary>
public static class BaseInfra
{
    /// <summary>Default of <c>base_infra_rerun_minutes</c>.</summary>
    public const int DefaultMinutes = 30;

    /// <summary>Lowest allowed interval.</summary>
    public const int MinMinutes = 5;

    /// <summary><c>base_infra_rerun_minutes</c>: minutes between the reruns; smaller than 5 or invalid gives 30.</summary>
    public static int Minutes(JsonObject? cfg)
    {
        var n = JsonRead.Int(JsonRead.Or(cfg?["base_infra_rerun_minutes"], DefaultMinutes)) ?? DefaultMinutes;
        return n < MinMinutes ? DefaultMinutes : (int)Math.Min(n, int.MaxValue);
    }
}
