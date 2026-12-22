using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Service.Node;
using static Aiflow.Service.Actions.ActionReplies;

namespace Aiflow.Service.Actions;

/// <summary>The node of a hub on this machine: <c>node_join</c> and <c>node_leave</c> (<see cref="NodeCli"/>).</summary>
internal sealed class NodeActions(PanelContext context)
{
    private readonly PanelContext _c = context;

    /// <summary><c>node_join</c>: <c>aiflow node join</c> from the panel. One node per machine: no project.</summary>
    internal (int, JsonObject) NodeJoin(JsonObject body)
    {
        var name = OneLine(JsonRead.Truthy(body["name"]) ? JsonRead.Str(body["name"]) : string.Empty, int.MaxValue);
        var r = NodeCli.Enroll(Value(body).Trim(), name.Length > 0 ? name : null, fresh: false, _c.Clock);
        return r.Code != 0
            ? Error(400, r.Message)
            : (200, new JsonObject { ["ok"] = true, ["status"] = r.Status, ["origin"] = r.Origin, ["fingerprint"] = r.Fingerprint });
    }

    /// <summary><c>node_leave</c>: the key and the settings of the node are removed.</summary>
    internal static (int, JsonObject) NodeLeave()
    {
        NodeCli.Leave(quiet: true);
        return Ok();
    }
}
