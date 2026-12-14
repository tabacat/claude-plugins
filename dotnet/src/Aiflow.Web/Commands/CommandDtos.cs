using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Server.Data;
using Aiflow.Server.Modes;
using Aiflow.Server.Nodes;

namespace Aiflow.Server.Commands;

/// <summary>Shapes of commands in the database (<c>Payload</c>, <c>Result</c>) and in the answers.</summary>
public static class CommandDtos
{
    /// <summary>Fields of a command that have no own column: <c>Command.Payload</c>.</summary>
    public sealed record Payload(string? Task, JsonElement? Value, bool Later);

    /// <summary>The result of a node: <c>Command.Result</c>.</summary>
    public sealed record Result(bool Ok, JsonElement? Data, string? Error);

    /// <summary>A command as the node receives it from <c>GET /node/v1/commands</c>.</summary>
    public sealed record NodeCommand(
        Guid Id, string Project, string Action, string? Task, JsonElement? Value, bool Later,
        string CreatedAt, string ExpiresAt, string IssuedBy);

    /// <summary>A command as the user sees it in <c>GET /api/commands/{id}</c>.</summary>
    public sealed record UserCommand(
        Guid Id, string Status, string Project, string Action, string? Task, string CreatedAt, string ExpiresAt,
        string? DeliveredAt, string IssuedBy, JsonNode? Result);

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, NodeProtocol.Json);

    public static Payload ReadPayload(Command command) =>
        (command.Payload is null ? null : JsonSerializer.Deserialize<Payload>(command.Payload, NodeProtocol.Json))
        ?? new Payload(null, null, false);

    public static Result? ReadResult(Command command) =>
        command.Result is null ? null : JsonSerializer.Deserialize<Result>(command.Result, NodeProtocol.Json);

    public static NodeCommand ForNode(Command command)
    {
        var payload = ReadPayload(command);
        return new NodeCommand(
            command.Id, command.Project, command.Action, payload.Task, payload.Value, payload.Later,
            Time(command.CreatedAt), Time(command.ExpiresAt), command.IssuedBy);
    }

    public static UserCommand ForUser(Command command)
    {
        var result = ReadResult(command);
        JsonNode? resultNode = null;
        if (result is not null)
        {
            resultNode = new JsonObject
            {
                ["ok"] = result.Ok,
                ["data"] = VisibleData(command.Action, result.Data),
                ["error"] = result.Error,
            };
        }

        return new UserCommand(
            command.Id, command.Status, command.NodeId + "/" + command.Project, command.Action, ReadPayload(command).Task,
            Time(command.CreatedAt), Time(command.ExpiresAt), command.DeliveredAt is { } at ? Time(at) : null,
            command.IssuedBy, resultNode);
    }

    /// <summary>
    /// The data of a result as the user may see it: for <c>get_settings</c> the keys of
    /// <see cref="NodeCommands.HiddenSettings"/> are removed, whatever the node sent.
    /// </summary>
    public static JsonNode? VisibleData(string action, JsonElement? data)
    {
        if (data is not { } element || element.ValueKind == JsonValueKind.Undefined)
        {
            return null;
        }

        var node = JsonSerializer.SerializeToNode(element);
        if (action == ActionRegistry.GetSettings && node is JsonObject settings)
        {
            foreach (var key in NodeCommands.HiddenSettings)
            {
                settings.Remove(key);
            }
        }

        return node;
    }

    /// <summary>A UTC time from the database in the protocol format.</summary>
    public static string Time(DateTime utc) =>
        NodeProtocol.FormatTime(new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)));
}
