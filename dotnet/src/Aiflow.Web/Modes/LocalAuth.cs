using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Auth;
using Aiflow.Server.Panel;
using Aiflow.Server.Panel.Demo;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Aiflow.Server.Modes;

/// <summary>
/// The local panel of the service (the HTTP part of <c>aiflow_ui.py</c>): Kestrel listens on <c>127.0.0.1</c> only,
/// every request must name <c>127.0.0.1</c> or <c>localhost</c> as its host, and every POST and DELETE carries the panel
/// token in <c>X-Aiflow-Token</c>. The page and every read route need the sign-in cookie (<see cref="PanelSignIn"/>) or
/// that header; a route is closed unless <see cref="IsPublic"/> names it. No antiforgery, database or node protocol. The
/// terminals of the panel (<see cref="TerminalRoutes"/>) are only here.
/// <paramref name="service"/>: the panel of the service. Only it has <c>POST /api/notify</c> (with CORS and the notify
/// token instead of the panel token) and answers <c>service: true</c> in <c>/api/state</c>.
/// <paramref name="demo"/>: the demo panel of <c>aiflow ui --demo</c> (<see cref="DemoPanel"/>): behind the Host and token
/// checks it answers every API route the page reads with fixture data; it needs no sign-in. Null for every other panel.
/// </summary>
public sealed class LocalAuth(string token, int port, bool service = true, DemoPanel? demo = null) : AuthMode
{
    /// <summary>The header of the panel token (the same name the hub gives its antiforgery token).</summary>
    public const string TokenHeader = AuthSetup.AntiforgeryHeader;

    /// <summary>The path of the external events.</summary>
    public const string NotifyPath = "/api/notify";

    /// <summary>How long <c>/api/wait</c> waits for a change.</summary>
    public static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(25);

    private readonly byte[] _token = Encoding.UTF8.GetBytes(token);

    // null: the demo panel, fixture data only
    private readonly PanelSignIn? _signIn = demo is null ? new PanelSignIn(token) : null;

    public string Token => token;

    public int Port => port;

    public override bool StateService => service;

    public override bool StateHasNode => true;

    public override bool StateHasLimits => service;

    public override bool StateHasGroups => true;

    public override string StateVersion => BuildInfo.Version;

    public override string StateLang(IServiceProvider services) => Lang.Current;

    public override string StateNow(DateTimeOffset now) => Time.Iso(now);

    /// <summary><c>_host_ok</c>: the host of the request without the port is <c>127.0.0.1</c> or <c>localhost</c>.</summary>
    public static bool HostOk(string? host)
    {
        var name = (host ?? string.Empty).Split(':')[0];
        return name is "127.0.0.1" or "localhost";
    }

    /// <summary>
    /// The paths that need no sign-in: the sign-in itself, the files of the installed app and the styles, modules and
    /// fonts of the page, which hold no data (a browser asks for some of them without cookies). Exact and case-sensitive:
    /// any other spelling needs the sign-in.
    /// </summary>
    public static bool IsPublic(string path)
    {
        if (path is PanelSignIn.Path or "/sw.js" or "/offline.html" or "/manifest.webmanifest")
        {
            return true;
        }

        var parts = path.Split('/');
        return parts is ["", ("fonts" or "vendor" or "css" or "js"), { Length: > 0 }]
            or ["", "terminal", ("fonts" or "vendor" or "css" or "js"), { Length: > 0 }]
            || (parts is ["", var icon] && icon.StartsWith("icon-", StringComparison.Ordinal) && icon.EndsWith(".png", StringComparison.Ordinal));
    }

    // the two addresses that a browser opens without headers: the WebSocket of a terminal and the events of a session
    private static bool TokenInAddress(string path) =>
        path.Split('/') is ["", "api", "terminal", { Length: > 0 }, "ws"] or ["", "api", "session", { Length: > 0 }, "events"];

