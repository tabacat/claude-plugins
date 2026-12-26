using System.Text.Json.Nodes;

namespace Aiflow.Server.Modes;

/// <summary>
/// The route of a session in a holder on the local panel: <c>GET /api/session/{sid}/history</c>, every event and the
/// status. The new events come through <see cref="LiveRoutes"/>. The token is the one of the terminal routes, in
/// <c>X-Aiflow-Token</c>.
/// </summary>
public static class SessionRoutes
{
    /// <summary>Maps the route on <paramref name="api"/>; must come before the 404 catch-all of <c>/api</c>.</summary>
    public static void Map(RouteGroupBuilder api, Func<string, bool> tokenOk)
    {
        api.MapGet("/session/{sid}/history", (string sid, HttpContext c) =>
        {
            if (!tokenOk(c.Request.Headers[LocalAuth.TokenHeader].ToString()))
            {
                return Forbidden();
            }

            if (c.RequestServices.GetService<ISessionFeed>() is not { } feed)
            {
                return NoSessions();
            }

            var status = feed.Status(sid); // before the events, as in LiveRoutes
            if (feed.Events(sid, 0) is not { } events)
            {
                return Unknown();
            }

            return Results.Json(new JsonObject
            {
                ["sid"] = sid,
                ["status"] = status,
                ["events"] = new JsonArray([.. events.Select(e => (JsonNode)e.DeepClone())]),
            });
        });
    }

    private static IResult Forbidden() => Results.Json(new JsonObject { ["error"] = "forbidden" }, statusCode: StatusCodes.Status403Forbidden);

    private static IResult Unknown() => Results.Json(new JsonObject
    {
        ["error"] = Aiflow.Core.Lang.L("нет такой сессии", "no such session"),
    }, statusCode: StatusCodes.Status404NotFound);

    private static IResult NoSessions() => Results.Json(new JsonObject
    {
        ["error"] = Aiflow.Core.Lang.L("эта панель не показывает сессии", "this panel shows no sessions"),
    }, statusCode: StatusCodes.Status404NotFound);
}
