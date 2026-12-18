using System.Text.Json.Nodes;

namespace Aiflow.Server.Panel;

/// <summary>
/// The usage limits of the AI subscriptions for the service panel: the <c>limits</c> field of <c>/api/state</c>. The
/// service registers it; the hub and the one-project panel have no <c>limits</c>.
/// </summary>
public interface IPanelLimits
{
    /// <summary><c>{warn_percent, providers: [...]}</c>, computed against the current clock.</summary>
    JsonNode? Limits();
}
