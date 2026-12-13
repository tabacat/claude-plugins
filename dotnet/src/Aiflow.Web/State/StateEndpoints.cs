using Aiflow.Server.Commands;
using Aiflow.Server.Nodes;

namespace Aiflow.Server.State;

/// <summary><c>PUT /node/v1/state</c>: the node's snapshot of its projects.</summary>
public static class StateEndpoints
{
    public static RouteGroupBuilder MapStateEndpoints(this RouteGroupBuilder node)
    {
        node.MapPut("/state", PutStateAsync);
        return node;
    }

    private static async Task<IResult> PutStateAsync(HttpContext context, SnapshotStore store)
    {
        var (snapshot, error) = await SnapshotReader.ReadAsync(context);
        if (error is not null)
        {
            return NodeProtocol.Error(error.Status, error.Code, error.Message);
        }

        // An old or repeated seq is ignored: still 204, so the node does not retry it.
        await store.SaveAsync(CommandEndpoints.NodeIdOf(context), snapshot!, context.RequestAborted);
        return Results.NoContent();
    }
}
