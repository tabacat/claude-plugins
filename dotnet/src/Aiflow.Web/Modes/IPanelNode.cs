using System.Text.Json.Nodes;

namespace Aiflow.Server.Modes;

/// <summary>
/// The link of this machine to the server for the local panel (<c>panel_info</c> of <c>aiflow_node.py</c>): the
/// <c>node</c> field of <c>/api/state</c>. The service registers it; a panel without it shows no node.
/// </summary>
public interface IPanelNode
{
    /// <summary><c>{origin, status, error, text, state, name, fingerprint}</c>, or null when the node never joined.</summary>
    JsonNode? Info();
}
