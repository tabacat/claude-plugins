using System.Text.Json.Nodes;

namespace Aiflow.Server.Modes;

/// <summary>
/// Where the projects of <c>GET /api/state</c> come from: the snapshots of the nodes (hub) or the project folders of
/// this machine (local). Several sources may be registered: the state lists their projects in registration order.
/// </summary>
public interface IProjectSource
{
    /// <summary>The project entries of the state, each a fresh object the caller may change.</summary>
    Task<IReadOnlyList<JsonObject>> ProjectsAsync(CancellationToken ct);
}
