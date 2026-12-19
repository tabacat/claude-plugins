using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;

namespace Aiflow.Server.Panel.Demo;

/// <summary>
/// The demo panel of <c>aiflow ui --demo</c>: the same page as the local panel, every API route it reads answered with
/// the fixture of a scenario (<see cref="DemoFixture"/>). Nothing is read from or written to a queue, a project or the
/// aiflow home; an action answers success and runs nothing. The scenario of a browser is the cookie
/// <see cref="Cookie"/>, set by <c>GET /?demo=&lt;name&gt;</c> (the page reads only <c>location.hash</c>); without it the
/// scenario of the command. Runs behind the Host and token checks of <see cref="LocalAuth"/>.
/// </summary>
public sealed class DemoPanel(string scenario, TimeProvider time) : IActionTarget
{
    /// <summary>The cookie with the scenario of this browser.</summary>
    public const string Cookie = "aiflow_demo";

    /// <summary>How long <c>/api/state</c> of the scenario <c>loading</c> holds the request at most.</summary>
    public static readonly TimeSpan LoadingHold = TimeSpan.FromMinutes(10);

    /// <summary>How long <c>/api/wait</c> holds the request: the long poll of the page, nothing ever changes.</summary>
    public static readonly TimeSpan WaitHold = LocalAuth.WaitTimeout;

    /// <summary>The scenario of the command: the one of a browser without the cookie.</summary>
    public string Scenario => scenario;

    /// <summary>
    /// A web app of the demo panel on <c>127.0.0.1:<paramref name="port"/></c> with the in-memory panel token
    /// <paramref name="token"/>; no project source, no action target but the demo, no terminals, no logging.
    /// </summary>
    public static WebApplication BuildHost(string token, int port, string scenario)
    {
        var builder = WebHost.CreateBuilder([]);
        builder.Logging.ClearProviders();
        return WebHost.Build(builder, AuthMode.LocalDemo(token, port, scenario));
    }

    /// <summary>The scenario of this request: the cookie when it names one, else the scenario of the command.</summary>
    public string ScenarioOf(HttpContext context) =>
        context.Request.Cookies[Cookie] is { } name && DemoFixture.Has(name) ? name : scenario;

    /// <summary>
    /// Answers a route of the page with fixture data, or returns false for the rest (the page itself, its assets, the
    /// 404 of unknown routes). <c>GET /?demo=</c> sets the cookie and lets the page be served as usual.
    /// </summary>
    public async Task<bool> TryHandleAsync(HttpContext context, Func<string, bool> tokenOk)
    {
        var request = context.Request;
        var path = request.Path.Value ?? string.Empty;
        var get = HttpMethods.IsGet(request.Method);
        if (get && path == "/")
        {
            if (request.Query.ContainsKey("demo"))
            {
                var name = request.Query["demo"].LastOrDefault() ?? string.Empty;
                context.Response.Cookies.Append(Cookie, DemoFixture.Has(name) ? name : scenario, new CookieOptions
                {
                    HttpOnly = true,
                    SameSite = SameSiteMode.Strict,
                    Path = "/",
                });
            }

            return false;
        }

        if (!path.StartsWith("/api/", StringComparison.Ordinal))
        {
            return false;
        }

        var current = ScenarioOf(context);
        var token = tokenOk(request.Headers[LocalAuth.TokenHeader].ToString());
        IResult? result = (request.Method, path) switch
        {
            ("GET", "/api/state") => await StateAsync(context, current),
            ("GET", "/api/settings") => Json(DemoFixture.Settings()),
            ("GET", "/api/daily") => Json(DemoFixture.Daily(current, time.GetUtcNow())),
            ("GET", "/api/usage") => Json(DemoFixture.Usage(current, request.Query["period"].LastOrDefault() ?? string.Empty,
                request.Query["project"].LastOrDefault() ?? string.Empty, time.GetUtcNow())),
            ("GET", "/api/version") => Json(DemoFixture.Version()),
            ("GET", "/api/tray") => Json(DemoFixture.Tray(current, time.GetUtcNow())),
            ("GET", "/api/wait") => await WaitAsync(context),
            ("GET", "/api/terminals") => token ? Json(new JsonObject { ["terminals"] = new JsonArray() }) : Forbidden(),
            ("GET", "/api/transcript") => token ? Json(DemoFixture.Transcript(time.GetUtcNow())) : Forbidden(),
            ("GET", "/api/script_log") => token ? Json(DemoFixture.ScriptLog()) : Forbidden(),
            ("POST", "/api/action") => await ActionAsync(request, context.RequestAborted),
            _ when HttpMethods.IsDelete(request.Method) && path.StartsWith("/api/terminal/", StringComparison.Ordinal) =>
                Results.StatusCode(StatusCodes.Status204NoContent),
            _ when get && path.StartsWith("/api/terminal/", StringComparison.Ordinal) => Json(
                new JsonObject { ["error"] = Lang.L("демо-режим: консолей нет", "demo mode: no consoles") }, StatusCodes.Status404NotFound),
            _ => null,
        };
        if (result is null)
        {
            return false;
        }

        if (!context.RequestAborted.IsCancellationRequested && !context.Response.HasStarted)
        {
            context.Response.Headers.CacheControl = "no-store";
            await result.ExecuteAsync(context);
        }

        return true;
    }