    public override void AddServices(WebApplicationBuilder builder)
    {
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, port));
        builder.Services.AddSingleton(PanelAssets.Load(Lang.Current));
        builder.Services.TryAddSingleton<ChangeFeed>();
        if (demo is not null)
        {
            // the shared routes bind an action target; the demo middleware answers before them
            builder.Services.TryAddSingleton<IActionTarget>(demo);
        }
    }

    // WebSockets first: the demo answers a terminal socket inside this middleware, so the upgrade feature must already be
    // there; it only offers the upgrade, the checks below still run before any socket is accepted
    public override void UseMiddleware(WebApplication app) => app.UseWebSockets().Use(async (context, next) =>
    {
        var notify = service && context.Request.Path.Equals(NotifyPath, StringComparison.Ordinal);
        if (notify)
        {
            // a webhook from a page in the browser: fetch with JSON asks CORS first, and every answer carries it
            var headers = context.Response.Headers;
            headers["Access-Control-Allow-Origin"] = "*";
            headers["Access-Control-Allow-Methods"] = "POST, OPTIONS";
            headers["Access-Control-Allow-Headers"] = "Content-Type, X-Aiflow-Token";
            headers["Access-Control-Allow-Private-Network"] = "true";
        }

        if (!HostOk(context.Request.Headers.Host.ToString()))
        {
            await ForbidAsync(context, json: context.Request.Path.StartsWithSegments("/api"));
            return;
        }

        // /api/notify checks its own token (the notify token): a tool's webhook does not know the panel token. The
        // WebSocket of a terminal checks its token in the address: a browser sets no headers on a WebSocket
        var method = context.Request.Method;
        if (!notify && (HttpMethods.IsPost(method) || HttpMethods.IsDelete(method))
            && !TokenOk(context.Request.Headers[TokenHeader].ToString()))
        {
            await ForbidAsync(context, json: true);
            return;
        }

        if (_signIn is not null && !notify && !SignedIn(context, _signIn))
        {
            await RefuseAsync(context);
            return;
        }

        if (demo is not null && await demo.TryHandleAsync(context, TokenOk))
        {
            return;
        }

        await next(context);
    });

    public override void ConfigureApi(RouteGroupBuilder api)
    {
    }

    public override void MapRoutes(WebApplication app, RouteGroupBuilder api)
    {
        api.MapGet("/wait", WaitAsync);
        if (service)
        {
            api.MapMethods("/notify", [HttpMethods.Options], () => Results.StatusCode(StatusCodes.Status204NoContent));
            api.MapPost("/notify", NotifyAsync);
        }

        LocalRoutes.Map(app, api, TokenOk);
        TerminalRoutes.Map(api, TokenOk);
        SessionRoutes.Map(api, TokenOk);
        PanelLogRoutes.Map(api);
        api.Map("/{**path}", () => Results.Json(new { error = "not found" }, statusCode: StatusCodes.Status404NotFound));
        app.MapLocalPanel(token, _signIn);
    }

    /// <summary>Any JSON value, no size cap; an empty body is <c>{}</c>, bad JSON is 400 with the parser's message.</summary>
    public override async Task<(JsonElement Body, IResult? Error)> ReadActionAsync(HttpContext context)
    {
        using var buffer = new MemoryStream();
        await context.Request.Body.CopyToAsync(buffer, context.RequestAborted);
        var bytes = buffer.Length == 0 ? "{}"u8.ToArray() : buffer.ToArray();
        try
        {
            using var document = JsonDocument.Parse(bytes);
            return (document.RootElement.Clone(), null);
        }
        catch (JsonException e)
        {
            return (default, Results.Json(new { error = e.Message }, statusCode: StatusCodes.Status400BadRequest));
        }
    }

    // /api/wait?gen=N: the answer comes as soon as the queue changed, or after 25 s; without a number at once
    private static async Task<IResult> WaitAsync(HttpContext context, ChangeFeed feed)
    {
        var given = context.Request.Query["gen"].LastOrDefault();
        if (!int.TryParse(given, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var gen))
        {
            return Results.Json(new { gen = feed.Current });
        }

        return Results.Json(new { gen = await feed.WaitAsync(gen, WaitTimeout, context.RequestAborted) });
    }

    // _notify: an external event becomes an amendment of a task. The token is notify.token, in the header or ?token=
    // (the webhook of another tool sets no headers); the query, without the token, fills the fields of each event
    private static async Task<IResult> NotifyAsync(HttpContext context, IEventSink sink)
    {
        var query = context.Request.Query.ToDictionary(q => q.Key, q => q.Value.LastOrDefault() ?? string.Empty, StringComparer.Ordinal);
        var header = context.Request.Headers[TokenHeader].ToString();
        var given = header.Length > 0 ? header : query.GetValueOrDefault("token", string.Empty);
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(sink.NotifyToken())))
        {
            // the token first: the body of a stranger is not read (Kestrel drains or drops the rest of it)
            return Results.Json(new { error = "forbidden" }, statusCode: StatusCodes.Status403Forbidden);
        }

        using var buffer = new MemoryStream();
        await context.Request.Body.CopyToAsync(buffer, context.RequestAborted);
        JsonNode? body;
        try
        {
            body = buffer.Length == 0 ? new JsonObject() : JsonNode.Parse(buffer.ToArray());
        }
        catch (JsonException e)
        {
            return Results.Json(new { error = e.Message }, statusCode: StatusCodes.Status400BadRequest);
        }

        // ?source=<adapter>: the body is the webhook of that source; otherwise an aiflow event or a list of them
        var source = query.GetValueOrDefault("source", string.Empty);
        var events = source.Length > 0 ? sink.Webhook(source, body as JsonObject ?? [], query) : null;
        events ??= EventsOf(body, query);
        var results = new JsonArray();
        var ok = true;
        foreach (var ev in events)
        {
            var result = sink.Submit(ev);
            ok &= JsonRead.Truthy(result["ok"]);
            results.Add(result);
        }

        return Results.Json(new JsonObject { ["ok"] = ok, ["results"] = results });
    }

    // the events of a plain body: the query, without the token, fills the fields of each event
    private static List<JsonObject> EventsOf(JsonNode? body, Dictionary<string, string> query)
    {
        IEnumerable<JsonNode?> items = body is JsonArray list ? list : [body];
        var events = new List<JsonObject>();
        foreach (var item in items.OfType<JsonObject>())
        {
            var ev = new JsonObject();
            foreach (var (key, value) in query.Where(q => q.Key != "token"))
            {
                ev[key] = value;
            }

            foreach (var (key, value) in item)
            {
                ev[key] = value?.DeepClone();
            }

            events.Add(ev);
        }

        return events;
    }

    private bool TokenOk(string given) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), _token);

    // the sign-in rule, for every request but /api/notify
    private bool SignedIn(HttpContext context, PanelSignIn signIn)
    {
        var request = context.Request;
        var path = request.Path.Value ?? string.Empty;
        return IsPublic(path) || signIn.SignedIn(request) || TokenOk(request.Headers[TokenHeader].ToString())
            || (TokenInAddress(path) && TokenOk(request.Query["token"].LastOrDefault() ?? string.Empty));
    }

    // no sign-in: the sign-in page in place of a page, 403 for the rest
    private static Task RefuseAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? string.Empty;
        var page = path == "/" || path.Split('/') is ["", "terminal", { Length: > 0 }];
        return page && (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method))
            ? PanelEndpoints.SignInPage(context, stale: false).ExecuteAsync(context)
            : ForbidAsync(context, json: context.Request.Path.StartsWithSegments("/api"));
    }

    private static Task ForbidAsync(HttpContext context, bool json)
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        if (json)
        {
            return context.Response.WriteAsJsonAsync(new { error = "forbidden" });
        }

        context.Response.ContentType = "text/plain";
        return context.Response.WriteAsync("forbidden");
    }
}
