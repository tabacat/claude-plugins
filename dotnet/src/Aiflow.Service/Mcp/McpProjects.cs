using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.View;

namespace Aiflow.Service.Mcp;

/// <summary>Where the MCP server takes the states of the projects from (<c>load_projects</c> of <c>aiflow_mcp.py</c>).</summary>
public interface IMcpProjects
{
    /// <summary>The state of each project (the shape of a project in <c>/api/state</c>).</summary>
    List<JsonObject> Load();
}

/// <summary>
/// The running service first (it also knows the live sessions): <c>GET /api/state</c> of its panel. Without a service,
/// or when it does not answer, each registered project is read from its <c>.aiflow/</c> folder.
/// </summary>
/// <param name="service">The registry of projects and the panel address.</param>
/// <param name="links">The panel links of the state of a project; null: those of this machine.</param>
/// <param name="clock">The clock of the state.</param>
/// <param name="handler">The HTTP handler of the request to the panel; null: the system one.</param>
public sealed class McpProjects(ServiceClient service, IPanelLinks? links = null, TimeProvider? clock = null,
    HttpMessageHandler? handler = null) : IMcpProjects
{
    /// <summary>The wait for the panel to answer.</summary>
    public static readonly TimeSpan PanelTimeout = TimeSpan.FromSeconds(8);

    public List<JsonObject> Load()
    {
        var url = service.PanelUrl();
        if (url.Length > 0 && FromPanel(url) is { } projects)
        {
            return projects;
        }

        var output = new List<JsonObject>();
        foreach (var root in service.Projects())
        {
            var store = new Store(root, clock);
            var key = PanelLinks.ProjectKey(store.Root);
            var name = Path.GetFileName(RealPath.Pure(store.Root));
            if (!store.Initialized)
            {
                continue;
            }

            try
            {
                var state = ViewState.BuildState(store, clock: clock, links: links);
                state["key"] = key;
                state["name"] = name;
                output.Add(state);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                output.Add(new JsonObject { ["key"] = key, ["name"] = name, ["error"] = e.Message, ["tasks"] = new JsonArray() });
            }
        }

        return output;
    }

    // null: the panel did not give a state (any failure), the caller reads the folders
    private List<JsonObject>? FromPanel(string url)
    {
        try
        {
            using var http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
            http.Timeout = PanelTimeout;
            http.DefaultRequestHeaders.Add("X-Aiflow-Token", ServiceClient.PanelToken());
            var bytes = http.GetByteArrayAsync(url.TrimEnd('/') + "/api/state").GetAwaiter().GetResult();
            var text = new UTF8Encoding(false, true).GetString(bytes);
            var list = (AiflowJson.Parse(text) as JsonObject ?? throw new InvalidOperationException("not an object"))["projects"] as JsonArray;
            return [.. (list ?? new JsonArray()).OfType<JsonObject>().Select(p => (JsonObject)p.DeepClone())];
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null;
        }
    }
}
