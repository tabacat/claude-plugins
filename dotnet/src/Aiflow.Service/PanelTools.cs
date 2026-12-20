using System.Text.Json.Nodes;
using Aiflow.Server.Modes;
using Aiflow.Service.Mcp;

namespace Aiflow.Service;

/// <summary>
/// The service side of the local panel (<see cref="IPanelTools"/>): the MCP server of this machine for the
/// chat-interface preview. The MCP server reads the projects through the panel of the
/// running service, as the MCP server of the Claude app does.
/// </summary>
public sealed class PanelTools(TimeProvider clock) : IPanelTools
{
    private readonly Lazy<McpServer> _mcp = new(() => new McpServer(new McpProjects(new ServiceClient(clock: clock), clock: clock), clock));

    public string AppPage => McpServer.AppPage();

    public JsonObject CallTool(string name, JsonObject args) => _mcp.Value.CallTool(name, args);

}
