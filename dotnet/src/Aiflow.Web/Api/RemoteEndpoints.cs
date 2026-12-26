using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Auth;
using Aiflow.Server.Commands;
using Aiflow.Server.Modes;
using Aiflow.Server.Nodes;
using Aiflow.Server.Panel;

namespace Aiflow.Server.Api;

/// <summary>
/// The panel API of both modes: <c>GET /api/state</c>, <c>POST /api/action</c> and <c>GET /api/settings</c>; and the
/// hub-only <c>GET /api/commands/{id}</c>.
/// </summary>
public static class RemoteEndpoints
{
    /// <summary>The routes every mode has; the mode's <see cref="IProjectSource"/> and <see cref="IActionTarget"/> answer.</summary>
    public static RouteGroupBuilder MapSharedEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/state", GetStateAsync);
        api.MapPost("/action", ActionAsync);
        api.MapGet("/settings", SettingsAsync);
        return api;
    }

    /// <summary>The routes of the hub only: the state of a command sent to a node.</summary>
    public static RouteGroupBuilder MapHubEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/commands/{id}", GetCommandAsync);
        return api;
    }

    private static async Task<IResult> GetStateAsync(HttpContext context, CancellationToken ct) =>
        Results.Json(await StateAsync(context.RequestServices, ct));

    /// <summary>
    /// The state of the panel for <c>GET /api/state</c> and <see cref="StateFeed"/>: the top from the mode, the projects of
    /// every source in registration order.
    /// </summary>
    public static async Task<JsonObject> StateAsync(IServiceProvider services, CancellationToken ct)
    {
        var mode = services.GetRequiredService<AuthMode>();
        var projects = new JsonArray();
        foreach (var source in services.GetServices<IProjectSource>())
        {
            foreach (var project in await source.ProjectsAsync(ct))
            {
                projects.Add(project);
            }
        }

        var state = new JsonObject
        {
            ["version"] = mode.StateVersion,
            ["lang"] = mode.StateLang(services),
            ["service"] = mode.StateService,
            ["now"] = mode.StateNow(services.GetRequiredService<TimeProvider>().GetUtcNow()),
        };
        if (mode.StateHasNode)
        {
            state["node"] = NodeInfo(services.GetService<IPanelNode>());
        }

        if (mode.StateHasLimits)
        {
            state["limits"] = LimitsInfo(services.GetService<IPanelLimits>());
        }

        if (mode.StateHasGroups)
        {
            var keys = projects.OfType<JsonObject>().Select(p => p["key"]?.GetValue<string>()).OfType<string>().ToHashSet(StringComparer.Ordinal);
            state["project_groups"] = ProjectGroups.ToJson(ProjectGroups.Visible(GlobalSettings.ReadGroups(), keys.Contains));
        }

        state["projects"] = projects;
        return state;
    }

    /// <summary>The <c>limits</c> of the service state: null without <see cref="IPanelLimits"/> or when it fails.</summary>
    private static JsonNode? LimitsInfo(IPanelLimits? limits)
    {
        try
        {
            return limits?.Limits();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // the panel works without the limits
            return null;
        }
    }

    /// <summary>The <c>node</c> of the local state: null without <see cref="IPanelNode"/> or when it fails.</summary>
    private static JsonNode? NodeInfo(IPanelNode? node)
    {
        try
        {
            return node?.Info();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // the panel works without the node
            return null;
        }
    }

    private static async Task<IResult> ActionAsync(HttpContext context, AuthMode mode, IActionTarget target)
    {
        var (body, error) = await mode.ReadActionAsync(context);
        return error ?? await target.RunAsync(context, body, context.RequestAborted);
    }

    private static Task<IResult> SettingsAsync(HttpContext context, string? project, string? refresh, IActionTarget target) =>
        target.SettingsAsync(context, project, refresh == "1", context.RequestAborted);

    private static async Task<IResult> GetCommandAsync(string id, CommandStore commands, CancellationToken ct)
    {
        if (!Guid.TryParse(id, out var commandId) || await commands.GetAsync(commandId, ct) is not { } command)
        {
            return ApiError.Result(StatusCodes.Status404NotFound, "not_found", "No such command.");
        }

        return Results.Json(CommandDtos.ForUser(command), NodeProtocol.Json);
    }
}
