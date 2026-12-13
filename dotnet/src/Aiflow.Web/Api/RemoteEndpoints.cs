using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Server.Audit;
using Aiflow.Server.Auth;
using Aiflow.Server.Commands;
using Aiflow.Server.Nodes;
using Aiflow.Server.Options;
using Aiflow.Server.State;
using Microsoft.Extensions.Options;

namespace Aiflow.Server.Api;

/// <summary>
/// User side of the remote nodes: <c>GET /api/state</c>, <c>POST /api/action</c>, <c>GET /api/commands/{id}</c>
/// and <c>GET /api/settings</c>.
/// </summary>
public static class RemoteEndpoints
{
    /// <summary>A <c>POST /api/action</c> body is capped at 64 KB.</summary>
    public const int MaxActionBytes = 64 * 1024;

    public static RouteGroupBuilder MapRemoteEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/state", GetStateAsync);
        api.MapPost("/action", ActionAsync);
        api.MapGet("/commands/{id}", GetCommandAsync);
        api.MapGet("/settings", SettingsAsync);
        return api;
    }

    private static async Task<IResult> GetStateAsync(SnapshotStore snapshots, IOptions<AiflowOptions> options, CancellationToken ct)
    {
        var lang = string.IsNullOrWhiteSpace(options.Value.Lang) ? AiflowOptions.DefaultLang : options.Value.Lang;
        return Results.Json(await snapshots.BuildStateAsync(lang, ct));
    }

    private static async Task<IResult> ActionAsync(HttpContext context, Issuer issuer)
    {
        var (root, error) = await BodyReader.ReadObjectAsync(context, MaxActionBytes);
        if (error is not null)
        {
            return ApiError.Result(error.Status, error.Code, error.Message);
        }

        if (!TryString(root, "action", out var action) || action is null)
        {
            return BadRequest("action must be a string.");
        }

        TryString(root, "project", out var project);
        if (!RemoteActions.All.Contains(action))
        {
            return await issuer.RejectAsync(
                context, project, action, StatusCodes.Status400BadRequest, "local_only",
                "This action is available only in the local panel.");
        }

        if (project is null)
        {
            return await issuer.RejectAsync(
                context, project, action, StatusCodes.Status400BadRequest, "bad_request", "project must be a string.");
        }

        string? task = null;
        if (root.TryGetProperty("id", out var idElement))
        {
            switch (idElement.ValueKind)
            {
                case JsonValueKind.String:
                    task = idElement.GetString();
                    break;
                case JsonValueKind.Number:
                    task = idElement.GetRawText();
                    break;
                case JsonValueKind.Null:
                    break;
                default:
                    return await issuer.RejectAsync(
                        context, project, action, StatusCodes.Status400BadRequest, "bad_request", "id must be a string.");
            }
        }

        JsonElement? value = root.TryGetProperty("value", out var valueElement) && valueElement.ValueKind != JsonValueKind.Null
            ? valueElement
            : null;

        var later = false;
        if (root.TryGetProperty("later", out var laterElement) && laterElement.ValueKind != JsonValueKind.Null)
        {
            if (laterElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                return await issuer.RejectAsync(
                    context, project, action, StatusCodes.Status400BadRequest, "bad_request", "later must be true or false.");
            }

            later = laterElement.GetBoolean();
        }

        if (action == RemoteActions.Enqueue && !IsEnqueueValue(value))
        {
            return await issuer.RejectAsync(
                context, project, action, StatusCodes.Status400BadRequest, "bad_request",
                "enqueue needs value with non-empty strings title and text.");
        }

        return await issuer.IssueAsync(context, project, action, task, value, later);
    }

    private static async Task<IResult> SettingsAsync(HttpContext context, string? project, Issuer issuer)
    {
        if (string.IsNullOrEmpty(project))
        {
            return BadRequest("project is required.");
        }

        return await issuer.IssueAsync(context, project, RemoteActions.GetSettings, null, null, false);
    }

    private static async Task<IResult> GetCommandAsync(string id, CommandStore commands, CancellationToken ct)
    {
        if (!Guid.TryParse(id, out var commandId) || await commands.GetAsync(commandId, ct) is not { } command)
        {
            return ApiError.Result(StatusCodes.Status404NotFound, "not_found", "No such command.");
        }

        return Results.Json(CommandDtos.ForUser(command), NodeProtocol.Json);
    }

    private static bool IsEnqueueValue(JsonElement? value) =>
        value is { ValueKind: JsonValueKind.Object } v
        && NonEmptyString(v, "title")
        && NonEmptyString(v, "text");

    private static bool NonEmptyString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String && p.GetString()!.Trim().Length > 0;

    /// <summary>False when the property is present but not a string or null.</summary>
    private static bool TryString(JsonElement root, string name, out string? value)
    {
        value = null;
        if (!root.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = element.GetString();
        return true;
    }

    private static IResult BadRequest(string message) =>
        ApiError.Result(StatusCodes.Status400BadRequest, "bad_request", message);

    /// <summary>Creates a command for a node, wakes the node and waits for the result.</summary>
    public sealed class Issuer(
        CommandStore commands,
        SnapshotStore snapshots,
        CommandSignals signals,
        CommandTimings timings,
        AuditLog audit)
    {
        public async Task<IResult> RejectAsync(
            HttpContext context, string? project, string action, int status, string reason, string message)
        {
            await audit.WriteAsync(context, context.User, "command.rejected", new { project, action, reason });
            return ApiError.Result(status, reason, message);
        }

        public async Task<IResult> IssueAsync(
            HttpContext context, string project, string action, string? task, JsonElement? value, bool later)
        {
            var ct = context.RequestAborted;
            var slash = project.IndexOf('/', StringComparison.Ordinal);
            var nodeId = slash > 0 ? project[..slash] : string.Empty;
            var projectKey = slash > 0 ? project[(slash + 1)..] : string.Empty;
            if (nodeId.Length == 0
                || !SnapshotReader.ProjectKey().IsMatch(projectKey)
                || !await snapshots.HasProjectAsync(nodeId, projectKey, ct))
            {
                return await RejectAsync(
                    context, project, action, StatusCodes.Status404NotFound, "unknown_project",
                    "No approved node has this project in its last snapshot.");
            }

            var id = Guid.NewGuid();

            // The watch is registered before the node can see the command, so a fast result is not lost.
            using var watch = signals.WatchResult(id);
            await commands.CreateAsync(
                id, nodeId, projectKey, action, task, value, later, AuditLog.ActorOf(context.User), AuditLog.IpOf(context), ct);
            signals.NotifyNode(nodeId);
            await CommandSignals.WaitAsync(watch.Signal, timings.ActionWait, ct);

            var command = await commands.GetAsync(id, ct);
            var result = command is null ? null : CommandDtos.ReadResult(command);
            if (command is null || result is null)
            {
                return Results.Json(new { queued = true, command = id }, statusCode: StatusCodes.Status202Accepted);
            }

            if (!result.Ok)
            {
                return Results.Json(new { error = result.Error ?? "failed" }, statusCode: StatusCodes.Status400BadRequest);
            }

            return Results.Json(CommandDtos.VisibleData(command.Action, result.Data) ?? new JsonObject { ["ok"] = true });
        }
    }
}
