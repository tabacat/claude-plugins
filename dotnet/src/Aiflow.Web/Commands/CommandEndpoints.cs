using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Aiflow.Server.Audit;
using Aiflow.Server.Nodes;

namespace Aiflow.Server.Commands;

/// <summary>Node side of the commands: <c>GET /node/v1/commands</c> (long-poll) and <c>POST /node/v1/commands/{id}/result</c>.</summary>
public static class CommandEndpoints
{
    /// <summary>A result body is capped at 1 MB.</summary>
    public const int MaxResultBytes = 1024 * 1024;

    public static RouteGroupBuilder MapCommandEndpoints(this RouteGroupBuilder node)
    {
        node.MapGet("/commands", PollAsync);
        node.MapPost("/commands/{id}/result", ResultAsync);
        return node;
    }

    public static string NodeIdOf(HttpContext context) =>
        context.User.FindFirst(NodeBearerHandler.NodeIdClaim)!.Value;

    private static async Task<IResult> PollAsync(
        HttpContext context, string? wait, CommandStore store, CommandSignals signals, CommandTimings timings)
    {
        var timeout = timings.DefaultPoll;
        if (wait is not null)
        {
            if (!int.TryParse(wait, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
            {
                return NodeProtocol.Error(
                    StatusCodes.Status400BadRequest, "bad_request", "wait must be a non-negative integer number of seconds.");
            }

            timeout = TimeSpan.FromSeconds(seconds);
        }

        if (timeout > timings.MaxPoll)
        {
            timeout = timings.MaxPoll;
        }

        var nodeId = NodeIdOf(context);
        var ct = context.RequestAborted;
        var started = Stopwatch.GetTimestamp();
        try
        {
            while (true)
            {
                // The signal is taken before the check: a command created after the check still wakes the wait.
                var signal = signals.NodeSignal(nodeId);
                var commands = await store.DeliverAsync(nodeId, ct);
                if (commands.Count > 0)
                {
                    return Results.Json(new { commands = commands.Select(CommandDtos.ForNode).ToList() }, NodeProtocol.Json);
                }

                var remaining = timeout - Stopwatch.GetElapsedTime(started);
                if (!await CommandSignals.WaitAsync(signal, remaining, ct))
                {
                    return Results.NoContent();
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The node closed the poll: nothing is delivered.
            return Results.Empty;
        }
    }

    private static async Task<IResult> ResultAsync(
        HttpContext context, string id, CommandStore store, CommandSignals signals)
    {
        if (!Guid.TryParse(id, out var commandId))
        {
            return NotFound();
        }

        var (root, error) = await BodyReader.ReadObjectAsync(context, MaxResultBytes);
        if (error is not null)
        {
            return NodeProtocol.Error(error.Status, error.Code, error.Message);
        }

        if (!root.TryGetProperty("ok", out var okElement) || okElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return NodeProtocol.Error(StatusCodes.Status400BadRequest, "bad_request", "ok must be true or false.");
        }

        string? nodeError = null;
        if (root.TryGetProperty("error", out var errorElement) && errorElement.ValueKind != JsonValueKind.Null)
        {
            if (errorElement.ValueKind != JsonValueKind.String)
            {
                return NodeProtocol.Error(StatusCodes.Status400BadRequest, "bad_request", "error must be a string or null.");
            }

            nodeError = errorElement.GetString();
        }

        JsonElement? data = root.TryGetProperty("data", out var dataElement) && dataElement.ValueKind != JsonValueKind.Null
            ? dataElement
            : null;

        var nodeId = NodeIdOf(context);
        var outcome = await store.StoreResultAsync(
            nodeId, commandId, okElement.GetBoolean(), data, nodeError, AuditLog.IpOf(context), context.RequestAborted);
        if (outcome == ResultOutcome.NotFound)
        {
            return NotFound();
        }

        if (outcome == ResultOutcome.Stored)
        {
            signals.NotifyResult(commandId);
        }

        return Results.NoContent();
    }

    private static IResult NotFound() =>
        NodeProtocol.Error(StatusCodes.Status404NotFound, "not_found", "No such command for this node.");
}
