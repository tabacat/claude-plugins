using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>
/// Which turns wait for the permission of the user now: the holds of <see cref="LimitHolds"/> and what a run of OpenCode
/// without a model counts as (<see cref="Subscriptions.Of"/>), read once. Every place that starts a turn by itself asks it.
/// </summary>
public sealed class LimitGate
{
    private readonly JsonObject _holds;
    private readonly bool _goKey;

    private LimitGate(JsonObject holds, bool goKey)
    {
        _holds = holds;
        _goKey = goKey;
    }

    /// <summary>The holds and the opencode key of <paramref name="home"/> as they are now.</summary>
    public static LimitGate Read(string? home = null)
    {
        var holds = LimitHolds.Read(home);
        return new LimitGate(holds, holds.Count > 0 && GlobalSettings.KeySet(home));
    }

    /// <summary>The ids of the subscriptions that wait.</summary>
    public IReadOnlyList<string> Held => [.. _holds.Select(h => h.Key)];

    /// <summary>The subscription that a turn of this CLI on this model must wait for; null: it can start.</summary>
    public string? Of(string? tool, string? model) =>
        _holds.Count > 0 && Subscriptions.Of(tool, model, _goKey) is { } id && _holds.ContainsKey(id) ? id : null;
}
