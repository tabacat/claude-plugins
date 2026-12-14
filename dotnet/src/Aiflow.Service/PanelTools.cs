using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;
using Aiflow.Service.Mcp;
using Aiflow.Tools;
using Aiflow.View;

namespace Aiflow.Service;

/// <summary>
/// The service side of the local panel (<see cref="IPanelTools"/>): the transcripts of <c>aiflow_usage</c> and the MCP
/// server of this machine for the chat-interface preview. The MCP server reads the projects through the panel of the
/// running service, as the MCP server of the Claude app does.
/// </summary>
public sealed class PanelTools(TimeProvider clock) : IPanelTools
{
    private readonly Lazy<McpServer> _mcp = new(() => new McpServer(new McpProjects(new ServiceClient(clock: clock), clock: clock), clock));

    public string AppPage => McpServer.AppPage();

    public JsonObject CallTool(string name, JsonObject args) => _mcp.Value.CallTool(name, args);

    public (int Status, JsonObject Body) Transcript(Store store, string taskId, string sid, string? agent)
    {
        var task = taskId.Length > 0 ? store.Task(taskId) : null;
        var entries = (task?["sessions"] as JsonObject ?? [])
            .SelectMany(kv => kv.Value as JsonArray ?? [])
            .OfType<JsonObject>()
            .ToList();
        var entry = entries.FirstOrDefault(e => Py.Truthy(e["id"]) && Py.Str(e["id"]) == sid);
        if (entry is null && task is not null)
        {
            // a reviewer session of opencode: its messages are in the opencode database
            var rv = ViewState.ReviewerSessions(store, Py.Str(task["id"]))
                .FirstOrDefault(s => s["id"] is JsonValue v && v.TryGetValue<string>(out var id) && id == sid);
            if (rv is not null)
            {
                var (said, count, found) = OpencodeMessages.Messages(Py.Str(rv["id"]));
                return (200, new JsonObject
                {
                    ["id"] = rv["id"]?.DeepClone(),
                    ["name"] = "reviewer",
                    ["model"] = rv["model"]?.DeepClone(),
                    ["started_at"] = rv["started_at"]?.DeepClone(),
                    ["messages"] = Array(said),
                    ["total"] = count,
                    ["found"] = found,
                });
            }
        }

        if (entry is null)
        {
            return (404, new JsonObject { ["error"] = Lang.L("нет такой сессии у задачи", "the task has no such session") });
        }

        var every = entries.Where(e => Py.Truthy(e["session_id"])).Select(e => (string?)Py.Str(e["session_id"])).ToList();
        if (agent is not null)
        {
            // the transcript of a subagent (Explore and the like) that a session of the task called
            var (said, count, found) = Transcripts.SubagentMessages(agent, every);
            return (200, new JsonObject { ["agent"] = agent, ["messages"] = Array(said), ["total"] = count, ["found"] = found });
        }

        var sessionId = entry["session_id"] is JsonValue s && s.TryGetValue<string>(out var sidValue) ? sidValue : null;
        var (messages, total) = Transcripts.Messages(sessionId, related: every);
        return (200, new JsonObject
        {
            ["id"] = entry["id"]?.DeepClone(),
            ["name"] = Py.Truthy(entry["name"]) ? Py.Str(entry["name"]) : string.Empty,
            ["model"] = entry["model"]?.DeepClone(),
            ["started_at"] = entry["started_at"]?.DeepClone(),
            ["messages"] = Array(messages),
            ["total"] = total,
            ["found"] = Transcripts.Path(sessionId) is not null,
        });
    }

    private static JsonArray Array(List<JsonObject> items) => new([.. items.Select(i => (JsonNode)i.DeepClone())]);
}
