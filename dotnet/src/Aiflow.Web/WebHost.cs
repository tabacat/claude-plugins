using Aiflow.Server.Api;
using Aiflow.Server.Modes;
using Aiflow.Server.Panel;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Aiflow.Server;

/// <summary>
/// The one web server of aiflow. Its <see cref="AuthMode"/> decides who may use it and which routes it has beyond the
/// shared ones (<c>GET /api/state</c>, <c>POST /api/action</c>, <c>GET /api/settings</c>); the registered
/// <see cref="IProjectSource"/> services give the projects and the <see cref="IActionTarget"/> runs the actions.
/// </summary>
public static class WebHost
{
    /// <summary>A builder for <paramref name="args"/> (they go to the ASP.NET Core host).</summary>
    public static WebApplicationBuilder CreateBuilder(string[] args) => WebApplication.CreateBuilder(args);

    /// <summary>
    /// Registers the services of <paramref name="mode"/> on <paramref name="builder"/>, builds the app and maps its
    /// routes. Project sources and the action target are registered by the caller (or by the mode) before this call.
    /// </summary>
    public static WebApplication Build(WebApplicationBuilder builder, AuthMode mode)
    {
        builder.Services.AddSingleton(mode);
        builder.Services.TryAddSingleton(TimeProvider.System);
        mode.AddServices(builder);

        var app = builder.Build();

        // Security headers before everything else, so that errors, 403, 426 and challenges carry them too.
        app.UseSecurityHeaders();
        mode.UseMiddleware(app);

        var api = app.MapGroup("/api");
        mode.ConfigureApi(api);
        api.MapSharedEndpoints();
        mode.MapRoutes(app, api);
        return app;
    }
}
