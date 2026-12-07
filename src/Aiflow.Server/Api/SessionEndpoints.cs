using Aiflow.Server.Audit;
using Aiflow.Server.Auth;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;

namespace Aiflow.Server.Api;

public static class SessionEndpoints
{
    /// <summary>
    /// <c>GET /api/session</c>: the user and the antiforgery token for <c>X-Aiflow-Token</c>;
    /// <c>POST /api/logout</c>: ends the session.
    /// </summary>
    public static RouteGroupBuilder MapSessionEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/session", (HttpContext context, IAntiforgery antiforgery) =>
        {
            var user = context.User;
            var tokens = antiforgery.GetAndStoreTokens(context);
            return Results.Json(new SessionDto(
                AuditLog.ActorOf(user),
                user.FindFirst("name")?.Value,
                tokens.RequestToken!));
        });

        api.MapPost("/logout", async (HttpContext context, AuditLog audit) =>
        {
            var user = context.User;
            await context.SignOutAsync(AuthSetup.CookieScheme);
            await audit.WriteAsync(context, user, "logout", null);
            return Results.Json(new { });
        });

        return api;
    }

    /// <summary>The server panel until the panel task replaces it.</summary>
    public static IEndpointRouteBuilder MapPages(this IEndpointRouteBuilder app)
    {
        app.MapGet("/", () => Results.Text("aiflow-server", "text/plain; charset=utf-8"))
            .RequireAuthorization(AuthSetup.UserPolicy);
        return app;
    }

    public sealed record SessionDto(string User, string? Name, string Token);
}
