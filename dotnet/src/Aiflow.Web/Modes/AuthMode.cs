using System.Text.Json;

namespace Aiflow.Server.Modes;

/// <summary>
/// How the web server is reached and who may use it: <see cref="Local"/> (this machine only, the panel token) or
/// <see cref="Oidc"/> (the hub: OIDC sign-in, nodes, database). The mode also gives the top of <c>/api/state</c>
/// and reads the body of <c>POST /api/action</c>, because the two modes answer those differently.
/// </summary>
public abstract class AuthMode
{
    /// <summary>The local panel: Kestrel on <c>127.0.0.1:<paramref name="port"/></c>, the panel token on POST.</summary>
    /// <paramref name="service"/>: the panel of the service (<c>service</c> of <c>/api/state</c>, <c>/api/notify</c>);
    /// false: the one-project panel of <c>aiflow ui</c>.
    public static AuthMode Local(string token, int port, bool service = true) => new LocalAuth(token, port, service);

    /// <summary>
    /// The demo panel of <c>aiflow ui --demo</c>: the local mode of one project (no <c>/api/notify</c>) whose API routes
    /// answer fixture data of <paramref name="scenario"/> (<see cref="Panel.Demo.DemoPanel"/>); nothing is read or run.
    /// </summary>
    public static AuthMode LocalDemo(string token, int port, string scenario, TimeProvider? time = null) =>
        new LocalAuth(token, port, service: false, demo: new Panel.Demo.DemoPanel(scenario, time ?? TimeProvider.System));

    /// <summary>The hub: reads and checks its settings from the configuration of <paramref name="builder"/>.</summary>
    public static AuthMode Oidc(WebApplicationBuilder builder) => OidcAuth.FromConfiguration(builder);

    /// <summary><c>version</c> of <c>/api/state</c>.</summary>
    public abstract string StateVersion { get; }

    /// <summary>
    /// <c>service</c> of <c>/api/state</c>: the panel runs in the service (all its projects). The hub answers true.
    /// </summary>
    public virtual bool StateService => true;

    /// <summary>
    /// <c>/api/state</c> has <c>node</c> (the link of this machine to the server, <see cref="IPanelNode"/>): the local
    /// panel only. The hub has none.
    /// </summary>
    public virtual bool StateHasNode => false;

    /// <summary>
    /// <c>/api/state</c> has <c>limits</c> (the usage limits of the subscriptions, <see cref="Panel.IPanelLimits"/>): the
    /// panel of the service only. The hub and the one-project panel have none.
    /// </summary>
    public virtual bool StateHasLimits => false;

    /// <summary>
    /// <c>/api/state</c> has <c>project_groups</c> (the groups of projects of this machine): the local panel only. The hub
    /// shows the projects of nodes, not machine groups.
    /// </summary>
    public virtual bool StateHasGroups => false;

    /// <summary><c>lang</c> of <c>/api/state</c>.</summary>
    public abstract string StateLang(IServiceProvider services);

    /// <summary><c>now</c> of <c>/api/state</c>.</summary>
    public abstract string StateNow(DateTimeOffset now);

    /// <summary>Registers the services of the mode, before the app is built.</summary>
    public abstract void AddServices(WebApplicationBuilder builder);

    /// <summary>After the build: preparation (database) and the middleware of the mode.</summary>
    public abstract void UseMiddleware(WebApplication app);

    /// <summary>The access rules of the shared <c>/api</c> group.</summary>
    public abstract void ConfigureApi(RouteGroupBuilder api);

    /// <summary>The routes only this mode has, and the panel page.</summary>
    public abstract void MapRoutes(WebApplication app, RouteGroupBuilder api);

    /// <summary>The body of <c>POST /api/action</c>, or the error answer.</summary>
    public abstract Task<(JsonElement Body, IResult? Error)> ReadActionAsync(HttpContext context);
}