    /// <summary>The answer of an action in demo mode: success, nothing queued, nothing run.</summary>
    public Task<IResult> RunAsync(HttpContext context, JsonElement body, CancellationToken ct) => Task.FromResult(ActionResult(ActionName(body)));

    /// <summary>The settings of the demo panel.</summary>
    public Task<IResult> SettingsAsync(HttpContext context, string? project, bool refresh, CancellationToken ct) =>
        Task.FromResult(Json(DemoFixture.Settings()));

    // the actions whose answer the page reads come from the fixture; every other one answers the generic success
    private static IResult ActionResult(string? action) => action switch
    {
        "get_machine_settings" => Json(DemoFixture.MachineSettings()),
        "check_update" => Json(DemoFixture.CheckUpdate()),
        _ => ActionResult(),
    };

    private static async Task<IResult> ActionAsync(HttpRequest request, CancellationToken ct)
    {
        string? action = null;
        try
        {
            using var body = await JsonDocument.ParseAsync(request.Body, cancellationToken: ct);
            action = ActionName(body.RootElement);
        }
        catch (JsonException)
        {
            // not JSON: the generic answer
        }

        return ActionResult(action);
    }

    private static string? ActionName(JsonElement body) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty("action", out var a) && a.ValueKind == JsonValueKind.String
            ? a.GetString()
            : null;

    private static IResult ActionResult() => Json(new JsonObject
    {
        ["ok"] = true,
        ["queued"] = false,
        ["notice"] = Lang.L("демо-режим: действие не выполнено", "demo mode: the action was not run"),
        ["warnings"] = new JsonArray(),
    });

    // loading: the page keeps its skeleton while the request hangs; offline: the connection breaks (a network error, not
    // an HTTP status, so the page says the service does not answer)
    private async Task<IResult> StateAsync(HttpContext context, string current)
    {
        if (current == DemoFixture.Loading)
        {
            try
            {
                await Task.Delay(LoadingHold, time, context.RequestAborted);
            }
            catch (OperationCanceledException)
            {
                return Results.Empty;
            }

            return Json(new JsonObject { ["error"] = "loading" }, StatusCodes.Status503ServiceUnavailable);
        }

        if (current == DemoFixture.Offline)
        {
            context.Abort();
            return Results.Empty;
        }

        return Json(DemoFixture.State(current, time.GetUtcNow()));
    }

    private async Task<IResult> WaitAsync(HttpContext context)
    {
        if (context.Request.Query.ContainsKey("gen"))
        {
            try
            {
                await Task.Delay(WaitHold, time, context.RequestAborted);
            }
            catch (OperationCanceledException)
            {
                return Results.Empty;
            }
        }

        return Json(new JsonObject { ["gen"] = DemoFixture.Gen });
    }

    private static IResult Forbidden() => Json(new JsonObject { ["error"] = "forbidden" }, StatusCodes.Status403Forbidden);

    private static IResult Json(JsonObject body, int status = StatusCodes.Status200OK) => Results.Json(body, statusCode: status);
}
