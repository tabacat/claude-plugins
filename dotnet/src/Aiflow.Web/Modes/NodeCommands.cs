using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Server.Audit;
using Aiflow.Server.Auth;
using Aiflow.Server.Commands;
using Aiflow.Server.State;

namespace Aiflow.Server.Modes;

/// <summary>
/// The actions of the hub: a checked action becomes a command for the node of the project; the hub wakes the node and
/// waits a short time for the result (otherwise 202 and <c>GET /api/commands/{id}</c>).
/// </summary>
public sealed class NodeCommands(
    CommandStore commands,
    SnapshotStore snapshots,
    CommandSignals signals,
    CommandTimings timings,
    AuditLog audit) : IActionTarget
{
    /// <summary>Top-level keys of <c>get_settings</c> data that never leave the server.</summary>
    public static readonly string[] HiddenSettings = ["test_command", "worktree_setup"];

    /// <summary>
    /// Remote actions of the registry that the node protocol v1 does not carry: they are not in the <c>action</c>
    /// enum of <c>protocol/commands.response.json</c>, so a node would not take them.
    /// </summary>
    public static readonly IReadOnlySet<string> NotInProtocol = new HashSet<string>(StringComparer.Ordinal) { "rerun_ci" };

    /// <summary>The hub sends the action to a node: remote in the registry and carried by the protocol.</summary>
    public static bool Accepts(string action) => ActionRegistry.IsRemote(action) && !NotInProtocol.Contains(action);

    public async Task<IResult> RunAsync(HttpContext context, JsonElement root, CancellationToken ct)
    {
        if (!TryString(root, "action", out var action) || action is null)
        {
            return BadRequest("action must be a string.");
        }

        TryString(root, "project", out var project);
        if (!Accepts(action))
        {
            return await RejectAsync(
                context, project, action, StatusCodes.Status400BadRequest, "local_only",
                "This action is available only in the local panel.");
        }

        if (project is null)
        {
            return await RejectAsync(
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
                    return await RejectAsync(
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
                return await RejectAsync(
                    context, project, action, StatusCodes.Status400BadRequest, "bad_request", "later must be true or false.");
            }

            later = laterElement.GetBoolean();
        }

        if (action == ActionRegistry.Enqueue && !IsEnqueueValue(value))
        {
            return await RejectAsync(
                context, project, action, StatusCodes.Status400BadRequest, "bad_request",
                "enqueue needs value with non-empty strings title and text.");
        }

        return await IssueAsync(context, project, action, task, value, later);
    }

    public async Task<IResult> SettingsAsync(HttpContext context, string? project, bool refresh, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(project))
        {
            return BadRequest("project is required.");
        }

        return await IssueAsync(context, project, ActionRegistry.GetSettings, null, null, false);
    }

    private async Task<IResult> RejectAsync(
        HttpContext context, string? project, string action, int status, string reason, string message)
    {
        await audit.WriteAsync(context, context.User, "command.rejected", new { project, action, reason });
        return ApiError.Result(status, reason, message);
    }

    /// <summary>Creates a command for a node, wakes the node and waits for the result.</summary>
    private async Task<IResult> IssueAsync(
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
            // the node's answer stays in the refusal: the window marks its fields from it
            var refusal = CommandDtos.VisibleData(command.Action, result.Data) as JsonObject ?? [];
            refusal["error"] = result.Error ?? "failed";
            return Results.Json(refusal, statusCode: StatusCodes.Status400BadRequest);
        }

        return Results.Json(CommandDtos.VisibleData(command.Action, result.Data) ?? new JsonObject { ["ok"] = true });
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
}
