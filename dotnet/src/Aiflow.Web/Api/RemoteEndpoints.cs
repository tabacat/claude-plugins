using System.Text.Json.Nodes;
using Aiflow.Server.Auth;
using Aiflow.Server.Commands;
using Aiflow.Server.Modes;
using Aiflow.Server.Nodes;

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

    /// <summary>The top of the state from the mode, the projects of every source in registration order.</summary>
    private static async Task<IResult> GetStateAsync(
        HttpContext context, AuthMode mode, IEnumerable<IProjectSource> sources, TimeProvider time, CancellationToken ct)
    {
        var projects = new JsonArray();
        foreach (var source in sources)
        {
            foreach (var project in await source.ProjectsAsync(ct))
            {
                projects.Add(project);
            }
        }

        return Results.Json(new JsonObject
        {
            ["version"] = mode.StateVersion,
            ["lang"] = mode.StateLang(context.RequestServices),
            ["service"] = mode.StateService,
            ["now"] = mode.StateNow(time.GetUtcNow()),
            ["projects"] = projects,
        });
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
